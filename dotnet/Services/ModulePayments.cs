using Backend.Data;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

public enum ProviderState
{
    /// <summary>NotchPay injoignable ou réponse illisible : rien ne doit être annulé.</summary>
    Silent,
    Pending,
    Failed,
    Completed,
}

public sealed record ProviderAnswer(ProviderState State, NotchPayWebhookTransaction Transaction);

/// <summary>
/// Règles communes aux paiements portés par leur propre module (séances en direct SESS-, frais de prépa PFEE-,
/// réservations TBK-, engagements TEN-), les mêmes que pour les commandes (PaymentService) : NotchPay est
/// interrogé avant d'annuler, un silence n'annule rien, le montant est comparé, l'issue est appliquée sous
/// verrou et une anomalie n'alerte l'administrateur qu'une fois.
/// </summary>
public static class ModulePayments
{
    /// <summary>Sans confirmation au-delà de ce délai, le paiement est considéré comme abandonné.</summary>
    public static readonly TimeSpan AbandonedAfter = TimeSpan.FromHours(2);
    /// <summary>Durée supplémentaire pendant laquelle un silence de NotchPay suspend l'annulation.</summary>
    public static readonly TimeSpan SilenceLimit = PaymentService.ProviderSilenceLimit;
    /// <summary>Âge jusqu'auquel un paiement échoué ou abandonné est encore revérifié (client débité tard).</summary>
    public static readonly TimeSpan LateCheckWindow = AbandonedAfter + TimeSpan.FromHours(48);
    /// <summary>Paiements traités au plus par passage et par étape.</summary>
    public const int BatchSize = 200;

    private const string AlertProvider = "winplus-alerte";

    public static ProviderState MapState(string? status) => (status ?? string.Empty).ToLowerInvariant() switch
    {
        "complete" or "completed" or "success" or "successful" => ProviderState.Completed,
        "failed" or "failure" or "canceled" or "cancelled" or "rejected" or "expired" or "timeout" => ProviderState.Failed,
        _ => ProviderState.Pending,
    };

    /// <summary>Statut réel chez NotchPay ; ne lève jamais.</summary>
    public static async Task<ProviderAnswer> AskAsync(INotchPayService notchPay, string reference, ILogger logger)
    {
        try
        {
            var tx = await notchPay.GetTransactionStatusAsync(reference);
            return new ProviderAnswer(MapState(tx?.Status), new NotchPayWebhookTransaction
            {
                Reference = reference, Status = tx?.Status, Amount = tx?.Amount, Currency = tx?.Currency, Operator = tx?.Operator,
            });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Statut NotchPay illisible pour la référence {Ref}", reference);
            return new ProviderAnswer(ProviderState.Silent, new NotchPayWebhookTransaction { Reference = reference });
        }
    }

    /// <summary>
    /// Issue à appliquer pour une notification. La référence enregistrée est celle de NotchPay (trx.…) alors que
    /// la notification peut porter la nôtre (TBK-12-…) : l'objet est alors retrouvé par son numéro, et c'est le
    /// statut lu chez NotchPay sous la référence enregistrée qui compte.
    /// </summary>
    public static async Task<ProviderAnswer> FromWebhookAsync(INotchPayService notchPay, string? storedReference, NotchPayWebhookTransaction transaction, ILogger logger) =>
        string.IsNullOrEmpty(storedReference) || storedReference == transaction.Reference
            ? new ProviderAnswer(MapState(transaction.Status), transaction)
            : await AskAsync(notchPay, storedReference, logger);

    /// <summary>Numéro de l'objet dans une référence marchande PRÉFIXE-numéro-horodatage.</summary>
    public static int? IdFromReference(string reference, string prefix)
    {
        var parts = reference.Split('-');
        return parts.Length >= 2 && parts[0] == prefix && int.TryParse(parts[1], out var id) ? id : null;
    }

    /// <summary>Écart de montant ou de devise d'un encaissement, ou null si tout concorde (franc CFA, à l'unité près).</summary>
    public static string? Mismatch(decimal expectedXaf, ProviderAnswer answer)
    {
        if (answer.State != ProviderState.Completed) return null;
        static decimal Xaf(decimal v) => decimal.Round(v, 0, MidpointRounding.AwayFromZero);
        if (answer.Transaction.Amount is decimal paid && Xaf(paid) != Xaf(expectedXaf))
            return $"montant notifié {Xaf(paid):0} XAF, attendu {Xaf(expectedXaf):0} XAF";
        var currency = answer.Transaction.Currency;
        return string.IsNullOrWhiteSpace(currency) || currency.Equals("XAF", StringComparison.OrdinalIgnoreCase)
            ? null
            : $"devise notifiée {currency}, attendue XAF";
    }

    /// <summary>
    /// Exécute sous le verrou de l'objet payé. Les identifiants négatifs ne sont jamais un compte : ce verrou
    /// se prend toujours avant celui d'un portefeuille.
    /// </summary>
    public static Task<T> LockedAsync<T>(ApplicationDbContext db, IWalletService wallet, int objectId, Func<Task<T>> action) =>
        wallet.RunLockedAsync(-objectId, async () =>
        {
            var result = await action();
            // Une étape qui a avalé une erreur SQL laisse la transaction annulée en silence : cette lecture la révèle.
            if (db.Database.IsRelational()) await db.Database.ExecuteSqlRawAsync("SELECT 1");
            return result;
        });

    /// <summary>
    /// Bloque la ligne le temps de la transaction : une annulation lancée au même moment par l'utilisateur (hors du
    /// verrou ci-dessus) attend, puis est vue par le passage suivant au lieu d'être écrasée.
    /// </summary>
    public static async Task HoldRowAsync(ApplicationDbContext db, string table, int id)
    {
        if (db.Database.IsRelational())
            await db.Database.ExecuteSqlRawAsync($"SELECT 1 FROM \"{table}\" WHERE \"Id\" = {{0}} FOR UPDATE", id);
    }

    /// <summary>
    /// Vrai si le paiement sans issue doit maintenant être abandonné : délai écoulé et, si NotchPay ne répond
    /// pas, silence prolongé au-delà de <see cref="SilenceLimit"/>.
    /// </summary>
    public static bool IsAbandoned(DateTime createdAt, DateTime now, ProviderState state) =>
        createdAt <= now - AbandonedAfter && (state != ProviderState.Silent || createdAt <= now - AbandonedAfter - SilenceLimit);

    /// <summary>
    /// Alerte administrateur envoyée une seule fois par <paramref name="key"/>, les tâches de fond repassant
    /// toutes les 15 minutes. À appeler hors transaction. Ne lève jamais.
    /// </summary>
    public static async Task AlertOnceAsync(ApplicationDbContext db, INtfyService ntfy, ILogger logger, string key, string title, string message)
    {
        try
        {
            if (await db.WebhookIdempotencyKeys.AnyAsync(k => k.EventId == key && k.Provider == AlertProvider)) return;
            var mark = new WebhookIdempotencyKey { EventId = key, Provider = AlertProvider, EventType = "alert" };
            db.WebhookIdempotencyKeys.Add(mark);
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException)
            {
                // Même alerte posée au même moment par une autre voie.
                db.Entry(mark).State = EntityState.Detached;
                return;
            }
            logger.LogWarning("{Title} : {Message}", title, message);
            await ntfy.PublishAdminAsync(title, message, tags: new[] { "rotating_light", "moneybag" });
        }
        catch (Exception ex) { logger.LogError(ex, "Alerte administrateur « {Title} » non envoyée ({Key})", title, key); }
    }

    /// <summary>Notification dont rien ne porte la référence : sans suite, sauf si de l'argent a été encaissé.</summary>
    public static Task UnknownReferenceAsync(ApplicationDbContext db, INtfyService ntfy, ILogger logger, NotchPayWebhookTransaction transaction)
    {
        logger.LogWarning("Aucun paiement trouvé pour la référence {Ref}", transaction.Reference);
        return MapState(transaction.Status) != ProviderState.Completed
            ? Task.CompletedTask
            : AlertOnceAsync(db, ntfy, logger, $"inconnu:{transaction.Reference}", "Paiement reçu sans objet correspondant",
                $"NotchPay annonce {transaction.Amount:0} {transaction.Currency} encaissés sous la référence {transaction.Reference}, inconnue de WinPlus. Vérification manuelle requise.");
    }
}

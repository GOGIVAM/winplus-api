using Backend.Data;
using Backend.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

/// <summary>
/// Paiement d'abonnement échoué, tel que l'administrateur le voit : qui,
/// quelle formule, combien, pourquoi, et si la personne a souscrit depuis.
/// </summary>
public sealed class SubscriptionPaymentFailureDto
{
    public int PaymentId { get; set; }
    public Guid PaymentPublicId { get; set; }
    public int OrderId { get; set; }
    public int? UserId { get; set; }
    public Guid? UserPublicId { get; set; }
    public string UserName { get; set; } = string.Empty;
    public string? UserEmail { get; set; }
    public string? UserPhone { get; set; }
    public string? UserRole { get; set; }
    public string? AvatarUrl { get; set; }
    public int? PlanId { get; set; }
    public string PlanName { get; set; } = string.Empty;
    public string? Billing { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "XAF";
    public string Status { get; set; } = "failed";
    public string Reason { get; set; } = string.Empty;
    public string? ErrorCode { get; set; }
    public string? Operator { get; set; }
    public string? PaymentPhone { get; set; }
    public DateTime FailedAt { get; set; }
    /// <summary>Vrai si la personne a réglé un abonnement après cet échec.</summary>
    public bool SubscribedSince { get; set; }
}

/// <summary>
/// Alerte les administrateurs quand le paiement d'un abonnement échoue
/// (refus NotchPay, échec Mobile Money, expiration…) et liste ces échecs
/// pour la console admin.
///
/// Appelée depuis tous les chemins qui font passer un paiement en échec :
/// initiation et relance (PaymentService), webhook NotchPay, consultation du
/// statut, réconciliation et expiration (services de fond). Elle lit dans son
/// propre contexte de données, pour ne jamais partager la connexion de
/// l'appelant, et n'échoue jamais : une alerte perdue ne doit pas faire
/// échouer l'enregistrement du paiement.
/// </summary>
public interface ISubscriptionPaymentFailureAlerts
{
    Task AlertIfSubscriptionAsync(int paymentId);
    Task<List<SubscriptionPaymentFailureDto>> ListAsync(DateTime since, int limit = 200);
    Task<SubscriptionPaymentFailureDto?> GetAsync(int paymentId);
}

public sealed class SubscriptionPaymentFailureAlerts : ISubscriptionPaymentFailureAlerts
{
    /// <summary>Type des notifications in-app créées (lu par la console admin).</summary>
    public const string NotificationType = "SubscriptionPaymentFailed";

    /// <summary>
    /// Fenêtre de dédoublonnage : un même échec peut être constaté par le
    /// webhook, la consultation du statut et la réconciliation. Une relance
    /// réutilise la ligne de paiement : un nouvel échec au-delà de cette
    /// fenêtre est signalé à nouveau.
    /// </summary>
    private static readonly TimeSpan DedupWindow = TimeSpan.FromMinutes(15);

    private static readonly string[] FailedStatuses = { "failed", "expired" };

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly INtfyService _ntfy;
    private readonly ILogger<SubscriptionPaymentFailureAlerts> _logger;

    public SubscriptionPaymentFailureAlerts(IServiceScopeFactory scopeFactory, INtfyService ntfy,
        ILogger<SubscriptionPaymentFailureAlerts> logger)
    {
        _scopeFactory = scopeFactory;
        _ntfy = ntfy;
        _logger = logger;
    }

    public async Task AlertIfSubscriptionAsync(int paymentId)
    {
        try
        {
            SubscriptionPaymentFailureDto? failure;
            using (var scope = _scopeFactory.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                failure = (await LoadAsync(db, db.Payments.Where(p => p.Id == paymentId), 1)).FirstOrDefault();
                if (failure == null) return;

                var since = DateTime.UtcNow - DedupWindow;
                var alreadySent = await db.Notifications.AsNoTracking().AnyAsync(n =>
                    n.Type == NotificationType && n.RelatedEntityType == "Payment" &&
                    n.RelatedEntityId == paymentId && n.CreatedAt >= since);
                if (alreadySent) return;
            }

            var billing = failure.Billing switch
            {
                "quarterly" => "trimestriel",
                "yearly" => "annuel",
                _ => "mensuel",
            };
            var who = string.IsNullOrWhiteSpace(failure.UserEmail) || failure.UserName == failure.UserEmail
                ? failure.UserName
                : $"{failure.UserName} ({failure.UserEmail})";
            var via = string.IsNullOrWhiteSpace(failure.Operator) ? "" : $" via {failure.Operator.ToUpperInvariant()}";
            var message = $"{who} : formule {failure.PlanName} ({billing}), {failure.Amount:0} {failure.Currency}{via}. " +
                          $"Raison : {failure.Reason}.";

            await _ntfy.PublishAdminAsync(
                title: failure.Status == "expired" ? "Abonnement : paiement expiré" : "Abonnement : paiement échoué",
                message: message,
                priority: "high",
                tags: new[] { "x", "credit_card" },
                type: NotificationType,
                relatedEntityType: "Payment",
                relatedEntityId: paymentId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Alerte administrateur non envoyée pour l'échec du paiement {PaymentId}", paymentId);
        }
    }

    public async Task<List<SubscriptionPaymentFailureDto>> ListAsync(DateTime since, int limit = 200)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await LoadAsync(db, db.Payments.Where(p => (p.UpdatedAt >= since || p.InitiatedAt >= since)), limit);
    }

    public async Task<SubscriptionPaymentFailureDto?> GetAsync(int paymentId)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return (await LoadAsync(db, db.Payments.Where(p => p.Id == paymentId), 1)).FirstOrDefault();
    }

    private static async Task<List<SubscriptionPaymentFailureDto>> LoadAsync(ApplicationDbContext db,
        IQueryable<Payment> payments, int limit)
    {
        var rows = await payments.AsNoTracking()
            .Where(p => FailedStatuses.Contains(p.Status.ToLower()))
            .Where(p => p.Order != null && p.Order.Notes != null && p.Order.Notes.ToLower().StartsWith("subscription:"))
            .OrderByDescending(p => p.UpdatedAt)
            .Take(limit)
            .Select(p => new
            {
                p.Id, p.PublicId, p.OrderId, p.Amount, p.Currency, p.Status, p.ErrorCode, p.ErrorMessage,
                p.Operator, p.PhoneNumber, p.InitiatedAt, p.UpdatedAt, p.GuestEmail,
                Notes = p.Order!.Notes,
                UserId = p.UserId ?? p.Order.UserId,
            })
            .ToListAsync();
        if (rows.Count == 0) return new();

        var userIds = rows.Where(r => r.UserId.HasValue).Select(r => r.UserId!.Value).Distinct().ToList();
        var users = await db.Users.AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.PublicId, u.FirstName, u.LastName, u.Email, u.Phone, u.Role, u.AvatarUrl })
            .ToDictionaryAsync(u => u.Id);

        var intents = rows.ToDictionary(r => r.Id, r =>
            SubscriptionOrderIntent.TryParse(r.Notes, out var i) ? i : (SubscriptionOrderIntent?)null);
        var planIds = intents.Values.Where(i => i.HasValue).Select(i => i!.Value.PricingPlanId).Distinct().ToList();
        var plans = await db.PricingPlans.AsNoTracking()
            .Where(pl => planIds.Contains(pl.Id))
            .ToDictionaryAsync(pl => pl.Id, pl => pl.Name);

        // Abonnement réglé après l'échec : la personne n'a plus besoin d'être relancée.
        var paidSince = await db.Payments.AsNoTracking()
            .Where(p => p.Status.ToLower() == "completed" && p.UserId != null && userIds.Contains(p.UserId.Value))
            .Where(p => p.Order != null && p.Order.Notes != null && p.Order.Notes.ToLower().StartsWith("subscription:"))
            .GroupBy(p => p.UserId!.Value)
            .Select(g => new { UserId = g.Key, Last = g.Max(p => p.CompletedAt ?? p.UpdatedAt) })
            .ToDictionaryAsync(x => x.UserId, x => x.Last);

        return rows.Select(r =>
        {
            var intent = intents[r.Id];
            var user = r.UserId.HasValue && users.TryGetValue(r.UserId.Value, out var u) ? u : null;
            var name = user == null ? (r.GuestEmail ?? "Compte inconnu") : $"{user.FirstName} {user.LastName}".Trim();
            if (name.Length == 0) name = user?.Email ?? "Compte inconnu";
            var failedAt = r.UpdatedAt > r.InitiatedAt ? r.UpdatedAt : r.InitiatedAt;
            return new SubscriptionPaymentFailureDto
            {
                PaymentId = r.Id,
                PaymentPublicId = r.PublicId,
                OrderId = r.OrderId,
                UserId = user?.Id,
                UserPublicId = user?.PublicId,
                UserName = name,
                UserEmail = user?.Email ?? r.GuestEmail,
                UserPhone = user?.Phone,
                UserRole = user?.Role,
                AvatarUrl = user?.AvatarUrl,
                PlanId = intent?.PricingPlanId,
                PlanName = intent.HasValue && plans.TryGetValue(intent.Value.PricingPlanId, out var pn) ? pn : "Abonnement",
                Billing = intent?.Billing,
                Amount = r.Amount,
                Currency = r.Currency,
                Status = r.Status.ToLowerInvariant(),
                Reason = ReasonOf(r.Status, r.ErrorCode, r.ErrorMessage),
                ErrorCode = r.ErrorCode,
                Operator = r.Operator,
                PaymentPhone = r.PhoneNumber,
                FailedAt = failedAt,
                SubscribedSince = user != null && paidSince.TryGetValue(user.Id, out var last) && last > failedAt,
            };
        }).ToList();
    }

    /// <summary>Raison lisible de l'échec, à partir de ce que NotchPay ou le service a enregistré.</summary>
    internal static string ReasonOf(string status, string? code, string? message)
    {
        if (!string.IsNullOrWhiteSpace(message)) return message.Trim().TrimEnd('.');
        if (string.Equals(status, "expired", StringComparison.OrdinalIgnoreCase))
            return "paiement expiré sans confirmation sur le téléphone";
        if (!string.IsNullOrWhiteSpace(code)) return $"refus de l'opérateur (code {code})";
        return "refusé par NotchPay ou l'opérateur Mobile Money, sans motif communiqué";
    }
}

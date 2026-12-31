using Backend.Repositories;

namespace Backend.Services;

public class PaymentExpirationService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<PaymentExpirationService> _logger;
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    private readonly PaymentStartupGate _gate;

    /// <summary>Durée après l'échéance pendant laquelle un paiement expiré est encore vérifié chez NotchPay.</summary>
    public static readonly TimeSpan LateCheckWindow = TimeSpan.FromHours(48);

    public PaymentExpirationService(IServiceScopeFactory scopeFactory, ILogger<PaymentExpirationService> logger, PaymentStartupGate gate)
    {
        _gate = gate;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("PaymentExpirationService démarré (intervalle: 1 heure)");

        try
        {
            // Rien n'est expiré ni clos avant le premier rapprochement : un client a pu payer pendant l'arrêt.
            await _gate.FirstReconciliation.WaitAsync(stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken);
                await Task.Delay(Interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) { }
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        foreach (var step in new Func<CancellationToken, Task>[] { ExpireStalePaymentsAsync, RecheckExpiredPaymentsAsync, CloseStaleOrdersAsync })
        {
            try { await step(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogError(ex, "Erreur lors de l'expiration des paiements ({Step})", step.Method.Name);
            }
        }
    }

    /// <summary>
    /// Paiements restés une heure sans confirmation : vérifiés chez NotchPay, puis expirés. La commande passe à
    /// l'état final « échoué » (Module 19) sauf statut protégé (décision 10.9), et la part solde est restituée :
    /// voir <see cref="IPaymentService.ExpireIfUnpaidAsync"/>.
    /// </summary>
    private async Task ExpireStalePaymentsAsync(CancellationToken ct)
    {
        var count = await ForEachPaymentAsync(r => r.GetOverduePendingIdsAsync(DateTime.UtcNow), (s, id) => s.ExpireIfUnpaidAsync(id), ct);
        if (count > 0) _logger.LogInformation("{Count} paiement(s) expiré(s) après dépassement du délai d'1 heure", count);
    }

    /// <summary>Client qui valide après l'expiration sans que la notification arrive : la commande est ouverte au passage suivant.</summary>
    private async Task RecheckExpiredPaymentsAsync(CancellationToken ct)
    {
        var count = await ForEachPaymentAsync(r => r.GetRecentlyExpiredIdsAsync(DateTime.UtcNow - LateCheckWindow), (s, id) => s.ReconcilePaymentAsync(id), ct);
        if (count > 0) _logger.LogWarning("{Count} paiement(s) expiré(s) finalement encaissé(s)", count);
    }

    /// <summary>Un contexte par paiement : l'échec de l'un ne gêne pas les suivants.</summary>
    private async Task<int> ForEachPaymentAsync(Func<IPaymentRepository, Task<List<int>>> select, Func<IPaymentService, int, Task<bool>> action, CancellationToken ct)
    {
        List<int> ids;
        using (var scope = _scopeFactory.CreateScope())
            ids = await select(scope.ServiceProvider.GetRequiredService<IPaymentRepository>());

        var changed = 0;
        foreach (var id in ids)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                using var scope = _scopeFactory.CreateScope();
                if (await action(scope.ServiceProvider.GetRequiredService<IPaymentService>(), id)) changed++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Paiement {PaymentId} non traité, nouvel essai au prochain passage", id);
            }
        }
        return changed;
    }

    /// <summary>Délai après lequel une commande sans aucun paiement est considérée comme abandonnée.</summary>
    private static readonly TimeSpan AbandonedOrderThreshold = TimeSpan.FromHours(24);

    /// <summary>
    /// Commandes restées « en attente » sans paiement en cours : elles gonflaient
    /// sans fin le compteur « commandes en attente » de l'admin (28 commandes
    /// mortes relevées le 2026-10-21, dont des paniers abandonnés depuis février).
    ///   * dernier paiement échoué ou expiré : la commande passe en « échoué »
    ///     (même règle que l'expiration ci-dessus ; une relance la remet en attente) ;
    ///   * aucun paiement depuis 24 h : panier abandonné, la commande passe en « annulé ».
    /// Une commande protégée (remboursement, déjà réglée) n'est jamais touchée, ni une commande dont un
    /// paiement est encaissé : le rapprochement l'ouvre.
    /// </summary>
    private async Task CloseStaleOrdersAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Backend.Data.ApplicationDbContext>();
        var orderService = scope.ServiceProvider.GetRequiredService<IOrderService>();
        var wallet = scope.ServiceProvider.GetRequiredService<IWalletService>();
        var abandonedBefore = DateTime.UtcNow.Subtract(AbandonedOrderThreshold);

        var candidates = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
            db.Orders
                .Where(o => !o.IsDeleted && o.Status.ToLower() == "pending" && !o.Payments.Any(p => p.Status == "completed"))
                .Select(o => new
                {
                    o.Id,
                    o.CreatedAt,
                    LastPaymentStatus = o.Payments.OrderByDescending(p => p.InitiatedAt).Select(p => p.Status).FirstOrDefault()
                }), ct);

        var closed = 0;
        foreach (var o in candidates)
        {
            if (ct.IsCancellationRequested) break;
            var last = o.LastPaymentStatus?.ToLowerInvariant();
            string? target = last is "failed" or "expired" or "cancelled" or "canceled"
                ? "failed"
                : last == null && o.CreatedAt < abandonedBefore ? "cancelled" : null;
            if (target == null) continue;

            try
            {
                var order = await orderService.GetOrderByIdAsync(o.Id);
                if (order == null || OrderStatusRules.BlocksAutomaticTransition(order.Status, target)) continue;
                await orderService.UpdateOrderStatusAsync(o.Id, target);
                if (target == "failed") await wallet.SyncOrderAsync(o.Id);
                closed++;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Impossible de clore la commande en attente {OrderId}", o.Id);
            }
        }

        if (closed > 0)
            _logger.LogInformation("{Count} commande(s) en attente sans paiement en cours close(s)", closed);
    }
}
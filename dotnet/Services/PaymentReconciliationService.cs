using Backend.Repositories;

namespace Backend.Services;

/// <summary>
/// Signal du premier rapprochement après un démarrage : l'expiration et la clôture des commandes
/// (<see cref="PaymentExpirationService"/>) l'attendent, pour ne jamais fermer une commande payée pendant l'arrêt.
/// </summary>
public sealed class PaymentStartupGate
{
    private readonly TaskCompletionSource _firstPass = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task FirstReconciliation => _firstPass.Task;
    public void Open() => _firstPass.TrySetResult();
}

public class PaymentReconciliationService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<PaymentReconciliationService> _logger;
    private readonly PaymentStartupGate _gate;
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan FirstDelay = TimeSpan.FromMinutes(1);

    public PaymentReconciliationService(IServiceScopeFactory scopeFactory, ILogger<PaymentReconciliationService> logger, PaymentStartupGate gate)
    {
        _gate = gate;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("PaymentReconciliationService démarré (intervalle: 15 min)");

        // Premier passage peu après le démarrage : les paiements validés pendant un arrêt n'attendent pas 15 minutes.
        var delay = FirstDelay;
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(delay, stoppingToken);
            delay = Interval;

            try
            {
                await ReconcileAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur lors de la réconciliation des paiements");
            }
        }
    }

    /// <summary>
    /// Un passage : chaque paiement en attente (ou confirmé dont la commande est restée en attente) suit le
    /// même traitement que la consultation du statut, voir <see cref="IPaymentService.ReconcilePaymentAsync"/>.
    /// Un contexte par paiement : l'échec de l'un ne gêne pas les suivants.
    /// </summary>
    public async Task ReconcileAsync(CancellationToken ct)
    {
        List<int> ids;
        using (var scope = _scopeFactory.CreateScope())
            ids = await scope.ServiceProvider.GetRequiredService<IPaymentRepository>().GetIdsToReconcileAsync();

        var reconciled = 0;
        foreach (var id in ids)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                using var scope = _scopeFactory.CreateScope();
                if (!await scope.ServiceProvider.GetRequiredService<IPaymentService>().ReconcilePaymentAsync(id)) continue;
                reconciled++;
                _logger.LogInformation("Paiement {Id} réconcilié", id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Impossible de réconcilier le paiement {Id}", id);
            }
        }

        if (reconciled > 0)
            _logger.LogInformation("Réconciliation terminée: {Count} paiement(s) mis à jour", reconciled);
        if (!ct.IsCancellationRequested) _gate.Open();
    }
}

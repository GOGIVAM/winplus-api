namespace Backend.Services;

/// <summary>Rapprochement NotchPay des inscriptions payantes aux séances en direct, toutes les 15 minutes.</summary>
public sealed class TeachingSessionPaymentReconciliationService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<TeachingSessionPaymentReconciliationService> _logger;

    public TeachingSessionPaymentReconciliationService(IServiceScopeFactory scopes, ILogger<TeachingSessionPaymentReconciliationService> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var count = await scope.ServiceProvider.GetRequiredService<ITeachingSessionService>().ReconcilePaymentsAsync(DateTime.UtcNow);
                if (count > 0) _logger.LogInformation("Séances en direct : {Count} paiement(s) rapproché(s)", count);
            }
            catch (Exception ex) { _logger.LogError(ex, "Rapprochement des paiements de séances en échec"); }
            try { await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }
}

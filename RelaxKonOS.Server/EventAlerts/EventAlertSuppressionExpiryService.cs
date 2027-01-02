namespace RelaxKonOS.Server.EventAlerts;

/// <summary>Reopen expired suppressions at startup and on a short clock, independent of daily retention.</summary>
public sealed class EventAlertSuppressionExpiryService(EventAlertStore store,
    ILogger<EventAlertSuppressionExpiryService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try
            {
                var cutoff = DateTimeOffset.UtcNow;
                while (await store.ExpireSuppressionsAsync(cutoff, stoppingToken) == EventAlertStore.ExpiryBatchSize)
                    await Task.Yield();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch { logger.LogWarning("Alert suppression expiry pass failed. The next pass will check remaining suppressions."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

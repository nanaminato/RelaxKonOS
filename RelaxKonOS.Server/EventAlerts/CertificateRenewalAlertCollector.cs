using RelaxKonOS.Server.Certificate;

namespace RelaxKonOS.Server.EventAlerts;

/// <summary>Replays committed manual and scheduled renewal attempts, including offline passes.</summary>
internal sealed class CertificateRenewalAlertCollector(CertificateRenewalAttemptRepository attempts,
    IOperationalEventPublisher publisher, EventAlertsOptions options, ILogger<CertificateRenewalAlertCollector> logger)
    : BackgroundService
{
    private readonly Dictionary<Guid, bool> _incidents = [];
    private long _after;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CollectAsync(stoppingToken);
                await attempts.WaitForChangeAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception)
            {
                // Projection failure never changes a renewal result or starts a second CA order.
                logger.LogWarning("Certificate renewal alert projection will retry from the last completed attempt.");
                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
            }
        }
    }

    internal async Task CollectAsync(CancellationToken ct)
    {
        var cutoff = DateTimeOffset.UtcNow.AddDays(-options.EventRetentionDays);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var page = await attempts.ReadOutcomesAsync(_after, ct);
            if (page.Count == 0) return;
            foreach (var attempt in page)
            {
                var recovering = _incidents.TryGetValue(attempt.CertificateId, out var exhausted) && !attempt.Failed;
                if (attempt.CompletedAt >= cutoff)
                {
                    if (attempt.Failed || recovering)
                        await PublishAsync(EventAlertCatalog.CertificateRenewalFailed);
                    if (attempt.ReachedLimit || (recovering && exhausted))
                        await PublishAsync(EventAlertCatalog.CertificateRenewalExhausted);
                }

                // A partial publish is safe to retry. Neither cursor nor streak
                // advances until both independent incident types have committed.
                if (attempt.Failed) _incidents[attempt.CertificateId] = exhausted || attempt.ReachedLimit;
                else _incidents.Remove(attempt.CertificateId);
                _after = attempt.Sequence;

                Task PublishAsync(EventAlertCatalog.Definition definition) =>
                    publisher.PublishAsync(new OperationalEventSignal(
                        $"{definition.Type}:{attempt.OperationId:N}", definition.Type, attempt.CertificateId,
                        attempt.OperationId, attempt.Failed ? definition.Type : "certificate.renewal_succeeded",
                        attempt.OperationId, IsRecovery: !attempt.Failed, OccurredAt: attempt.CompletedAt), ct);
            }
        }
    }
}

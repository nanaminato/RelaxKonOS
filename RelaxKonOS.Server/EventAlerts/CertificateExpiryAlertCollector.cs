using RelaxKonOS.Protocol.EventAlerts;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.Residency;

namespace RelaxKonOS.Server.EventAlerts;

/// <summary>Reconcile current public metadata, including changes made by the offline renewal host.</summary>
internal sealed class CertificateExpiryAlertCollector(ICertificateStore certificates, CertificateOperationStore operations,
    CertificateOptions options, CertificateRenewalRunRepository runs, EventAlertsOptions retention,
    EventAlertStore alerts, IOperationalEventPublisher publisher,
    IResidentModuleWorkLeaseSource leases, ILogger<CertificateExpiryAlertCollector> logger) : BackgroundService
{
    private bool _replayed;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CollectAsync(DateTimeOffset.UtcNow, stoppingToken);
                await operations.WaitForCertificateChangeAsync(TimeSpan.FromHours(1), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception)
            {
                logger.LogWarning("Certificate expiry observation incomplete. Retrying from current metadata.");
                await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            }
        }
    }

    internal async Task CollectAsync(DateTimeOffset now, CancellationToken stopping)
    {
        using var work = await leases.AcquireAsync(Startup.ServerModules.CertificatesId, stopping);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(stopping, work.Stopping);
        var ct = budget.Token;
        var active = await alerts.ExpiryStatesAsync(ct);
        if (!_replayed)
        {
            var samples = await runs.OfflineExpiriesAsync(now.AddDays(-retention.EventRetentionDays), ct);
            var deferred = false;
            foreach (var (runId, sample) in samples)
            {
                // A clock correction must not stop current checks for the other certificates.
                if (sample.At > now) { deferred = true; continue; }
                foreach (var id in sample.Warning) await ReplayAsync(id, EventAlertSeverity.Warning);
                foreach (var id in sample.Expired) await ReplayAsync(id, EventAlertSeverity.Critical);

                async Task ReplayAsync(Guid id, EventAlertSeverity severity)
                {
                    if (active.TryGetValue(id, out var prior) &&
                        (prior.Since >= sample.At || (prior.Open && prior.Severity == severity))) return;
                    var type = EventAlertCatalog.CertificateExpiringSoon.Type;
                    await publisher.PublishAsync(new($"{type}:{runId:N}:{id:N}", type, id, runId, type,
                        Severity: severity, OccurredAt: sample.At), ct);
                    active[id] = new(severity, sample.At, true);
                }
            }
            // The event store can retain pre-baseline evidence without opening an alert.
            if (samples.Count != 0) active = await alerts.ExpiryStatesAsync(ct);
            _replayed = !deferred;
        }
        var current = (await certificates.ListAsync(ct)).ToDictionary(c => c.Id);
        var threshold = now.AddDays(Math.Clamp(options.RenewalFallbackDays, 1, 90));
        foreach (var (id, certificate) in current)
        {
            ct.ThrowIfCancellationRequested();
            var observation = CertificateExpiryPolicy.Observe(certificate, now, threshold);
            active.Remove(id, out var previous);
            if (observation == CertificateExpiry.Unknown || previous?.Since > now) continue;
            if (observation == CertificateExpiry.Clear)
            {
                if (previous is { Open: true }) await PublishAsync(id, previous.Severity, true);
                continue;
            }
            var severity = observation == CertificateExpiry.Expired ? EventAlertSeverity.Critical : EventAlertSeverity.Warning;
            if (previous is not { Open: true } || severity != previous.Severity) await PublishAsync(id, severity, false);
        }
        foreach (var (id, previous) in active)
        {
            // Inaccessible or incomplete file stores can look empty. Require the separate
            // successful removal receipt, and never apply it to a certificate still listed.
            if (previous.Open && previous.Since <= now &&
                await operations.ConfirmedRemovalAsync(id, previous.Since, ct))
                await PublishAsync(id, previous.Severity, true);
        }

        Task PublishAsync(Guid id, EventAlertSeverity severity, bool recovery)
        {
            var type = EventAlertCatalog.CertificateExpiringSoon.Type;
            var change = Guid.NewGuid();
            return publisher.PublishAsync(new($"{type}:{change:N}", type, id, change,
                recovery ? "certificate.expiry_cleared" : type, Severity: severity,
                IsRecovery: recovery, OccurredAt: now), ct);
        }
    }
}

using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Protocol.EventAlerts;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.Residency;

namespace RelaxKonOS.Server.EventAlerts;

/// <summary>Reconcile current public metadata, including changes made by the offline renewal host.</summary>
internal sealed class CertificateExpiryAlertCollector(ICertificateStore certificates, CertificateOperationStore operations,
    CertificateOptions options, EventAlertStore alerts, IOperationalEventPublisher publisher,
    IResidentModuleWorkLeaseSource leases, ILogger<CertificateExpiryAlertCollector> logger) : BackgroundService
{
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
        var active = await alerts.ActiveExpiriesAsync(ct);
        var current = (await certificates.ListAsync(ct)).ToDictionary(c => c.Id);
        var threshold = now.AddDays(Math.Clamp(options.RenewalFallbackDays, 1, 90));
        foreach (var (id, certificate) in current)
        {
            ct.ThrowIfCancellationRequested();
            if (id == Guid.Empty || certificate.Status is not (CertificateStatus.Active or CertificateStatus.Issued
                or CertificateStatus.Renewing or CertificateStatus.Expired or CertificateStatus.Revoked)
                || certificate.NotBefore >= certificate.NotAfter || certificate.NotBefore > now) continue;
            var open = active.Remove(id, out var previous);
            if (open && previous.Since > now) continue;
            if (certificate.Status == CertificateStatus.Revoked || certificate.NotAfter > threshold)
            {
                if (open) await PublishAsync(id, previous.Severity, true);
                continue;
            }
            var severity = certificate.NotAfter <= now ? EventAlertSeverity.Critical : EventAlertSeverity.Warning;
            if (!open || severity != previous.Severity) await PublishAsync(id, severity, false);
        }
        foreach (var (id, previous) in active)
        {
            // Inaccessible or incomplete file stores can look empty. Require the separate
            // successful removal receipt, and never apply it to a certificate still listed.
            if (!current.ContainsKey(id) && previous.Since <= now &&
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

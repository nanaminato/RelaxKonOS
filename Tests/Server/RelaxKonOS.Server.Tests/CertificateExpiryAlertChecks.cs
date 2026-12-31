using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Protocol.EventAlerts;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.Observability;

internal static class CertificateExpiryAlertChecks
{
    internal static async Task RunAsync(string root, IConfiguration settings, string db, IObservabilitySanitizer sanitizer)
    {
        var env = new TestHostEnvironment(Directory.CreateDirectory(Path.Combine(root, "expiry")).FullName);
        var options = new CertificateOptions { StorageRoot = Path.Combine(env.ContentRootPath, "certs") };
        var metadata = new CertificateMetadataRepository(env, settings);
        var certificates = new FileCertificateStore(env, options, metadata);
        var leases = new TestResidentBackgroundLeases();
        using var ledger = new CertificateOperationStore(env, new HostOperationJournal(env, settings), certificates,
            new CertificateRenewalAttemptRepository(env, settings, options), NullLogger<CertificateOperationStore>.Instance, leases);
        await ledger.StartAsync(default);
        var alertOptions = new EventAlertsOptions { DatabasePath = "expiry.db" };
        var alerts = new EventAlertStore(env, alertOptions, sanitizer);
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        async Task Save(int days, CertificateStatus status = CertificateStatus.Active)
        {
            var row = new StoredCertificate(id, Guid.NewGuid().ToString("N"), "sensitive.invalid", ["sensitive.invalid"],
                CertificateChallengeType.DirectHttp01, CertificateKeyAlgorithm.EcdsaP256, null, null, null,
                now.AddDays(-90), now.AddDays(days), status, now.AddDays(-90), now, null, null, null, null, null,
                CertificateKind.Imported);
            await metadata.SaveAsync(row, () => Task.CompletedTask, default);
        }
        async Task Check(int count, EventAlertSeverity severity = EventAlertSeverity.Warning, bool resolved = false)
        {
            // No in-memory checkpoint across passes.
            alerts = new EventAlertStore(env, alertOptions, sanitizer);
            using var reader = new CertificateExpiryAlertCollector(certificates, ledger, options, alerts,
                new OperationalEventPublisher(alerts, sanitizer), leases, NullLogger<CertificateExpiryAlertCollector>.Instance);
            await reader.CollectAsync(DateTimeOffset.UtcNow, default);
            var events = (await alerts.ListEventsAsync(20, null, null, null, null, default)).Items;
            TestAssert.Assert(events.Count == count && !System.Text.Json.JsonSerializer.Serialize(events).Contains("sensitive.invalid"),
                "Incorrect expiry event count or sensitive metadata exposed.");
            if (count == 0) return;
            var row = (await alerts.ListAlertsAsync(10, null, null, null, default)).Items.Single();
            TestAssert.Assert(row.Type == "certificate.expiring_soon" && row.Severity == severity &&
                row.Status == (resolved ? OperationalAlertStatus.Resolved : OperationalAlertStatus.Open),
                "Unexpected expiry projection.");
        }
        await Save(31);
        await Check(0);
        await Save(30);
        await Check(1);
        await Check(1);
        await Save(-1);
        await Check(2, EventAlertSeverity.Critical);
        await Check(2, EventAlertSeverity.Critical);
        await Save(91);
        await Check(3, EventAlertSeverity.Critical, true);
        await Save(1);
        await Check(4);
        await Save(1, CertificateStatus.Revoked);
        await Check(5, resolved: true);
        await Save(1);
        await Check(6);
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + db))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            CertificateMetadataRepository.RemoveRecords(command, id);
        }
        await Check(6);
        var deletion = await ledger.StartAsync("expiry-deletion", id, "delete", "tester", _ => Task.FromResult(""),
            default, default, deletionRevision: new string('A', 64));
        for (var i = 0; i < 200 && (await ledger.GetAsync(deletion.OperationId, default))?.State != CertificateOperationState.Succeeded; i++)
            await Task.Delay(10);
        await Check(7, resolved: true);
        await Check(7, resolved: true);
        await ledger.StopAsync(default);
        TestAssert.Assert(leases.Active == 0, "Certificate observation kept a work lease.");
        Console.WriteLine("PASS certificate expiry threshold, restart deduplication, escalation, replacement, revocation and confirmed deletion.");
    }
}

using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Protocol.EventAlerts;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.Storage.Sqlite;

internal static class CertificateRenewalAlertChecks
{
    private sealed class Interrupt(IOperationalEventPublisher sink) : IOperationalEventPublisher
    {
        private bool _fail = true;
        public Task PublishAsync(OperationalEventSignal signal, CancellationToken ct)
        {
            if (_fail && signal.Type == "certificate.renewal_exhausted")
            {
                _fail = false;
                throw new IOException("Interrupted between projections");
            }
            return sink.PublishAsync(signal, ct);
        }
    }

    internal static async Task RunAsync(string root)
    {
        var env = new TestHostEnvironment(root);
        var db = Path.Combine(root, "renewal-attempts.db");
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:Provider"] = "sqlite", ["Storage:DatabasePath"] = db
        }).Build();
        await HostGlobalMigrationRunner.MigrateAsync("Data Source=" + db, default);
        // Recreate the previous table shape with one historical failure.
        using (var schema = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + db))
        {
            schema.Open();
            using var sql = schema.CreateCommand();
            sql.CommandText = """
                DELETE FROM relaxkonos_host_schema_migrations WHERE version=41;
                ALTER TABLE certificate_renewal_attempts DROP COLUMN reached_retry_limit;
                INSERT INTO certificate_renewal_attempts(attempt_id,certificate_id,operation_id,started_at,completed_at,problem_code)
                VALUES ($id,$cert,$op,$at,$at,'issuer.failure');
                """;
            sql.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
            sql.Parameters.AddWithValue("$cert", Guid.NewGuid().ToString("D"));
            sql.Parameters.AddWithValue("$op", Guid.NewGuid().ToString("D"));
            sql.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.AddDays(-120).ToString("O"));
            sql.ExecuteNonQuery();
            await HostGlobalMigrationRunner.MigrateAsync("Data Source=" + db, default);
            sql.CommandText = "SELECT reached_retry_limit FROM certificate_renewal_attempts WHERE attempt_id=$id";
            TestAssert.Assert(sql.ExecuteScalar() is 0L, "Migration lost or reclassified the original failure.");
        }
        var sanitizer = new ObservabilitySanitizer(new ObservabilityOptions
            { AuditHmacKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) });
        var options = new EventAlertsOptions { DatabasePath = "renewal-alerts.db" };
        var store = new EventAlertStore(env, options, sanitizer);
        await store.ListAlertsAsync(1, null, null, null, default);
        var id = Guid.NewGuid();
        CertificateRenewalAttemptRepository Open(int limit = 2) =>
            new(env, settings, new CertificateOptions { RenewalRetryMaxAttempts = limit });
        var offline = Open();
        async Task<Guid> Record(Guid certificate, CertificateOperationState state)
        {
            var op = Guid.NewGuid();
            await offline.RecordAsync(new(op, certificate, "renew", state, "complete", "sensitive.invalid",
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow), default);
            return op;
        }

        for (var i = 0; i < 128; i++) await Record(id, CertificateOperationState.Succeeded);
        var first = await Record(id, CertificateOperationState.Failed);
        await Record(Guid.NewGuid(), CertificateOperationState.Succeeded);
        var last = await Record(id, CertificateOperationState.Failed);
        await Record(id, CertificateOperationState.Cancelled);
        store = new EventAlertStore(env, options, sanitizer);
        var publisher = new OperationalEventPublisher(store, sanitizer);
        var log = NullLogger<CertificateRenewalAlertCollector>.Instance;
        using var collector = new CertificateRenewalAlertCollector(Open(), new Interrupt(publisher), options, log);
        try { await collector.CollectAsync(default); throw new Exception("Expected projection interruption"); }
        catch (IOException) { }
        await collector.CollectAsync(default);
        var incidents = (await store.ListAlertsAsync(10, null, null, null, default)).Items;
        TestAssert.Assert(incidents.Count == 2 && incidents.All(a => a.Status == OperationalAlertStatus.Open) &&
            incidents.Single(a => a.Type == "certificate.renewal_failed").OccurrenceCount == 2 &&
            incidents.Single(a => a.Type == "certificate.renewal_exhausted").Severity == EventAlertSeverity.Critical,
            "Failed and exhausted renewals did not survive projection interruption.");
        var timeline = (await store.ListEventsAsync(10, null, null, null, null, default)).Items;
        TestAssert.Assert(timeline.Count == 3 && timeline.All(e => e.Evidence == null && e.ProblemCode == e.Type &&
            (e.OperationId == first || e.OperationId == last)), "Renewal event duplicated or exposed provider details.");

        await Record(id, CertificateOperationState.Succeeded);
        using var restart = new CertificateRenewalAlertCollector(Open(4), publisher, options, log);
        await restart.CollectAsync(default);
        incidents = (await store.ListAlertsAsync(10, null, null, null, default)).Items;
        TestAssert.Assert(incidents.Count == 2 && incidents.All(a => a.Status == OperationalAlertStatus.Resolved) &&
            (await store.ListEventsAsync(10, null, null, null, null, default)).Items.Count == 5,
            "A confirmed success under a changed retry policy did not resolve both alerts exactly once.");
        await Record(id, CertificateOperationState.Failed);
        await Record(id, CertificateOperationState.Succeeded);
        using var reduced = new CertificateRenewalAlertCollector(Open(1), publisher, options, log);
        await reduced.CollectAsync(default);
        incidents = (await store.ListAlertsAsync(10, null, null, null, default)).Items;
        TestAssert.Assert(incidents.All(a => a.Status == OperationalAlertStatus.Resolved) &&
            incidents.Single(a => a.Type == "certificate.renewal_exhausted").OccurrenceCount == 1 &&
            (await store.ListEventsAsync(10, null, null, null, null, default)).Items.Count == 7,
            "A lower retry budget must not retroactively exhaust historical attempts.");
        Console.WriteLine("PASS certificate renewal alert paging, partial retry, restart, policy change and resolution.");
        await CertificateExpiryAlertChecks.RunAsync(root, settings, db, sanitizer);
    }
}

using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.ServerModule.Certificates.Contracts;

internal static class CertificateScanIdentityChecks
{
    private sealed class ReplaceDuringQuery(FileCertificateStore certificates, Guid id) : IAcmeRenewalInfoProvider
    {
        public async Task<AcmeRenewalWindow?> GetRenewalWindowAsync(X509Certificate2 certificate,
            string contactEmail, CancellationToken ct)
        {
            await certificates.SaveAsync(CertificateChecks.CreateMaterial(id, "scan.example.test"), ct);
            return new(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        }

        public Task MarkReplacedAsync(X509Certificate2 certificate, string contactEmail, CancellationToken ct) =>
            throw new InvalidOperationException("Stale advice reached the issuer.");
    }

    internal static async Task RunAsync(string root, string provider)
    {
        var env = new TestHostEnvironment(Directory.CreateDirectory(Path.Combine(root, "scan-" + provider)).FullName);
        var db = Path.Combine(env.ContentRootPath, "test.db");
        try { await VerifyAsync(env, provider, db); }
        finally
        {
            using var pool = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + db);
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(pool);
        }
    }

    private static async Task VerifyAsync(TestHostEnvironment env, string provider, string db)
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:Provider"] = provider, ["Storage:DatabasePath"] = db
        }).Build();
        if (provider == "sqlite") await HostGlobalMigrationRunner.MigrateAsync("Data Source=" + db, default);
        var options = new CertificateOptions { StorageRoot = Path.Combine(env.ContentRootPath, "material"), RenewalFallbackDays = 7 };
        var files = new FileCertificateStore(env, options, new CertificateMetadataRepository(env, settings));
        var attempts = new CertificateRenewalAttemptRepository(env, settings, options);
        using var ledger = new CertificateOperationStore(env, new HostOperationJournal(env, settings), files,
            attempts, NullLogger<CertificateOperationStore>.Instance, new TestResidentBackgroundLeases());
        await ledger.StartAsync(default);
        var manager = new CertificateManager(files, null!, null!, ledger, new KestrelCertificateRegistry(),
            new CertificateDeploymentRepository(env, settings), null!, null!, new TestApplicationLifetime(),
            NullLogger<CertificateManager>.Instance, new CertificateInboundGuard(null, null), options);
        var id = Guid.NewGuid();
        await files.SaveAsync(CertificateChecks.CreateMaterial(id, "scan.example.test"), default);
        var old = (await files.GetAsync(id, default))!;
        var runs = new CertificateRenewalRunRepository(env);
        var scan = new CertificateRenewalScan(files, manager, new ReplaceDuringQuery(files, id), attempts, runs,
            ledger, options, NullLogger<CertificateRenewalScan>.Instance);
        var run = await scan.RunAsync(default) ?? throw new InvalidOperationException("Missing scan.");
        await runs.EndAsync(run, DateTimeOffset.UtcNow, default);
        var current = (await files.GetAsync(id, default))!;
        var receipt = (await runs.ListAsync(ledger, default)).Single();
        TestAssert.Assert(old.Version != current.Version && current.RenewalWindowStart == null &&
            current.RenewalWindowEnd == null && receipt.Failed == 0 && receipt.Pending == 0 && receipt.Succeeded == 0,
            "An old ARI response changed the replacement or admitted an order.");
        var rejected = await manager.RenewAsync(id, "old-scan", CertificateOperationStore.AutomaticRenewalActor, default, old);
        TestAssert.Assert(rejected.OperationId == Guid.Empty && rejected.ProblemCode == "certificate.renewal_version_changed",
            "A stale scheduled request reached the renewal operation queue.");

        var now = DateTimeOffset.UtcNow;
        var next = new AcmeRenewalWindow(now.AddHours(2), now.AddHours(3));
        TestAssert.Assert(await files.TryUpdateRenewalWindowAsync(current, next, default) &&
            !await files.TryUpdateRenewalWindowAsync(current, null, default), "Stale advice erased a newer window.");
        var superseded = await manager.RenewAsync(id, "old-window", CertificateOperationStore.AutomaticRenewalActor, default, current);
        TestAssert.Assert(superseded.OperationId == Guid.Empty && superseded.ProblemCode == "certificate.renewal_version_changed",
            "A superseded window admitted an order.");
        var visible = (await manager.ListAsync(default)).Single();
        TestAssert.Assert(visible.RenewalWindowStart == next.Start && visible.RenewalWindowEnd == next.End, "Valid ARI omitted.");
        var previous = (await files.GetAsync(id, default))!;
        TestAssert.Assert(await files.TryUpdateRenewalWindowAsync(previous, null, default), "Failed to clear unavailable ARI.");
        visible = (await manager.ListAsync(default)).Single();
        TestAssert.Assert(visible.RenewalWindowStart == current.NotAfter.AddDays(-7) && visible.RenewalWindowEnd == current.NotAfter,
            "Unavailable ARI kept the previous window.");
        await ledger.StopAsync(default);
        Console.WriteLine($"PASS {provider} replacement during ARI lookup, stale admission, concurrent advice and configured fallback.");
    }
}

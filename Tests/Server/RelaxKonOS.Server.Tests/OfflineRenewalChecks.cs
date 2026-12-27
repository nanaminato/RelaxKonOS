using Microsoft.Data.Sqlite;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Storage.Sqlite;
using System.Text.Json;

internal static class OfflineRenewalChecks
{
    internal static async Task RunAsync()
    {
        TestAssert.Assert(await WindowsRenewalService.RunAsync() == 64, "An interactive process became a renewal service.");
        var directory = Directory.CreateTempSubdirectory("rk-renewal-");
        var root = directory.FullName;
        var data = Path.Combine(root, "data");
        var db = Path.Combine(data, "relaxkonos.db");
        var schedule = Path.Combine(data, "certificate-renewal-runs.json");
        var settings = Path.Combine(root, "appsettings.renewal.json");
        var connection = new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString();
        Task<int> Scan(CancellationToken ct = default) => CertificateRenewalHost.RunPassAsync(root, true, ct);
        void Configure(string path, string mode = "system", bool enabled = true)
        {
            File.WriteAllText(settings, JsonSerializer.Serialize(new
            {
                Server = new { Mode = mode },
                Storage = new { Provider = "sqlite", DatabasePath = path },
                Certificate = new { StorageRoot = Path.Combine(data, "managed-certificates"), DirectoryUrl = "https://issuer.invalid/dir", RenewalFallbackDays = 7 },
                PrivilegedHelper = new { UserExecutionBackend = "disabled" },
                Modules = new { Certificates = new { Enabled = enabled }, WebServer = new { Enabled = enabled } }
            }));
        }
        try
        {
            TestAssert.Assert(await Scan() == 78 && !Directory.Exists(data), "Renewal initialized an absent host.");
            using (var live = new ModuleManagementStore(new ConfigurationBuilder().Build(), root))
                TestAssert.Assert(await Scan() == 0 && !File.Exists(schedule), "A locked host admitted a scan.");
            var modulePath = Path.Combine(data, "module-management", "state.json");
            var before = await File.ReadAllBytesAsync(modulePath);
            await HostGlobalMigrationRunner.MigrateAsync(connection, default);
            Configure(db, mode: "user");
            TestAssert.Assert(await Scan() == 64, "Personal mode admitted a system worker.");
            Configure(Path.Combine(root, "other.db"));
            TestAssert.Assert(await Scan() == 64 && !File.Exists(Path.Combine(root, "other.db")), "Foreign database accepted.");
            Configure(db, enabled: false);
            TestAssert.Assert(await Scan() == 0 && !File.Exists(schedule), "Disabled renewal still ran.");
            Configure(db);
            var valid = File.ReadAllText(settings);
            foreach (var invalid in new[] {
                valid.Replace("DirectoryUrl", "Other"),
                valid.Replace("https://issuer.invalid/dir", ""),
                valid.Replace("https://", "http://"),
                valid.Replace("https://", "https://user@"),
                valid.Replace("/dir", "/dir?token=secret"),
                valid.Replace("RenewalFallbackDays", "Secret"),
                valid.Replace("RenewalFallbackDays", "DirectoryRootDer"),
                valid.Replace("Days\":7", "Days\":0")
            })
            {
                File.WriteAllText(settings, invalid);
                TestAssert.Assert(await Scan() == 64 && !File.Exists(schedule), "Unsafe certificate policy admitted.");
            }
            File.WriteAllText(settings, valid);
            var marker = ModulePackageStartupGuard.PathFor(root);
            File.WriteAllText(marker, "pending");
            TestAssert.Assert(await Scan() == 78 && File.ReadAllText(marker) == "pending", "Startup intent ignored.");
            File.Delete(marker);
            var ledger = ModulePackageOperationStore.PathFor(root);
            foreach (var bad in new[] { "{", """{"schemaVersion":1,"operations":[null],"operations":[]}""",
                """{"schemaVersion":1,"Operations":[null],"operations":[]}""" })
            {
                File.WriteAllText(ledger, bad);
                TestAssert.Assert(await Scan() == 78 && File.ReadAllText(ledger) == bad, "Ambiguous ledger accepted.");
            }
            var now = DateTimeOffset.UtcNow;
            foreach (var status in new[] { "Applying", "AwaitingRestart", "Failed" })
            {
                var operation = new ModulePackageOperation(Guid.NewGuid(), "install", "example", "1.0.0",
                    "release", new string('a', 64), null, status, null, now, now, null);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new ModulePackageOperationDocument(1, [operation]),
                    RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default);
                File.WriteAllBytes(ledger, bytes);
                TestAssert.Assert(ModulePackageOperationStore.Read(root).Single().State == status, "Bad fixture.");
                if (status != "Failed")
                    TestAssert.Assert(await Scan() == 78 && bytes.SequenceEqual(File.ReadAllBytes(ledger)),
                        "Unfinished package operation admitted or changed.");
            }
            var original = File.ReadAllText(modulePath);
            File.WriteAllText(modulePath, original.Insert(original.IndexOf('{') + 1, "\"operations\":[], "));
            TestAssert.Assert(await Scan() == 78 && !File.Exists(schedule), "Duplicate state allowed work.");
            File.WriteAllBytes(modulePath, before);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            try { await Scan(cancelled.Token); throw new Exception("Cancellation ignored."); }
            catch (OperationCanceledException) { }
            TestAssert.Assert(!File.Exists(schedule), "Cancellation issued work.");
            File.WriteAllText(Path.Combine(root, "appsettings.host.json"), "{invalid");
            TestAssert.Assert(await Scan() == 0 && File.Exists(schedule), "No offline scan recorded.");
            var first = await File.ReadAllBytesAsync(schedule);
            var record = JsonSerializer.Deserialize<JsonElement[]>(first)!.Single();
            TestAssert.Assert(record.GetProperty("ExecutorId").GetString() == "certificate.offline" &&
                record.GetProperty("Scheduled").GetBoolean() && record.GetProperty("CompletedAt").GetDateTimeOffset() != default &&
                record.GetProperty("Operations").GetArrayLength() == 0 && await Scan() == 0 &&
                first.SequenceEqual(File.ReadAllBytes(schedule)), "Another offline scan replaced the daily slot.");
            TestAssert.Assert(before.SequenceEqual(File.ReadAllBytes(modulePath)), "Offline worker changed module policy.");
            using var acquired = ModuleManagementStore.AcquireOfflineOwnership(root);
            TestAssert.Assert(acquired != null, "Renewal did not release the host lock.");
            Console.WriteLine("PASS offline renewal service admission, isolated configuration, host lock and one durable scan");
        }
        finally
        {
            // This test runs in a dedicated process. Release the file locks held by SQLite repositories.
            SqliteConnection.ClearAllPools();
            directory.Delete(recursive: true);
        }
    }
}

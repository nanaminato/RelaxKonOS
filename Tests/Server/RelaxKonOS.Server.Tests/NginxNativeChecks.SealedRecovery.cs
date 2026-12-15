using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    private sealed class StoppedFixture : INginxRecoveryStatusReader
    {
        public Task<NginxRecoveryStatus?> InspectAsync(NginxRecoveryImage image, SiteDiskEvidence current,
            CancellationToken ct) => Task.FromResult<NginxRecoveryStatus?>(new(false, true, true, SiteReload.Unknown, null, null));
    }

    private static string RestartPath(string root, Guid id, bool original) =>
        Path.Combine(root, "restart-" + id.ToString("N") + "-" + original);

    private static void SnapshotLedger(string root, Guid id, bool original)
    {
        const string ledger = "webserver-operations.json";
        var data = Directory.CreateDirectory(Path.Combine(RestartPath(root, id, original), "data"));
        File.Copy(Path.Combine(root, "data", ledger), Path.Combine(data.FullName, ledger));
    }

    private static async Task VerifySealedRecoveryAsync(string root, ObservationScope scope, Guid id, bool original)
    {
        var folder = RestartPath(root, id, original);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Provider"] = "memory" }).Build();
        var data = Path.Combine(root, "data");
        var kind = original ? NginxRecordKind.Compensation : NginxRecordKind.Exchange;
        var path = Path.Combine(data, NginxRecoveryVault.RecordName(id, kind));
        var sealedBytes = await File.ReadAllBytesAsync(path);
        async Task Restart(bool pending)
        {
            var host = new TestHostEnvironment(folder);
            var keys = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root, "keys")));
            var recovery = new NginxLocalRecovery(new NginxDirectorySource([Path.Combine(root, "conf")]),
                new NginxRecoveryVault(data, scope.HostId, scope.SubjectId.ToString("N"), keys, TimeProvider.System),
                new StoppedFixture());
            using var store = new WebServerOperationStore(host, new HostOperationJournal(host, config),
                NullLogger<WebServerOperationStore>.Instance, new TestResidentBackgroundLeases(), siteRecovery: recovery);
            await store.StartAsync(default);
            TestAssert.Assert(await store.HasPendingConfigurationBarrierAsync("any", default) == pending,
                "Only authenticated evidence for the actual disk graph can release the recovery barrier.");
            TestAssert.Assert(WebServerOperationStore.ReadPending(host).Any(item => item.OperationId == id) == pending,
                "The reconciled outcome must be durable.");
            await store.StopAsync(default);
        }

        if (!original)
        {
            var unexpected = Path.Combine(data, NginxRecoveryVault.RecordName(id, NginxRecordKind.Compensation));
            await File.WriteAllBytesAsync(unexpected, sealedBytes);
            await Restart(true);
            File.Delete(unexpected);
        }
        var tampered = sealedBytes.ToArray();
        tampered[^1] ^= 1;
        await File.WriteAllBytesAsync(path, tampered);
        await Restart(true);
        await File.WriteAllBytesAsync(path, sealedBytes);
        var target = Path.Combine(root, "conf", "nginx.conf");
        var exact = await File.ReadAllBytesAsync(target);
        await File.AppendAllTextAsync(target, " # third party");
        await Restart(true);
        TestAssert.Assert((await File.ReadAllTextAsync(target)).EndsWith(" # third party"),
            "Startup must not replay the saved configuration.");
        await File.WriteAllBytesAsync(target, exact);
        await Restart(false);
    }
}

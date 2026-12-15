using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Server.WebServer.Native;
using static RelaxKonOS.Server.WebServer.NativeSiteStage;

internal static partial class NginxNativeChecks
{
    private sealed class Execution(string fault, Action<string> checkpoint) : INativeSiteExecution
    {
        public readonly List<string> Calls = [];
        private Task<T> Step<T>(string step, T result)
        {
            Calls.Add(step);
            checkpoint(step);
            return Task.FromResult(result);
        }

        internal Func<CancellationToken, Task>? BeforePrepare;
        public async Task<bool> PrepareAsync(NginxPlannedChange plan, CancellationToken ct)
        {
            if (BeforePrepare != null) await BeforePrepare(ct);
            return await Step("prepare", fault != "prepare");
        }
        public Task<SiteExchange> ExchangeAsync(bool restore, CancellationToken ct) =>
            Step(restore ? "undo" : "swap", fault == (restore ? "drift" : "conflict")
                ? SiteExchange.Conflict : SiteExchange.Applied);
        public Task<bool> ValidateAsync(bool original, CancellationToken ct) =>
            Step(original ? "old-test" : "test", original || fault != "test");
        public Task<SiteReload> ReloadAsync(bool original, CancellationToken ct) =>
            Step(original ? "old-reload" : "reload", (original, fault) switch
            {
                (false, "unknown") => SiteReload.Unknown,
                (false, "reload") or (true, "undo-failed") => SiteReload.Failed,
                _ => SiteReload.Confirmed
            });
        public Task<bool> ProbeAsync(bool original, CancellationToken ct) =>
            Step(original ? "old-probe" : "probe", original || fault is not ("probe" or "drift" or "undo-failed"));
    }

    private static async Task TransactionsAsync(string instance, SiteChangeIntent intent, NginxPlannedChange plan,
        Func<string, Task<NginxPlannedChange>> evaluate)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Provider"] = "memory" }).Build();
        WebServerOperationStore Open(string directory)
        {
            var host = new TestHostEnvironment(directory);
            return new(host, new HostOperationJournal(host, config),
                NullLogger<WebServerOperationStore>.Instance, new TestResidentBackgroundLeases());
        }

        var root = Directory.CreateTempSubdirectory("site-ledger-");
        try
        {
            async Task Run(string fault, NativeSiteStage expected, string sequence)
            {
                var folder = root.CreateSubdirectory(fault);
                const string file = "webserver-operations.json";
                var ledger = Path.Combine(folder.FullName, "data", file);
                var id = Guid.NewGuid();
                var review = plan.Preview.ReviewId;
                var actor = Guid.NewGuid().ToString("N");
                using var store = Open(folder.FullName);
                await store.StartAsync(default);
                var execution = new Execution(fault, step =>
                {
                    if (fault == "audit" && step == "probe") Directory.CreateDirectory(ledger + ".tmp");
                    if (fault != "ok") return;
                    var copy = folder.CreateSubdirectory(step).CreateSubdirectory("data");
                    File.Copy(ledger, Path.Combine(copy.FullName, file));
                });
                var checks = 0;
                Task<NativeSiteCheckpoint> Execute(string request) => store.ExecuteSiteAsync(id, actor, instance,
                    intent, request, _ => { checks++; return evaluate(request); }, execution, default);
                if (fault == "audit")
                {
                    try
                    {
                        await Execute(review);
                        throw new Exception("An undurable terminal checkpoint returned success.");
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                    TestAssert.Assert(await store.HasPendingConfigurationBarrierAsync("other", default)
                        && string.Join(",", execution.Calls) == sequence, "Failed persistence must close admission.");
                    try
                    {
                        await store.StopAsync(default);
                        throw new Exception("Failed audit must also fail the module drain.");
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                    Directory.Delete(ledger + ".tmp");
                    using var restarted = Open(folder.FullName);
                    await restarted.StartAsync(default);
                    TestAssert.Assert(await restarted.ReadSiteChangeAsync(id, actor, default)
                        is { Stage: RecoveryRequired, InterruptedAt: Reloaded }, "Last durable stage survives audit failure.");
                    await restarted.StopAsync(default);
                    return;
                }
                var result = await Execute(review);
                TestAssert.Assert(result.Stage == expected && (await Execute(review)) == result
                    && checks == (fault == "prepare" ? 1 : 2) && string.Join(",", execution.Calls) == sequence,
                    $"Unexpected site transaction {fault}: {result.Stage} {string.Join(",", execution.Calls)}");
                TestAssert.Assert(await store.ReadSiteChangeAsync(id, "other", default) == null
                    && await store.GetAsync(id, default) == null && await store.CancelAsync(id, default) == null,
                    "Only scoped operation queries may read a native site checkpoint.");
                try
                {
                    await Execute(new string('x', review.Length));
                    throw new Exception("Operation id was reused with another review.");
                }
                catch (InvalidOperationException e) when (e.Message == "nginx.operation_conflict") { }
                var raw = await File.ReadAllTextAsync(ledger);
                TestAssert.Assert(!raw.Contains("example") && !raw.Contains("nginx.conf") && !raw.Contains(review),
                    "The operation ledger must not contain site text, file paths or review secrets.");
                await store.StopAsync(default);
                using var reopened = Open(folder.FullName);
                await reopened.StartAsync(default);
                TestAssert.Assert(await reopened.ReadSiteChangeAsync(id, actor, default) == result
                    && await reopened.HasPendingConfigurationBarrierAsync("other-ref", default) == (expected == RecoveryRequired),
                    "Restart must retain the exact operation outcome and barrier.");
                await reopened.StopAsync(default);
                if (fault != "ok") return;
                foreach (var step in execution.Calls)
                {
                    using var interrupted = Open(Path.Combine(folder.FullName, step));
                    await interrupted.StartAsync(default);
                    var recovered = await interrupted.ReadSiteChangeAsync(id, actor, default);
                    var pending = step != "prepare";
                    TestAssert.Assert(recovered?.Stage == (pending ? RecoveryRequired : Rejected)
                        && (recovered.Proof != null) == pending && (recovered.InterruptedAt != null) == pending
                        && await interrupted.HasPendingConfigurationBarrierAsync("unrelated", default) == pending,
                        $"Startup classified interrupted {step} incorrectly.");
                    await interrupted.StopAsync(default);
                }
            }

            if (!plan.Preview.RequiresReload)
            {
                await Run("stopped", DiskVerified, "prepare,swap,test");
                return;
            }
            const string applied = "prepare,swap,test,reload,probe";
            const string undo = ",undo,old-test,old-reload,old-probe";
            await Run("ok", Verified, applied);
            await Run("audit", RecoveryRequired, applied);
            await Run("prepare", Rejected, "prepare");
            await Run("conflict", Conflict, "prepare,swap");
            await Run("test", Restored, "prepare,swap,test" + undo);
            await Run("reload", Restored, "prepare,swap,test,reload" + undo);
            await Run("probe", Restored, applied + undo);
            await Run("drift", RecoveryRequired, applied + ",undo");
            await Run("undo-failed", RecoveryRequired, applied + ",undo,old-test,old-reload");
            await Run("unknown", RecoveryRequired, "prepare,swap,test,reload");
        }
        finally { root.Delete(true); }
    }
}

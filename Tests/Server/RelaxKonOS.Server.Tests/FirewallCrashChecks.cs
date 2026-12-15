using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Storage.Sqlite;
using static RelaxKonOS.Protocol.Firewall.FirewallOperationPhase;

internal static class FirewallCrashChecks
{
    internal static async Task RunAsync()
    {
        foreach (var (point, live, recovered, effects) in new[]
        {
            ("prepared", Prepared, NotDispatched, 0),
            ("dispatching", Dispatching, Unconfirmed, 0),
            ("applied", Dispatching, Unconfirmed, 1),
            ("receipt", Dispatching, Verified, 1),
            ("committed", Committed, Verified, 1),
            ("restoring", Restoring, RecoveryRequired, 1),
            ("restored", Restoring, Restored, 2)
        })
        {
            var root = Directory.CreateTempSubdirectory("rk-firewall-crash-");
            try
            {
                var id = Guid.NewGuid();
                await HostGlobalMigrationRunner.MigrateAsync(new SqliteConnectionStringBuilder
                    { DataSource = Path.Combine(root.FullName, "host.db"), Pooling = false }.ToString(), default);
                var reader = new Fixture(root.FullName, "query", id);
                using var worker = DockerProcessRecoveryChecks.StartWorker("--firewall-reviewed-worker",
                    root.FullName, point, id.ToString("N"));
                FirewallOperationRequest request;
                try
                {
                    var line = await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
                    request = JsonSerializer.Deserialize<FirewallOperationRequest>(line ?? throw new Exception("Missing barrier"))!;
                    var active = await reader.Engine.GetOperationAsync(reader.Grant, id, default);
                    TestAssert.Assert(!worker.HasExited && active?.Phase == live && reader.Reads == 0,
                        "Recovery raced the active firewall process at " + point);
                    worker.Kill();
                    await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                }
                finally { await DockerProcessRecoveryChecks.StopWorkerAsync(worker); }

                var result = await reader.Engine.GetOperationAsync(reader.Grant, id, default);
                var replay = await reader.Engine.ApplyRuleChangeAsync(reader.Grant, request, default);
                TestAssert.Assert(result?.Phase == recovered && replay == result &&
                    (File.Exists(reader.Effects) ? File.ReadAllLines(reader.Effects).Length : 0) == effects,
                    $"Unexpected recovery after {point}: {result?.Phase}");
                Console.WriteLine($"PASS Firewall process loss at {point} -> {recovered}, native effects={effects}.");
            }
            finally { root.Delete(true); }
        }
    }

    internal static async Task WorkerAsync(string root, string point, Guid id)
    {
        var fixture = new Fixture(root, point, id);
        var snapshot = await fixture.Observer.ReadAsync(fixture.Grant, default);
        var target = snapshot.Rules.Items.First();
        var change = new FirewallRuleChange(FirewallRuleChangeKind.Remove, snapshot.RuleSetRevision,
            target.ResourceKey, target.Revision, null);
        var preview = await fixture.Review.PreviewRuleChangeAsync(fixture.Grant, change, default);
        fixture.Request = new(id, change, preview.ReviewId!);
        await fixture.Engine.ApplyRuleChangeAsync(fixture.Grant, fixture.Request, default);
        throw new Exception("Firewall interruption point was not reached");
    }

    private sealed class Fixture : IConditionalFirewallHost<VerifiedFirewallChange>
    {
        private readonly string point;
        private readonly string receipt;
        internal readonly string Effects;
        internal readonly FirewallReadGrant Grant;
        internal readonly FirewallRuleObservation Observer;
        internal readonly FirewallRuleReview Review;
        internal readonly ReviewedFirewallDeployment Engine;
        internal FirewallOperationRequest? Request;
        internal int Reads;
        private int inspections;

        internal Fixture(string root, string point, Guid id)
        {
            this.point = point;
            Effects = Path.Combine(root, "effects");
            receipt = Path.Combine(root, "native-receipt");
            Grant = new(new("fixture", id, id, id, Guid.NewGuid(), "firewall", ObservationPolicy.Firewall, null),
                Guid.NewGuid(), HostPlatformKind.Linux);
            var provider = new FirewallRuleReviewChecks.Reader();
            var keys = DataProtectionProvider.Create(Directory.CreateDirectory(Path.Combine(root, "keys")));
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Storage:Provider"] = "sqlite", ["Storage:DatabasePath"] = Path.Combine(root, "host.db") }).Build();
            var refs = new FirewallReferenceLedger(config, new TestHostEnvironment(root), keys);
            var journal = new FirewallOperationJournal<VerifiedFirewallChange>(refs, keys, TimeProvider.System);
            static Task<bool> Allow(FirewallReadGrant g, CancellationToken ct) => Task.FromResult(true);
            Observer = new(provider, provider, TimeProvider.System, Allow);
            var until = DateTimeOffset.UtcNow.AddMinutes(2);
            Review = new(Observer, TimeProvider.System, Allow, async (_, change, _) =>
            {
                if (++inspections == 3) await Barrier("prepared");
                return new(change.ExpectedRuleSetRevision!, null, "before", "refs", false, false,
                    true, true, "management", "console", "recovery", until);
            });
            Engine = new(Review, journal, this, TimeProvider.System, Allow, (_, _, _) => Task.FromResult(point != "query"));
        }

        private async Task Barrier(string name)
        {
            if (point != name) return;
            Console.WriteLine(JsonSerializer.Serialize(Request));
            await Console.Out.FlushAsync();
            await Task.Delay(Timeout.Infinite);
        }

        public Task<FirewallRecoveryPlan<VerifiedFirewallChange>> PrepareAsync(Guid id, VerifiedFirewallChange approved, CancellationToken ct) =>
            Task.FromResult(new FirewallRecoveryPlan<VerifiedFirewallChange>(id, approved, "after", "sealed-original"));

        public async Task<FirewallNativeReceipt> ApplyIfCurrentAsync(FirewallRecoveryPlan<VerifiedFirewallChange> plan, CancellationToken ct)
        {
            await Barrier("dispatching");
            await File.AppendAllLinesAsync(Effects, ["apply"], ct);
            await Barrier("applied");
            var proof = new FirewallNativeReceipt(plan.OperationId, "recovery", FirewallNativeOutcome.Applied, "after");
            await File.WriteAllBytesAsync(receipt, JsonSerializer.SerializeToUtf8Bytes(proof), ct);
            await Barrier("receipt");
            return proof;
        }

        public async Task<FirewallNativeReceipt?> ReadReceiptAsync(FirewallRecoveryPlan<VerifiedFirewallChange> plan, CancellationToken ct)
        {
            Reads++;
            return File.Exists(receipt) ? JsonSerializer.Deserialize<FirewallNativeReceipt>(await File.ReadAllBytesAsync(receipt, ct)) : null;
        }

        public async Task<FirewallChecks> CheckAsync(FirewallRecoveryPlan<VerifiedFirewallChange> plan, bool original, CancellationToken ct)
        {
            await Barrier("committed");
            return new(original ? "before" : "after", true, true, point is not ("restoring" or "restored"));
        }

        public async Task<FirewallNativeReceipt> RestoreIfCurrentAsync(FirewallRecoveryPlan<VerifiedFirewallChange> plan, CancellationToken ct)
        {
            await Barrier("restoring");
            await File.AppendAllLinesAsync(Effects, ["restore"], ct);
            var proof = new FirewallNativeReceipt(plan.OperationId, "recovery", FirewallNativeOutcome.Restored, "before");
            await File.WriteAllBytesAsync(receipt, JsonSerializer.SerializeToUtf8Bytes(proof), ct);
            await Barrier("restored");
            return proof;
        }
    }
}

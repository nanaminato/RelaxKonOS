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
        foreach (var kind in new[] { "rule", "enabled", "defaults" })
        foreach (var (point, live, recovered, effects) in new[]
        {
            ("prepared", Prepared, NotDispatched, 0),
            ("dispatching", Dispatching, Unconfirmed, 0),
            ("applied", Dispatching, Unconfirmed, 1),
            ("receipt", Dispatching, Verified, 1),
            ("independent", Dispatching, Restored, 2),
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
                var ledger = Path.Combine(root.FullName, "host.db");
                var reader = new Fixture(root.FullName, kind, "query", id);
                using var worker = DockerProcessRecoveryChecks.StartWorker("--firewall-reviewed-worker",
                    root.FullName, kind + ":" + point, id.ToString("N"));
                string request;
                try
                {
                    var line = await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
                    request = line ?? throw new Exception("Missing barrier");
                    var active = await reader.QueryAsync(id);
                    TestAssert.Assert(!worker.HasExited && active?.Phase == live && reader.Reads == 0,
                        "Recovery raced the active firewall process at " + point);
                    TestAssert.Assert(!PurgeSafety.FirewallSettled(ledger), "Active firewall operation allowed deactivation");
                    worker.Kill();
                    await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                }
                finally { await DockerProcessRecoveryChecks.StopWorkerAsync(worker); }

                TestAssert.Assert(!PurgeSafety.FirewallSettled(ledger), "Interrupted operation allowed deactivation");
                var result = await reader.QueryAsync(id);
                TestAssert.Assert(PurgeSafety.FirewallSettled(ledger) == (recovered is NotDispatched or Verified or Restored),
                    "Firewall deactivation disagreed with recovered receipt: " + recovered);
                var replay = await reader.ReplayAsync(request);
                TestAssert.Assert(result?.Phase == recovered && replay == result &&
                    (File.Exists(reader.Effects) ? File.ReadAllLines(reader.Effects).Length : 0) == effects,
                    $"Unexpected recovery after {point}: {result?.Phase}");
                Console.WriteLine($"PASS Firewall {kind} process loss at {point} -> {recovered}, native effects={effects}.");
            }
            finally { root.Delete(true); }
        }
    }

    internal static async Task WorkerAsync(string root, string point, Guid id)
    {
        var parts = point.Split(':');
        var fixture = new Fixture(root, parts[0], parts[1], id);
        var snapshot = await fixture.Observer.ReadAsync(fixture.Grant, default);
        if (parts[0] == "rule")
        {
            var target = snapshot.Rules.Items.First();
            var change = new FirewallRuleChange(FirewallRuleChangeKind.Remove, snapshot.RuleSetRevision,
                target.ResourceKey, target.Revision, null);
            var preview = await fixture.Review.PreviewRuleChangeAsync(fixture.Grant, change, default);
            var request = new FirewallOperationRequest(id, change, preview.ReviewId!);
            fixture.Request = JsonSerializer.Serialize(request);
            await fixture.Engine.ApplyRuleChangeAsync(fixture.Grant, request, default);
        }
        else
        {
            var intent = parts[0] switch
            {
                "enabled" => new FirewallPolicyIntent(FirewallPolicyAction.SetEnabled, snapshot.RuleSetRevision!, false),
                "defaults" => new FirewallPolicyIntent(FirewallPolicyAction.SetDefaults, snapshot.RuleSetRevision!, null, "deny", "deny"),
                _ => throw new InvalidDataException()
            };
            var preview = await fixture.PolicyReview.PreviewAsync(fixture.Grant, intent, default);
            var request = new FirewallPolicyRequest(id, intent, preview.ReviewId!);
            fixture.Request = JsonSerializer.Serialize(request);
            await fixture.PolicyEngine.ApplyPolicyAsync(fixture.Grant, request, default);
        }
        throw new Exception("Firewall interruption point was not reached");
    }

    private sealed class Fixture
    {
        private readonly string point;
        private readonly string receipt;
        internal readonly string Effects;
        internal readonly FirewallReadGrant Grant;
        internal readonly FirewallRuleObservation Observer;
        internal readonly FirewallRuleReview Review;
        internal readonly ReviewedFirewallDeployment Engine;
        internal readonly FirewallPolicyReview PolicyReview;
        internal readonly ReviewedPolicyDeployment PolicyEngine;
        private readonly string kind;
        internal string? Request;

        internal Task<FirewallReceipt?> QueryAsync(Guid id) => kind == "rule"
            ? Engine.GetOperationAsync(Grant, id, default)
            : PolicyEngine.GetOperationAsync(Grant, id, default);

        internal Task<FirewallReceipt> ReplayAsync(string request) => kind == "rule"
            ? Engine.ApplyRuleChangeAsync(Grant, JsonSerializer.Deserialize<FirewallOperationRequest>(request)!, default)
            : PolicyEngine.ApplyPolicyAsync(Grant, JsonSerializer.Deserialize<FirewallPolicyRequest>(request)!, default);

        internal int Reads;
        private int inspections;

        internal Fixture(string root, string kind, string point, Guid id)
        {
            this.kind = kind;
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
            Engine = new(Review, journal, new Host<VerifiedFirewallChange>(this), TimeProvider.System, Allow,
                (_, _, _) => Task.FromResult(point != "query"));
            PolicyReview = new(Observer, TimeProvider.System, (_, _, _) => Task.FromResult(true), async (_, change, _) =>
            {
                if (++inspections == 3) await Barrier("prepared");
                return new(change.ExpectedRevision, "before", true, true, "management", "console", "recovery",
                    "allow-test", "deny-test", until);
            });
            PolicyEngine = new(PolicyReview, new(refs, keys, TimeProvider.System), new Host<VerifiedFirewallPolicy>(this),
                TimeProvider.System, Allow, (_, _, _, _) => Task.FromResult(point != "query"));
        }

        private async Task Barrier(string name)
        {
            if (point != name) return;
            Console.WriteLine(Request);
            await Console.Out.FlushAsync();
            await Task.Delay(Timeout.Infinite);
        }

        private sealed class Host<TApproval>(Fixture fixture) : IConditionalFirewallHost<TApproval>
        {
            public Task<FirewallRecoveryPlan<TApproval>> PrepareAsync(Guid id, TApproval approved, CancellationToken ct) =>
                Task.FromResult(new FirewallRecoveryPlan<TApproval>(id, approved, "after", "sealed-original"));

            public async Task<FirewallNativeReceipt> ApplyIfCurrentAsync(FirewallRecoveryPlan<TApproval> plan, CancellationToken ct)
            {
                await fixture.Barrier("dispatching");
                await File.AppendAllLinesAsync(fixture.Effects, ["apply"], ct);
                await fixture.Barrier("applied");
                var proof = new FirewallNativeReceipt(plan.OperationId, "recovery", FirewallNativeOutcome.Applied, "after");
                await File.WriteAllBytesAsync(fixture.receipt, JsonSerializer.SerializeToUtf8Bytes(proof), ct);
                if (fixture.point == "independent")
                {
                    await RestoreIfCurrentAsync(plan, ct);
                    await fixture.Barrier("independent");
                }
                await fixture.Barrier("receipt");
                return proof;
            }

            public async Task<FirewallNativeReceipt?> ReadReceiptAsync(FirewallRecoveryPlan<TApproval> plan, CancellationToken ct)
            {
                fixture.Reads++;
                return File.Exists(fixture.receipt) ? JsonSerializer.Deserialize<FirewallNativeReceipt>(await File.ReadAllBytesAsync(fixture.receipt, ct)) : null;
            }

            public async Task<FirewallChecks> CheckAsync(FirewallRecoveryPlan<TApproval> plan, bool original, CancellationToken ct)
            {
                await fixture.Barrier("committed");
                return new(original ? "before" : "after", true, true, fixture.point is not ("restoring" or "restored"));
            }

            public async Task<FirewallNativeReceipt> RestoreIfCurrentAsync(FirewallRecoveryPlan<TApproval> plan, CancellationToken ct)
            {
                await fixture.Barrier("restoring");
                await File.AppendAllLinesAsync(fixture.Effects, ["restore"], ct);
                var proof = new FirewallNativeReceipt(plan.OperationId, "recovery", FirewallNativeOutcome.Restored, "before");
                await File.WriteAllBytesAsync(fixture.receipt, JsonSerializer.SerializeToUtf8Bytes(proof), ct);
                await fixture.Barrier("restored");
                return proof;
            }
        }
    }
}

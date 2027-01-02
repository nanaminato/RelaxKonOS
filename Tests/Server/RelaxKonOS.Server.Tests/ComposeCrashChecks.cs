using System.Text.Json;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Protocol.UserExecution;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Storage.Sqlite;

internal static class ComposeCrashChecks
{
    internal static async Task RunAsync()
    {
        foreach (var phase in new[] { "prepared", "dispatching", "applied", "recorded" })
        {
            var root = Directory.CreateTempSubdirectory("rk-reviewed-");
            try
            {
                var id = Guid.NewGuid();
                var fixture = new Fixture(root.FullName, phase, id);
                await HostGlobalMigrationRunner.MigrateAsync(new SqliteConnectionStringBuilder
                    { DataSource = fixture.PathToDb, Pooling = false }.ToString(), default);
                await File.WriteAllTextAsync(Path.Combine(root.FullName, "compose.yml"), "services: {api: {image: app:1}}");
                using var worker = DockerProcessRecoveryChecks.StartWorker("--docker-reviewed-worker",
                    root.FullName, phase, id.ToString("N"));
                var service = fixture.Service();
                ComposeDeployIntent intent;
                try
                {
                    var line = await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
                    intent = JsonSerializer.Deserialize<ComposeDeployIntent>(line ?? throw new Exception("Missing barrier"))!;
                    var current = await service.ReconcileAsync(fixture.Grant, id, default);
                    TestAssert.Assert(!worker.HasExited && fixture.Reads == 0 &&
                        current?.Phase == (phase == "prepared" ? ComposePhase.Prepared :
                            phase == "recorded" ? ComposePhase.CompletionRecorded : ComposePhase.Dispatching),
                        "Recovery raced a live dispatcher in a different process");
                    worker.Kill();
                    await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                    TestAssert.Assert(worker.ExitCode != 0, "Expected abrupt worker exit");
                }
                finally { await DockerProcessRecoveryChecks.StopWorkerAsync(worker); }

                var result = await service.ReconcileAsync(fixture.Grant, id, default);
                var expected = phase switch
                {
                    "prepared" => ComposePhase.NotDispatched,
                    "dispatching" or "applied" => ComposePhase.Unconfirmed,
                    _ => ComposePhase.Verified
                };
                TestAssert.Assert(result?.Phase == expected && fixture.Reads == (phase == "recorded" ? 1 : 0),
                    $"Wrong recovery state after {phase}: {result?.Phase}, reads={fixture.Reads}");
                File.Delete(Path.Combine(root.FullName, "compose.yml"));
                TestAssert.Assert(await fixture.Service().ApplyAsync(fixture.Grant, id, intent, default) == result &&
                    fixture.Renders == 0 && fixture.Writes == 0 &&
                    (phase is "applied" or "recorded" ? File.ReadAllLines(fixture.Witness).SequenceEqual([id.ToString("N")])
                        : !File.Exists(fixture.Witness)), "Retry dispatched or depended on a removed source");
                Console.WriteLine($"PASS reviewed Compose process loss at {phase} -> {expected}, no redispatch.");
            }
            finally { root.Delete(true); }
        }
    }

    internal static async Task WorkerAsync(string root, string phase, Guid id)
    {
        var fixture = new Fixture(root, phase, id);
        var target = new ComposeSourceTarget("project", "revision");
        var selected = await fixture.Sources.SelectAsync(fixture.Grant, target,
            new(root, ["compose.yml"], [], []), default);
        var preview = await fixture.Sources.PreviewAsync(fixture.Grant, target, selected.SourceRef,
            Fixture.Allowed, fixture, default);
        fixture.Intent = new(target, selected.SourceRef, preview.ReviewId ?? throw new Exception("No review"));
        await fixture.Service().ApplyAsync(fixture.Grant, id, fixture.Intent, default);
        throw new Exception("Failed to reach crash barrier");
    }

    private sealed class Fixture : IComposePreviewRenderer, IComposeSourceAccess, IReviewedComposeHost
    {
        private readonly string root;
        private readonly string phase;
        internal readonly DockerReadGrant Grant;
        internal readonly DockerComposeSources Sources;
        internal ComposeDeployIntent? Intent;
        internal int Renders, Reads, Writes;
        internal string PathToDb => Path.Combine(root, "host.db");
        internal string Witness => Path.Combine(root, "effect");

        internal Fixture(string root, string phase, Guid id)
        {
            this.root = root;
            this.phase = phase;
            Grant = new(new("host", id, id, id, Guid.NewGuid(), "docker", ObservationPolicy.Docker, null),
                Guid.NewGuid(), "fixture", "engine");
            Sources = new(this, Observe, TimeProvider.System);
        }

        internal static Task<bool> Allowed(DockerReadGrant grant, CancellationToken ct) => Task.FromResult(true);

        internal ReviewedComposeDeployment Service()
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Storage:Provider"] = "sqlite", ["Storage:DatabasePath"] = PathToDb }).Build();
            var keys = DataProtectionProvider.Create(Directory.CreateDirectory(Path.Combine(root, "keys")));
            return new(new(config, new TestHostEnvironment(root), keys, TimeProvider.System),
                Sources, this, this, TimeProvider.System, Allowed, token => Allowed(Grant, token));
        }

        private static Task<DockerInventorySnapshot> Observe(DockerReadGrant grant, CancellationToken ct)
        {
            var summary = ObservationSummary.Create(DateTimeOffset.UtcNow,
                [new("docker.container", ObservationSourceStatus.Succeeded, [])]);
            return Task.FromResult(new DockerInventorySnapshot(new(summary, []),
                new(summary, [new("docker.compose", "project", "native", "revision",
                    new("team", [new("fixture", "api", "running")], false, []), [])])));
        }

        public Task<PinnedInputSet> ReadAsUserAsync(ObservationScope scope, string directory,
            IReadOnlyList<string> files, CancellationToken ct)
        {
            if (scope != Grant.Scope || directory != root || !files.SequenceEqual(["compose.yml"]))
                throw new UnauthorizedAccessException();
            return PinnedInputSetReader.ReadAsync(root, files, ct);
        }

        private async Task Barrier(string at)
        {
            if (phase != at || Intent == null) return;
            Console.WriteLine(JsonSerializer.Serialize(Intent));
            await Console.Out.FlushAsync();
            await Task.Delay(Timeout.InfiniteTimeSpan);
        }

        public async Task<ComposeRenderResult> RenderAsync(string project, IReadOnlyList<ComposeSourceInput> inputs,
            IReadOnlyList<string> profiles, CancellationToken ct)
        {
            if (++Renders == 3) await Barrier("prepared");
            return new("fixture", """{"name":"team","services":{"api":{"image":"app:1"}}}"""u8.ToArray(), false);
        }

        public async Task<ComposeCompletion> DispatchAsync(DockerReadGrant grant, Guid operation, VerifiedComposeCandidate candidate,
            Func<CancellationToken, Task<bool>> canObserve, Func<CancellationToken, Task> beginDispatch, CancellationToken ct)
        {
            await beginDispatch(ct);
            Writes++;
            await Barrier("dispatching");
            await File.AppendAllLinesAsync(Witness, [operation.ToString("N")], ct);
            var completion = Inventory.Complete(grant, operation, candidate);
            await File.WriteAllBytesAsync(Path.Combine(root, "members.json"), JsonSerializer.SerializeToUtf8Bytes(Inventory.Rows), ct);
            await Barrier("applied");
            return completion;
        }

        internal readonly ComposeReadbackFixture Inventory = new();
        public IDockerInventoryReader OpenInventory(DockerReadGrant grant)
        {
            Barrier("recorded").GetAwaiter().GetResult();
            Reads++;
            Inventory.Rows = JsonSerializer.Deserialize<EngineFact[]>(File.ReadAllBytes(Path.Combine(root, "members.json")))!;
            return Inventory;
        }
    }
}

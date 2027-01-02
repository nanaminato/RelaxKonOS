using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Server.Observations;

internal static class ReviewedComposeLiveChecks
{
    // The paired script owns the uniquely named fixture and checks cleanup by project label.
    internal static async Task RunAsync(Guid token, string original, string binary, string digest)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = budget.Token;
        var project = $"rkcheck{token:N}";
        var scope = new ObservationScope(Environment.MachineName, Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), "docker", ObservationPolicy.Docker, null);
        var engine = new DockerCliEngineService(new(), new DisabledDockerProxyResolver(), NullLogger<DockerCliEngineService>.Instance);
        var grant = await LocalDockerInventoryReader.AuthorizeAsync(engine, scope, null, ct)
            ?? throw new InvalidOperationException("No local engine.");
        if (grant.Endpoint != "npipe:////./pipe/dockerDesktopLinuxEngine" || !DockerResourceCatalog.IsFullId(original))
            throw new InvalidOperationException("Expected Desktop fixture.");
        static Task<bool> Allowed(CancellationToken _) => Task.FromResult(true);
        Task<bool> Current(DockerReadGrant expected, CancellationToken _) => Task.FromResult(expected == grant);
        Task<DockerInventorySnapshot> Observe(DockerReadGrant expected, CancellationToken cancellation) =>
            LocalDockerInventoryReader.ObserveAsync(expected, null, Allowed, cancellation);
        var catalog = await LocalDockerInventoryReader.CatalogAsync(grant, null, Allowed, ct);
        if (catalog?.Containers.Single(c => c.Id == original) is not { } container ||
            container.Names != project + "-probe-1" || container.Image != project + ":local")
            throw new InvalidOperationException("Fixture identity mismatch.");
        var selected = (await Observe(grant, ct)).Projects.Items.Single(p => p.Value.Name == project);
        var target = new ComposeSourceTarget(selected.ResourceKey, selected.Revision);
        var directory = Directory.CreateTempSubdirectory("compose-live-");
        try
        {
            var root = directory.FullName;
            await File.WriteAllTextAsync(Path.Combine(root, "compose.yml"),
                $"services:\n  probe:\n    image: {project}:local\n    environment:\n      RK_CHECK: reviewed\n", ct);
            var clock = TimeProvider.System;
            var renderer = new IsolatedComposeRenderer(binary, digest);
            var sources = new DockerComposeSources(new DockerComposeSourceChecks.Access(scope, root), Observe, clock);
            var ticket = await sources.SelectAsync(grant, target, new(root, ["compose.yml"], [], []), ct);
            var preview = await sources.PreviewAsync(grant, target, ticket.SourceRef, Current, renderer, ct);
            if (preview.ReviewId == null) throw new Exception("Review blocked: " + string.Join(",", preview.Issues));
            var intent = new ComposeDeployIntent(target, ticket.SourceRef, preview.ReviewId);
            var database = Path.Combine(root, "host.db");
            await HostGlobalMigrationRunner.MigrateAsync(new SqliteConnectionStringBuilder
                { DataSource = database, Pooling = false }.ToString(), ct);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Storage:Provider"] = "sqlite", ["Storage:DatabasePath"] = database }).Build();
            var keys = directory.CreateSubdirectory("keys");
            using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var publisher = new Disconnect(renderer, request);
            var host = new LocalReviewedComposeHost(publisher, clock, g => LocalDockerInventoryReader.Open(g.Endpoint));
            ReviewedComposeDeployment Open() => new(new(config, new TestHostEnvironment(root),
                DataProtectionProvider.Create(keys), clock), sources, renderer, host, clock, Current, Allowed);
            var operation = Guid.NewGuid();
            var receipt = await Open().ApplyAsync(grant, operation, intent, request.Token);
            TestAssert.Assert(request.IsCancellationRequested && receipt.Phase == ComposePhase.Verified &&
                await Open().ReconcileAsync(grant, operation, ct) == receipt &&
                await Open().ApplyAsync(grant, operation, intent, ct) == receipt && publisher.Writes == 1,
                "Live receipt missing, unverified or dispatched twice: " + receipt.Phase);
            Console.WriteLine("PASS live Compose selection, review, cancellation after Dispatching, up, ps, Verified, journal reopen and replay with one launch.");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            directory.Delete(true);
        }
    }

    private sealed class Disconnect(IComposePublisher publisher, CancellationTokenSource request) : IComposePublisher
    {
        internal int Writes;
        public Task<IReadOnlyList<string>> PublishAsync(DockerReadGrant grant, VerifiedComposeCandidate candidate,
            Func<CancellationToken, Task> beforeLaunch, CancellationToken ct) =>
            publisher.PublishAsync(grant, candidate, async token =>
            {
                await beforeLaunch(token);
                if (++Writes != 1) throw new InvalidOperationException("Duplicate launch.");
                request.Cancel();
                Console.WriteLine("PASS live Compose cancelled request after durable dispatch and before up.");
            }, ct);
    }
}

using RelaxKonOS.ServerModule.Git.Contracts;
using Microsoft.AspNetCore.DataProtection;
using System.Runtime.Loader;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Git;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Storage;

internal static class GitBuildNativeChecks
{
    internal static async Task RunAsync(string mode, string root, string branch, string commit)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists(Path.Combine(root, "private-engine")))
            throw new InvalidOperationException("The private Linux Git build fixture is required.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(100));
        var ct = deadline.Token;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GitBuilds:RootDirectory"] = "builds",
            ["GitBuilds:AllowedHosts:0"] = "repo.mb03.test",
            ["GitBuilds:BuilderName"] = "mb03-live",
            ["GitBuilds:BuilderContainer"] = "mb03-builder",
            ["GitBuilds:BuilderNetwork"] = "mb03-git",
        });
        builder.Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        var modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.GitId });
        modules.ConfigureServices(builder, ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory"));
        await using var app = builder.Build();
        var git = app.Services.GetRequiredService<IGitBuildService>();
        var residency = app.Services.GetRequiredService<ModuleResidencyCoordinator>();
        var factory = (GitModuleRuntimeFactory)modules.RuntimeFactories.Single();
        var owner = Guid.Parse(File.ReadAllText(Path.Combine(root, "owner")));
        var body = new GitBuildRequest("https://repo.mb03.test/mb03/source.git", $"refs/heads/{branch}", commit, ".", "Dockerfile");
        var key = $"native-build-{branch}";
        var ledger = Path.Combine(root, "builds", "builds.json");

        if (mode == "refuse")
        {
            try
            {
                await git.StartAsync(owner, body, key, static () => true, ct);
                throw new InvalidOperationException("Unexpected Git build admission.");
            }
            catch (GitBuildProblem error) when (error.Code == "git-build.builder-unavailable") { }
            Require(!File.Exists(ledger), "refused before recording any build");
            Console.WriteLine($"PASS Git build target refused before admission ({branch})");
            return;
        }

        if (mode is "remove" or "removed")
        {
            var checkpoint = Path.Combine(root, "removed-history");
            if (mode == "remove")
            {
                var original = git.Builds(owner).Single(x => x.State == "succeeded");
                var scope = new BusinessRemovalScope(owner, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
                var review = GitHistoryRemoval.Review(git, scope, original.Id)!;
                var request = new GitHistoryRemovalRequest(review, GitHistoryRemovalReview.Target, original.Id);
                var receipt = new GitHistoryRemovalReceipt(review.PlanId, review.DataId, original.Id);
                Require(GitHistoryRemoval.Apply(git, scope, original.Id, request, () => true, ct) == receipt &&
                    GitHistoryRemoval.Apply(git, scope, original.Id, request, () => true, ct) == receipt, "remove and retry");
                File.WriteAllLines(checkpoint, [scope.WorkspaceId.ToString(), review.PlanId, original.Id.ToString()]);
            }
            var fields = File.ReadAllLines(checkpoint);
            var removed = Guid.Parse(fields[2]);
            Require(git.HistoryRemovalReceipt(owner, Guid.Parse(fields[0]), fields[1]) ==
                new GitHistoryRemovalReceipt(fields[1], GitHistoryRemovalReview.Target, removed) &&
                git.Get(owner, removed) == null && !File.ReadAllText(ledger).Contains(body.RepositoryUrl, StringComparison.Ordinal),
                "history gone, receipt retained");
            try
            {
                await git.StartAsync(owner, body, key, static () => true, ct);
                throw new InvalidOperationException("A removed build key was reused.");
            }
            catch (GitBuildProblem error) when (error.Code == "git-build.idempotency-conflict") { }
            Console.WriteLine($"PASS GIT BUILDKIT HISTORY {mode.ToUpperInvariant()} receipt and no redispatch");
            return;
        }

        if (mode == "recover")
        {
            var operation = await git.StartAsync(owner, body, key, static () => true, ct);
            var id = operation.Id;
            Require(id == Guid.Parse(File.ReadAllText(Path.Combine(root, "crash-id")))
                && operation.State == "interrupted" && operation.ProblemCode == "git-build.interrupted"
                && git.Get(owner, id)?.FinishedAt == operation.FinishedAt, "original durable interruption");
            try
            {
                await git.StartAsync(owner, body, "different-recovery-key", static () => true, ct);
                throw new InvalidOperationException("The unresolved build admitted another executor.");
            }
            catch (GitBuildProblem error) when (error.Code == "git-build.recovery-required") { }
            Require(git.HistoryRemovalRevision(owner, id) == null, "uncertain dispatch prevents history deletion");
            Require(await residency.TrySleepAsync(RelaxKonOS.Server.Startup.ServerModules.GitId, ct) == "module-release-blocked", "uncertain dispatch blocks release");
            Console.WriteLine($"PASS GIT BUILDKIT CRASH RECOVERY: {id}; original receipt and dispatch gate");
            return;
        }

        if (mode == "success")
        {
            using var change = LocalEngineWrites.TryChange() ?? throw new Exception("Unexpected competing build");
            try
            {
                await git.StartAsync(owner, body, key, static () => true, ct);
                throw new Exception("Build entered during an Engine write");
            }
            catch (GitBuildProblem problem) when (problem.Code == "git-build.busy" && problem.Status == 409) { }
            Require(!File.Exists(ledger) && !residency.HasBackgroundWork(RelaxKonOS.Server.Startup.ServerModules.GitId),
                "Rejected build created a receipt or retained work");
            Console.WriteLine("PASS Git refused concurrent Docker change before queueing, key remains reusable");
        }

        var (terminal, code) = await ExecuteAndReleaseAsync(git, residency, factory, mode, root, ledger, owner, body, key, ct);
        Require(AssemblyLoadContext.GetLoadContext(terminal.Logs.GetType().Assembly)?.IsCollectible == false,
            "the original receipt holds Host-owned log storage");
        Require(await CollectAsync(code, ct), "the real build ALC is collected while the original receipt remains reachable");
        using var engineChange = LocalEngineWrites.TryChange() ?? throw new Exception("Build retained Engine after drain");
        var replay = await git.StartAsync(owner, body, key, static () => true, ct);
        Require(replay.Id == terminal.Id && replay.FinishedAt == terminal.FinishedAt && replay.State == terminal.State
            && factory.LastCodeReference != code, "a fresh generation reopens the original receipt");
        Console.WriteLine($"PASS GIT BUILDKIT {mode.ToUpperInvariant()}: {terminal.Id}; actual ALC collected; original receipt reopened");
    }

    private static async Task<(GitBuildOperationDto Terminal, WeakReference Code)> ExecuteAndReleaseAsync(IGitBuildService git,
        ModuleResidencyCoordinator residency, GitModuleRuntimeFactory factory, string mode, string root, string ledger,
        Guid owner, GitBuildRequest body, string key, CancellationToken ct)
    {
        var operation = await git.StartAsync(owner, body, key, static () => true, ct);
        var id = operation.Id;
        var image = $"relaxkonos-git:build-{id:N}";
        if (mode is "cancel" or "crash")
        {
            await WaitAsync(() => File.Exists(Path.Combine(root, "fetch-entered")));
            Require(GitBuildLedger.ReadLedger(ledger).Builds.Single(entry => entry.Operation.Id == id).DispatchStarted == true
                && residency.HasBackgroundWork(RelaxKonOS.Server.Startup.ServerModules.GitId)
                && await residency.TrySleepAsync(RelaxKonOS.Server.Startup.ServerModules.GitId, ct) == "module-active-work", "real HTTPS fetch holds the original generation");
            Require(LocalEngineWrites.TryChange() == null, "Docker change admitted during Git fetch");
            Require((await git.StartAsync(owner, body, key, static () => true, ct)).Id == id, "Active replay lost the original receipt");
            if (mode == "crash")
            {
                File.WriteAllText(Path.Combine(root, "crash-id"), id.ToString());
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            git.Cancel(owner, id, static () => true);
            await WaitAsync(() => File.Exists(Path.Combine(root, "cleanup-entered")));
            Require(git.Get(owner, id)?.FinishedAt is null && residency.HasBackgroundWork(RelaxKonOS.Server.Startup.ServerModules.GitId)
                && await residency.TrySleepAsync(RelaxKonOS.Server.Startup.ServerModules.GitId, ct) == "module-active-work", "image cleanup retains the original work");
            Require(LocalEngineWrites.TryChange() == null, "Docker change admitted during image cleanup");
            Console.WriteLine("PASS Git holds Engine during real BuildKit fetch and cancelled image cleanup, active retry unchanged");
            File.WriteAllText(Path.Combine(root, "release-cleanup"), "");
        }

        await WaitAsync(() => !residency.HasBackgroundWork(RelaxKonOS.Server.Startup.ServerModules.GitId));
        var terminal = git.Get(owner, id)!;
        Require(terminal.FinishedAt is not null && (mode == "success"
            ? terminal.State == "succeeded" && terminal.ImageReference == image && terminal.ImageId is not null
            : terminal.State == "cancelled" && terminal.ProblemCode == "git-build.cancelled" && terminal.ImageReference is null),
            $"durable {mode} receipt ({terminal.State}/{terminal.ProblemCode}, {string.Join(" | ", terminal.Logs.TakeLast(6))})");
        var code = factory.LastCodeReference!;
        Require(await residency.TrySleepAsync(RelaxKonOS.Server.Startup.ServerModules.GitId, ct) is null, "completed real build releases its generation");
        return (terminal, code);

        async Task WaitAsync(Func<bool> condition)
        {
            while (!condition()) await Task.Delay(50, ct);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static async Task<bool> CollectAsync(WeakReference code, CancellationToken ct)
    {
        // Leave the completion continuation before observing collection of the released generation.
        for (var attempt = 0; attempt < 80; attempt++)
        {
            await Task.Delay(100, ct);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            if (!code.IsAlive) return true;
        }
        return false;
    }
}

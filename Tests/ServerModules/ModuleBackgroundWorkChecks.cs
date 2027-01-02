using RelaxKonOS.ServerModule.Abstractions;
using RelaxKonOS.ServerModule.Git;
using RelaxKonOS.ServerModule.Git.Contracts;
using System.Diagnostics;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Git;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;

internal static partial class ModuleBackgroundWorkChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        await using (var fixture = new Fixture())
        {
            var request = await fixture.Coordinator.AcquireAsync(RelaxKonOS.Server.Startup.ServerModules.GitId);
            var oldSource = fixture.Factory.Last!.Source;
            var work = oldSource.Acquire(); request.Dispose();
            check(fixture.Leases == 1 && await fixture.Coordinator.TrySleepAsync(RelaxKonOS.Server.Startup.ServerModules.GitId, default) == "module-active-work",
                "accepted background work protects its exact module generation after the request lease ends");
            work.Dispose(); await fixture.Coordinator.TrySleepAsync(RelaxKonOS.Server.Startup.ServerModules.GitId, default);
            using (var next = await fixture.Coordinator.AcquireAsync(RelaxKonOS.Server.Startup.ServerModules.GitId))
            {
                try { using var wrong = oldSource.Acquire(); throw new Exception("Old generation started work"); }
                catch (ModuleUnavailableException error) when (error.Code == "module-runtime-generation-mismatch")
                { check(true, "an old module instance cannot acquire work protection for a replacement generation"); }
                work = fixture.Factory.Last!.Source.Acquire();
            }
            using var host = new CancellationTokenSource(); fixture.Coordinator.Start(host.Token);
            var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishing = Task.Run(async () =>
            {
                try { await Task.Delay(Timeout.Infinite, work.Stopping); } catch (OperationCanceledException) { }
                await cleanup.Task; work.Dispose();
            });
            host.Cancel(); var stopping = fixture.Coordinator.DisposeAsync().AsTask();
            check(work.Stopping.IsCancellationRequested && !stopping.IsCompleted && fixture.Factory.Last!.Disposals == 0,
                "host stop cancels background work and waits for its cleanup without disposing its runtime underneath it");
            cleanup.SetResult(); await finishing; await stopping;
            check(fixture.Factory.Last!.Disposals == 1, "runtime teardown follows completed background cleanup");
        }
        await VerifyProcessCancellationAsync(check);
        await VerifyUnreadableLedgerAsync(check);
        await VerifyDispatchRecoveryAsync(check);
        await VerifyGitBuildAccessAsync(check);
        await VerifyGitCredentialRemovalAsync(check);
        await VerifyGitHistoryRemovalAsync(check);
        if (!OperatingSystem.IsLinux()) return;
        var owner = Guid.NewGuid();
        var requestBody = new GitBuildRequest("https://github.com/example/project.git", "refs/heads/main", new string('a', 40), ".", "Dockerfile");
        await using (var fixture = new Fixture())
        {
            foreach (var invalid in new[] { "tcp://example.test:2375", "ssh://example.test", "unix://other/run/docker.sock",
                "unix:///run/../docker.sock", "unix:///tmp/docker.sock?other", "unix:///tmp/a.sock\n" })
            {
                fixture.Runner.Host = invalid;
                await RefusedAsync("invalid-host");
            }
            fixture.Runner.Host = null;
            fixture.Runner.Context = "other";
            await RefusedAsync("explicit-context");
            fixture.Runner.Context = null;
            fixture.Runner.ContextEndpoints = ["tcp://example.test:2375"];
            await RefusedAsync("remote-context");
            fixture.Runner.ContextEndpoints = [Runner.Default, Runner.Default];
            await RefusedAsync("ambiguous-context");
            check(fixture.Runner.EngineCalls == 0 && fixture.Leases == 0,
                "Git rejects remote, ambiguous and malformed Docker targets before builder inspection or admission");
            fixture.Runner.ContextEndpoints = [Runner.Default];
            fixture.Runner.Host = "unix:///dev/null";
            await RefusedAsync("not-a-socket");
            fixture.Runner.Host = fixture.Runner.ExpectedHost;

            async Task RefusedAsync(string key)
            {
                try
                {
                    await fixture.Proxy.StartAsync(owner, requestBody, key, static () => true, default);
                    throw new InvalidOperationException("Git accepted an invalid Docker endpoint");
                }
                catch (GitBuildProblem error) when (error.Code == "git-build.builder-unavailable") { }
            }

            foreach (var endpoint in new[]
            {
                new[] { "Endpoint: docker-container://test-container-other" },
                new[] { "Endpoint: docker-container://test-container", "Endpoint: tcp://other:1234" }
            })
            {
                fixture.Runner.BuilderDetails = ["Driver: remote", .. endpoint];
                try
                {
                    await fixture.Proxy.StartAsync(owner, requestBody, "wrong-builder", static () => true, default);
                    throw new InvalidOperationException("Unexpected builder accepted.");
                }
                catch (GitBuildProblem error) when (error.Message == "git-build.builder-unavailable")
                {
                    check(fixture.Runner.Builds == 0 && fixture.Leases == 0,
                        "a different or additional builder endpoint is rejected before work admission");
                }
            }
            fixture.Runner.BuilderDetails = ["Driver: remote", "Endpoint: docker-container://test-container"];
            fixture.Runner.HasExplicitMounts = true;
            try
            {
                await fixture.Proxy.StartAsync(owner, requestBody, "mounted-builder", static () => true, default);
                throw new InvalidOperationException("A builder with an explicit mount was accepted.");
            }
            catch (GitBuildProblem error) when (error.Code == "git-build.builder-unrestricted")
            {
                check(fixture.Runner.Builds == 0 && fixture.Leases == 0,
                    "an explicit Docker mount is rejected before work admission");
            }
        }
        await using (var fixture = new Fixture())
        {
            fixture.Runner.HoldBuildPreflight = true;
            var original = await fixture.Proxy.StartAsync(owner, requestBody, "work-preflight-stop", static () => true, default);
            await fixture.Runner.PreflightEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var preflight = GitBuildLedger.ReadLedger(fixture.Ledger).Builds.Single();
            check(preflight.DispatchStarted is null && fixture.Leases == 1 && fixture.Runner.Builds == 0,
                "Git preflight owns a real lease and records uncertainty until its CLI has drained");
            var stopping = fixture.Coordinator.DisposeAsync().AsTask();
            check(!stopping.IsCompleted, "Git host shutdown keeps waiting while preflight cleanup is blocked");
            fixture.Runner.PreflightCleanup.TrySetResult();
            await stopping;
            var drained = GitBuildLedger.ReadLedger(fixture.Ledger).Builds.Single();
            check(drained.Operation.Id == original.Id && drained.Operation.State == "interrupted"
                && drained.DispatchStarted == false && !GitBuildLedger.NeedsRecovery(drained)
                && fixture.Runner.Builds == 0 && fixture.Runner.Cleanups == 0,
                "drained preflight records the original interruption without BuildKit dispatch or cleanup");
        }
        await using (var fixture = new Fixture())
        {
            try
            {
                await fixture.Proxy.StartAsync(owner, requestBody, "preflight-revoked",
                    () => fixture.Runner.EngineCalls == 0, default);
                throw new Exception("Git preflight continued after losing control.");
            }
            catch (GitBuildProblem error) when (error.Status == 403) { }
            check(fixture.Runner.EngineCalls == 1 && fixture.Leases == 0 && fixture.Proxy.Builds(owner).Length == 0,
                "Git stops before the second builder inspection after control loss.");
            var staged = false;
            try
            {
                await fixture.Proxy.StartAsync(owner, requestBody, "withdrawn-key",
                    () => !(staged |= File.Exists(fixture.Ledger + ".tmp")), default);
                throw new Exception("Git build admitted after revocation.");
            }
            catch (GitBuildProblem error) when (error.Status == 403) { }
            check(staged && fixture.Leases == 0 && fixture.Runner.Builds == 0 &&
                !File.Exists(fixture.Ledger + ".tmp") && fixture.Proxy.Builds(owner).Length == 0,
                "Git build lost control after flush, no queued receipt, dispatch or retained work lease.");
        }
        await using (var fixture = new Fixture())
        {
            fixture.Runner.SwitchAfterInspection = true;
            using var http = new CancellationTokenSource();
            var operation = await fixture.Proxy.StartAsync(owner, requestBody, "work-request-one", static () => true, http.Token);
            await fixture.Runner.BuildEntered.Task.WaitAsync(TimeSpan.FromSeconds(5)); http.Cancel();
            check(GitBuildLedger.ReadLedger(fixture.Ledger).Builds.Single().DispatchStarted == true,
                "Git persists possible external dispatch before starting the BuildKit CLI");
            check(fixture.Leases == 1 && !fixture.Runner.BuildToken.IsCancellationRequested,
                "accepted Git build owns a background lease and does not inherit later HTTP cancellation");
            var replay = await fixture.Proxy.StartAsync(owner, requestBody, "work-request-one", static () => true, default);
            check(replay.Id == operation.Id && fixture.Runner.Builds == 1 && fixture.Leases == 1,
                "Git build idempotency returns the original record without creating another worker or work lease");
            try
            {
                fixture.Proxy.Cancel(owner, operation.Id, static () => false);
                throw new Exception("Git build cancelled after revocation.");
            }
            catch (GitBuildProblem error) when (error.Status == 403) { }
            check(!fixture.Runner.BuildToken.IsCancellationRequested && fixture.Leases == 1,
                "Git build survives a former controller's cancellation request.");
            fixture.Runner.Host = "unix:///tmp/other-docker.sock";
            fixture.Proxy.Cancel(owner, operation.Id, static () => true);
            await fixture.Runner.CleanupEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            check(fixture.Runner.EngineCalls == 10 && fixture.Runner.HostChanges == 1,
                "Git admission, second preflight, dispatch and cancellation cleanup share the initial private socket");
            check(fixture.Leases == 1 && await fixture.Coordinator.TrySleepAsync(RelaxKonOS.Server.Startup.ServerModules.GitId, default) == "module-active-work",
                "Git build cancellation retains protection through its operation-owned image cleanup");
            fixture.Runner.Cleanup.TrySetResult(); await fixture.Idle();
            check(fixture.Proxy.Get(owner, operation.Id)?.State == "cancelled" && fixture.Runner.Cleanups == 1,
                "Git build cleanup persists the cancellation result before ending background ownership");
            await fixture.Coordinator.TrySleepAsync(RelaxKonOS.Server.Startup.ServerModules.GitId, default);
            replay = await fixture.Proxy.StartAsync(owner, requestBody, "work-request-one", static () => true, default);
            check(replay.State == "cancelled" && fixture.Runner.Builds == 1 && fixture.Leases == 0,
                "Git build replay after runtime release reads its original ledger instead of rerunning the build");
        }
        await using (var fixture = new Fixture())
        {
            fixture.Runner.HoldBuildPreflight = true;
            var operation = await fixture.Proxy.StartAsync(owner, requestBody, "work-replaced-before-build", static () => true, default);
            await fixture.Runner.PreflightEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            fixture.Runner.ReplaceSocket();
            fixture.Runner.PreflightCleanup.TrySetResult();
            await fixture.Idle();
            check(fixture.Proxy.Get(owner, operation.Id) is { State: "failed", ProblemCode: "git-build.builder-unavailable" }
                && fixture.Runner.Builds == 0 && fixture.Runner.Cleanups == 0,
                "replacing the Docker socket during background inspection prevents build and cleanup");
        }
        await using (var fixture = new Fixture())
        {
            var operation = await fixture.Proxy.StartAsync(owner, requestBody, "work-replaced-after-build", static () => true, default);
            await fixture.Runner.BuildEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            fixture.Runner.ReplaceSocket();
            fixture.Proxy.Cancel(owner, operation.Id, static () => true);
            fixture.Runner.Cleanup.TrySetResult();
            await fixture.Idle();
            var replay = await fixture.Proxy.StartAsync(owner, requestBody, "work-replaced-after-build", static () => true, default);
            check(replay.Id == operation.Id && replay.State == "interrupted"
                && replay.ProblemCode == "git-build.image-cleanup-unverified"
                && fixture.Runner.Cleanups == 0 && fixture.Runner.Builds == 1 && fixture.Runner.EngineCalls == 9
                && await fixture.Coordinator.TrySleepAsync(RelaxKonOS.Server.Startup.ServerModules.GitId, default) == "module-release-blocked",
                "replacing the Docker socket after dispatch blocks cancellation cleanup and replay");
        }
        foreach (bool dispatched in new[] { false, true })
        {
            await using var fixture = new Fixture();
            await fixture.Runner.StartSharedListenerAsync();
            fixture.Runner.HoldBuildPreflight = !dispatched;
            var key = dispatched ? "changed-responder-cleanup" : "changed-responder-dispatch";
            var operation = await fixture.Proxy.StartAsync(owner, requestBody, key, static () => true, default);
            await (dispatched ? fixture.Runner.BuildEntered : fixture.Runner.PreflightEntered).Task.WaitAsync(TimeSpan.FromSeconds(5));
            fixture.Runner.SwitchResponder();
            if (dispatched) fixture.Proxy.Cancel(owner, operation.Id, static () => true);
            fixture.Runner.PreflightCleanup.TrySetResult();
            fixture.Runner.Cleanup.TrySetResult();
            await fixture.Idle();
            var replay = await fixture.Proxy.StartAsync(owner, requestBody, key, static () => true, default);
            check(replay.Id == operation.Id && fixture.Runner.Cleanups == 0 && (dispatched
                ? replay is { State: "interrupted", ProblemCode: "git-build.image-cleanup-unverified" } &&
                  fixture.Runner.Builds == 1 && await fixture.Coordinator.TrySleepAsync(RelaxKonOS.Server.Startup.ServerModules.GitId, default)
                      == "module-release-blocked"
                : replay is { State: "failed", ProblemCode: "git-build.builder-unavailable" } && fixture.Runner.Builds == 0),
                dispatched ? "same Docker listener with a different responder blocks cancellation cleanup and preserves replay"
                    : "same Docker listener with a different responder blocks build dispatch");
        }
        foreach (var mode in new[] { "handshake", "response" })
        {
            await using var fixture = new Fixture();
            await fixture.Runner.StartSharedListenerAsync();
            fixture.Runner.Transient = mode;
            var key = "transient-" + mode;
            var operation = await fixture.Proxy.StartAsync(owner, requestBody, key, static () => true, default);
            if (mode == "handshake")
            {
                await fixture.Runner.BuildEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                fixture.Proxy.Cancel(owner, operation.Id, static () => true);
                fixture.Runner.Cleanup.TrySetResult();
            }
            await fixture.Idle();
            var replay = await fixture.Proxy.StartAsync(owner, requestBody, key, static () => true, default);
            check(fixture.Runner.Completed && fixture.Runner.Blocked && !fixture.Runner.Exposed && replay.Id == operation.Id &&
                (mode == "handshake"
                    ? replay is { State: "interrupted", ProblemCode: "git-build.image-cleanup-unverified" } &&
                      fixture.Runner.Builds == 1 && fixture.Runner.Cleanups == 1 &&
                      await fixture.Coordinator.TrySleepAsync(RelaxKonOS.Server.Startup.ServerModules.GitId, default)
                          == "module-release-blocked"
                    : replay is { State: "failed", ProblemCode: "git-build.builder-unavailable" } && fixture.Runner.Builds == 0),
                mode == "handshake"
                    ? "temporary sender change inside image cleanup receives no CLI payload, drops idle streams and leaves the receipt interrupted"
                    : "sender change mid-response cuts the stream before foreign bytes and prevents dispatch");
        }
        await using (var fixture = new Fixture())
        {
            fixture.Runner.CleanupExitCode = 1;
            var operation = await fixture.Proxy.StartAsync(owner, requestBody, "work-cleanup-unknown", static () => true, default);
            await fixture.Runner.BuildEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            fixture.Proxy.Cancel(owner, operation.Id, static () => true);
            await fixture.Runner.CleanupEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            check(fixture.Proxy.Get(owner, operation.Id)?.State == "running",
                "Git build keeps its nonterminal receipt while cleanup is in progress");
            fixture.Runner.Cleanup.TrySetResult();
            await fixture.Idle();
            var replay = await fixture.Proxy.StartAsync(owner, requestBody, "work-cleanup-unknown", static () => true, default);
            check(replay.Id == operation.Id && replay.State == "interrupted"
                && replay.ProblemCode == "git-build.image-cleanup-unverified" && fixture.Runner.Builds == 1
                && GitBuildLedger.InspectLedger(Path.GetDirectoryName(Path.GetDirectoryName(fixture.Ledger))!,
                    new GitBuildOptions { RootDirectory = "builds" }).Single().RecoveryRequired
                && await fixture.Coordinator.TrySleepAsync(RelaxKonOS.Server.Startup.ServerModules.GitId, default) == "module-release-blocked",
                "unverified image cleanup persists the original receipt and blocks release without replaying the build");
        }
        await using (var fixture = new Fixture())
        {
            fixture.Runner.Cleanup.TrySetResult();
            await fixture.Proxy.StartAsync(owner, requestBody, "work-host-stop", static () => true, default);
            await fixture.Runner.BuildEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await fixture.Coordinator.DisposeAsync();
            var ledger = JsonNode.Parse(File.ReadAllText(fixture.Ledger))!;
            check(ledger["builds"]![0]!["operation"]!["state"]!.GetValue<string>() == "interrupted"
                && fixture.Factory.Last!.Disposals == 1,
                "host shutdown drains an actual Git build worker and records interruption rather than a user cancellation");
        }
        await using (var fixture = new Fixture())
        {
            fixture.Runner.Cleanup.TrySetResult();
            await fixture.Proxy.StartAsync(owner, requestBody, "work-ledger-failure", static () => true, default);
            await fixture.Runner.BuildEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Directory.CreateDirectory(fixture.Ledger + ".tmp");
            fixture.Runner.Build.TrySetResult(); await fixture.Idle();
            check(await fixture.Coordinator.TrySleepAsync(RelaxKonOS.Server.Startup.ServerModules.GitId, default) == "module-recovery-blocked"
                && fixture.Factory.Created == 1 && fixture.Factory.Last!.Service.RequiresRecovery,
                "Git build terminal persistence failure quarantines its original runtime instead of silently dropping recovery responsibility");
        }
    }

    private static readonly GitBuildRequest DispatchRequest =
        new("https://github.com/example/project.git", "refs/heads/main", new string('a', 40), ".", "Dockerfile");
    private const string DispatchKey = "original-dispatch-key";

    private static async Task VerifyDispatchRecoveryAsync(Action<bool, string> check)
    {
        foreach (var (state, dispatch) in new (string, bool?)[]
            { ("queued", false), ("running", false), ("running", true), ("running", null) })
        {
            var root = Path.Combine(AppContext.BaseDirectory, "test-data", "git-dispatch-" + Guid.NewGuid().ToString("N"));
            var file = Path.Combine(root, "builds", "builds.json");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            try
            {
                var owner = Guid.NewGuid();
                var operation = new GitBuildOperationDto(Guid.NewGuid(), DispatchRequest.RepositoryUrl, DispatchRequest.Reference,
                    DispatchRequest.CommitSha, DispatchRequest.ContextDirectory, DispatchRequest.Dockerfile, state,
                    null, null, null, DateTimeOffset.UtcNow, null, []);
                string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
                var entry = new GitBuildLedger.BuildEntry(owner, Digest(owner.ToString("D") + "\n" + DispatchKey),
                    Digest(JsonSerializer.Serialize(DispatchRequest, GitBuildLedger.Json)), operation, dispatch);
                File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(new GitBuildLedger.Ledger([], [entry]), GitBuildLedger.Json));
                await RunWorkerAsync();
                var terminal = GitBuildLedger.ReadLedger(file).Builds.Single();
                var bytes = File.ReadAllBytes(file);
                await RunWorkerAsync();
                check(terminal.Operation.Id == operation.Id && terminal.Operation.State == "interrupted"
                    && terminal.DispatchStarted == dispatch && GitBuildLedger.NeedsRecovery(terminal) == (dispatch != false)
                    && bytes.SequenceEqual(File.ReadAllBytes(file)),
                    $"Git reopens {state}/{dispatch?.ToString() ?? "unknown"} in two new processes without replay or changing its original receipt");

                async Task RunWorkerAsync()
                {
                    var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
                    if (string.Equals(Path.GetFileNameWithoutExtension(start.FileName), "dotnet", StringComparison.OrdinalIgnoreCase))
                        start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
                    foreach (var argument in new[] { "--git-dispatch-recovery-worker", root, operation.Id.ToString(), owner.ToString() })
                        start.ArgumentList.Add(argument);
                    using var worker = Process.Start(start)!;
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    try { await worker.WaitForExitAsync(timeout.Token); }
                    finally
                    {
                        if (!worker.HasExited) { worker.Kill(entireProcessTree: true); await worker.WaitForExitAsync(); }
                    }
                    if (worker.ExitCode != 0) throw new InvalidOperationException($"Git dispatch recovery worker exited with {worker.ExitCode}.");
                }
            }
            finally { Directory.Delete(root, true); }
        }
    }

    internal static async Task RunDispatchRecoveryWorkerAsync(string root, Guid id, Guid owner)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["GitBuilds:RootDirectory"] = "builds" });
        builder.Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        var modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.GitId });
        modules.ConfigureServices(builder, ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory"));
        await using var app = builder.Build();
        var git = app.Services.GetRequiredService<IGitBuildService>();
        var original = await git.StartAsync(owner, DispatchRequest, DispatchKey, static () => true, default);
        if (original.Id != id || original.State != "interrupted" || git.Get(owner, id) != original)
            throw new InvalidOperationException("The original Git receipt was not preserved.");
        var entry = GitBuildLedger.ReadLedger(Path.Combine(root, "builds", "builds.json")).Builds.Single();
        var unknown = entry.DispatchStarted != false;
        var expected = unknown ? "git-build.recovery-required" : "git-build.builder-unconfigured";
        try
        {
            await git.StartAsync(owner, DispatchRequest, "new-dispatch-key", static () => true, default);
            throw new InvalidOperationException("Unexpected build admission.");
        }
        catch (GitBuildProblem error) when (error.Code == expected) { }
        var coordinator = app.Services.GetRequiredService<ModuleResidencyCoordinator>();
        var release = await coordinator.TrySleepAsync(RelaxKonOS.Server.Startup.ServerModules.GitId, default);
        if (unknown ? release != "module-release-blocked" : release is not null)
            throw new InvalidOperationException("The Git runtime release did not agree with the durable dispatch proof.");
    }

    private static async Task VerifyUnreadableLedgerAsync(Action<bool, string> check)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-data", "git-bad-ledger-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "builds")); File.WriteAllText(Path.Combine(root, "builds", "builds.json"), "invalid");
        try
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root }); builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["GitBuilds:RootDirectory"] = "builds" });
            builder.Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
            var modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.GitId });
            modules.ConfigureServices(builder, ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory"));
            await using var app = builder.Build();
            try { app.Services.GetRequiredService<IGitBuildService>().Credentials(Guid.NewGuid()); throw new Exception("Invalid build ledger accepted"); }
            catch (GitBuildProblem error) when (error.Code == "git-build.store-unavailable") { }
            var coordinator = app.Services.GetRequiredService<ModuleResidencyCoordinator>();
            check(await coordinator.TrySleepAsync(RelaxKonOS.Server.Startup.ServerModules.GitId, default) == "module-release-blocked"
                && coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.GitId)!.BlockedBy == "module-recovery-blocked",
                "the actual Git runtime refuses memory release when its build ledger cannot be read");
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task VerifyProcessCancellationAsync(Action<bool, string> check)
    {
        var marker = Path.Combine(AppContext.BaseDirectory, "test-data", "git-child-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        try
        {
            var arguments = new List<string>();
            var executable = Environment.ProcessPath!;
            if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                arguments.Add(Assembly.GetExecutingAssembly().Location);
            arguments.AddRange(["--git-build-command-child", marker]);
            using var cancellation = new CancellationTokenSource();
            var running = new GitBuildCommandRunner(null).RunAsync(executable, arguments, new Dictionary<string, string>(), TimeSpan.FromSeconds(20), cancellation.Token);
            var pid = 0;
            for (var attempt = 0; attempt < 500 && pid == 0; attempt++)
            {
                try { if (File.Exists(marker)) int.TryParse(File.ReadAllText(marker), out pid); } catch (IOException) { }
                if (pid == 0) await Task.Delay(10);
            }
            if (pid == 0) throw new Exception("Git command fixture failed to start");
            cancellation.Cancel();
            try { await running; throw new Exception("Cancelled Git process completed normally"); } catch (OperationCanceledException) { }
            var exited = false;
            try { using var child = Process.GetProcessById(pid); exited = child.HasExited; } catch (ArgumentException) { exited = true; }
            check(exited, "Git command cancellation waits for the real child process to exit before returning");
        }
        finally { File.Delete(marker); }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ServiceProvider _services = new ServiceCollection().AddLogging().BuildServiceProvider();
        private readonly string _root = Path.Combine(AppContext.BaseDirectory, "test-data", "git-work-" + Guid.NewGuid().ToString("N"));
        internal readonly Runner Runner = new(); internal readonly WorkFactory Factory;
        internal ModuleResidencyCoordinator Coordinator { get; }
        internal IGitBuildService Proxy { get; }
        internal int Leases => Coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.GitId)!.ActiveLeases;
        internal string Ledger => Path.Combine(_root, "builds", "builds.json");
        internal Fixture()
        {
            Directory.CreateDirectory(_root);
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = _root });
            Factory = new WorkFactory(builder.Environment, Runner);
            var ids = new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.GitId };
            Coordinator = new([Factory], ModuleResidencyOptions.Parse(builder.Configuration, ids, ids), _services,
                ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory"), _services.GetRequiredService<ILogger<ModuleResidencyCoordinator>>());
            Factory.Coordinator = Coordinator;
            Proxy = ModuleServiceProxy<IGitBuildService>.Create(Coordinator, RelaxKonOS.Server.Startup.ServerModules.GitId);
        }
        internal async Task Idle()
        {
            for (var attempt = 0; attempt < 500; attempt++) { if (Leases == 0) return; await Task.Delay(10); }
            throw new Exception("Git worker did not finish cleanup");
        }
        public async ValueTask DisposeAsync()
        {
            Runner.Build.TrySetResult(); Runner.Cleanup.TrySetResult(); Runner.PreflightCleanup.TrySetResult();
            await Coordinator.DisposeAsync(); await _services.DisposeAsync(); Runner.Dispose(); Directory.Delete(_root, true);
        }
    }
    private sealed class WorkFactory(IHostEnvironment environment, Runner runner) : IServerModuleRuntimeFactory
    {
        internal ModuleResidencyCoordinator Coordinator = null!; internal Runtime? Last; internal int Created;
        private readonly IDataProtectionProvider _protection = new EphemeralDataProtectionProvider();
        public string ModuleId => RelaxKonOS.Server.Startup.ServerModules.GitId;
        public ValueTask<IServerModuleRuntime> CreateAsync(IServiceProvider services, ServerModuleContext context, CancellationToken ct)
        { Created++; return ValueTask.FromResult<IServerModuleRuntime>(Last = new Runtime(Coordinator, environment, runner, _protection, services)); }
    }
    private sealed class Runtime : IServerModuleRuntime
    {
        internal readonly IModuleWorkLeaseSource Source; internal readonly GitBuildService Service; internal int Disposals;
        internal Runtime(ModuleResidencyCoordinator coordinator, IHostEnvironment environment, Runner runner, IDataProtectionProvider protection, IServiceProvider services)
        {
            Source = new ModuleWorkLeaseSource(coordinator, this);
            Service = new(environment.ContentRootPath, protection, new GitBuildOptions { RootDirectory = "builds", BuilderName = "test-builder", BuilderContainer = "test-container", BuilderNetwork = "test-network" },
                Source, runner, services.GetRequiredService<ILogger<GitBuildService>>())
            {
                ReadEnvironment = name => name switch { "DOCKER_CONTEXT" => runner.Context, "DOCKER_HOST" => runner.Host, _ => null }
            };
        }
        public string ModuleId => RelaxKonOS.Server.Startup.ServerModules.GitId;
        public object Resolve(Type type) => Service;
        public ValueTask<ModuleUnloadBlocker?> CanUnloadAsync(CancellationToken ct) =>
            ValueTask.FromResult<ModuleUnloadBlocker?>(Service.RequiresRecovery ? new("module-recovery-blocked") : null);
        public ValueTask DisposeAsync() { Disposals++; Service.Dispose(); return ValueTask.CompletedTask; }
    }
    private sealed class Runner : IGitBuildCommandRunner, IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("rk-git-");
        private Socket? _listener;
        internal Runner()
        {
            if (!OperatingSystem.IsLinux()) return;
            ExpectedHost = Host = "unix://" + Path.Combine(_directory.FullName, "docker.sock");
            ReplaceSocket();
        }
        internal void ReplaceSocket()
        {
            _listener?.Dispose();
            _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _listener.Bind(new UnixDomainSocketEndPoint(ExpectedHost[7..]));
            _listener.Listen(1);
            _ = AnswerAsync(_listener);
        }
        private Process? _peer;
        private static async Task AnswerAsync(Socket listener)
        {
            try
            {
                while (true)
                {
                    using var connection = await listener.AcceptAsync();
                    var bytes = new byte[256];
                    var received = await connection.ReceiveAsync(bytes);
                    if (bytes.AsSpan(0, received).StartsWith("HEAD /_ping "u8))
                        await connection.SendAsync("HTTP/1.1 200 OK\r\n\r\n"u8.ToArray());
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or OperationCanceledException) { }
        }

        internal async Task StartSharedListenerAsync()
        {
            _listener!.Dispose();
            _listener = null;
            var setup = new ProcessStartInfo("/usr/bin/python3") { UseShellExecute = false, RedirectStandardOutput = true };
            setup.ArgumentList.Add("-I");
            setup.ArgumentList.Add("-c");
            setup.ArgumentList.Add("""
                import os, socket, sys, pathlib
                s = socket.socket(socket.AF_UNIX)
                s.bind(sys.argv[1])
                s.listen(1)
                print("ready", flush=True)
                while True:
                    with s.accept()[0] as conn:
                        assert conn.recv(256).startswith(b"HEAD /_ping ")
                        reply = b"HTTP/1.1 200 OK\r\n\r\n"
                        flag = pathlib.Path(sys.argv[2])
                        mode = flag.read_text() if flag.exists() else None
                        if mode is None:
                            conn.sendall(reply)
                            continue
                        if mode == "hold":
                            conn.sendall(reply)
                            assert conn.recv(256) == b"hold"
                            held = conn.dup()
                            conn.sendall(b"ready")
                            continue
                        if mode == "response":
                            conn.sendall(reply)
                            assert conn.recv(256) == b"fixture"
                            conn.sendall(b"trusted")
                            assert conn.recv(256) == b"continue"
                        # The parent stays ready to serve the next probe.
                        child = os.fork()
                        if not child:
                            conn.sendall(b"wrong" if mode == "response" else reply)
                            os._exit(0)
                        os.waitpid(child, 0)
                        if mode == "handshake":
                            try:
                                if conn.recv(256):
                                    flag.with_suffix(".leak").touch()
                            except ConnectionResetError:
                                pass
                        flag.with_suffix(".done").touch()
                """);
            setup.ArgumentList.Add(ExpectedHost[7..]);
            setup.ArgumentList.Add(Path.Combine(_directory.FullName, "handoff"));
            _peer = Process.Start(setup)!;
            if (await _peer.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)) != "ready")
                throw new IOException("Shared listener unavailable.");
        }

        internal string? Transient;
        internal bool Blocked, Completed;
        internal bool Exposed => File.Exists(Path.Combine(_directory.FullName, "handoff.leak"));

        private async Task TransientAsync(string host)
        {
            var flag = Path.Combine(_directory.FullName, "handoff");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var ct = timeout.Token;
            using var idle = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            var endpoint = new UnixDomainSocketEndPoint(host[7..]);
            try
            {
                if (Transient == "handshake")
                {
                    File.WriteAllText(flag, "hold");
                    await idle.ConnectAsync(endpoint, ct);
                    await idle.SendAsync("hold"u8.ToArray(), SocketFlags.None, ct);
                    using var other = new NetworkStream(idle, ownsSocket: false);
                    var ready = new byte[5];
                    await other.ReadExactlyAsync(ready, ct);
                    if (!ready.AsSpan().SequenceEqual("ready"u8)) throw new IOException();
                }
                File.WriteAllText(flag, Transient);
                using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await client.ConnectAsync(endpoint, ct);
                await client.SendAsync("fixture"u8.ToArray(), SocketFlags.None, ct);
                using var stream = new NetworkStream(client);
                var bytes = new byte[7];
                if (Transient == "response")
                {
                    await stream.ReadExactlyAsync(bytes, ct);
                    if (!bytes.AsSpan().SequenceEqual("trusted"u8)) throw new IOException();
                    await stream.WriteAsync("continue"u8.ToArray(), ct);
                }
                try { Blocked = await stream.ReadAsync(bytes, ct) == 0; }
                catch (IOException) { Blocked = true; }
                if (Transient == "handshake" && await idle.ReceiveAsync(bytes, SocketFlags.None, ct) != 0)
                    throw new IOException("Idle connection still active after peer change.");
                while (!File.Exists(flag + ".done")) await Task.Delay(10, ct);
                Completed = true;
            }
            finally { File.Delete(flag); }
        }

        internal void SwitchResponder() => File.WriteAllText(Path.Combine(_directory.FullName, "handoff"), "");

        public void Dispose()
        {
            _listener?.Dispose();
            if (_peer != null)
            {
                if (!_peer.HasExited) _peer.Kill(entireProcessTree: true);
                _peer.WaitForExit();
                _peer.Dispose();
            }
            _directory.Delete(true);
        }
        internal readonly TaskCompletionSource Build = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Cleanup = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource BuildEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource CleanupEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource PreflightEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource PreflightCleanup = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal const string Default = "unix:///var/run/docker.sock";
        internal string? Host, Context;
        internal string[] ContextEndpoints = [Default];
        internal string ExpectedHost = Default;
        internal int EngineCalls, HostChanges;
        internal bool SwitchAfterInspection;
        internal string[] BuilderDetails = ["Driver: remote", "Endpoint: docker-container://test-container"];
        internal bool HoldBuildPreflight; private int builderChecks;
        internal bool HasExplicitMounts, HoldRef;
        internal readonly TaskCompletionSource RefEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource ReleaseRef = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken BuildToken; internal int Builds; internal int Cleanups; internal int CleanupExitCode;
        public async Task<(int ExitCode, List<string> Lines)> RunAsync(string file, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> environment,
            TimeSpan timeout, CancellationToken ct, Action<IReadOnlyList<string>>? onOutput = null)
        {
            if (file == "git" && HoldRef)
            {
                RefEntered.TrySetResult();
                await ReleaseRef.Task.WaitAsync(ct);
            }
            if (file == "git") return (0, [new string('a', 40) + "\trefs/heads/main"]);
            if (args.SequenceEqual(["context", "inspect", "--format", "{{.Endpoints.docker.Host}}"]))
                return (0, [.. ContextEndpoints]);
            EngineCalls++;
            if (args[0] != "--host" || environment["DOCKER_HOST"] != args[1]
                || !args[1].StartsWith($"unix:///proc/{Environment.ProcessId}/fd/", StringComparison.Ordinal)
                || new FileInfo(args[1][7..]).LinkTarget?.EndsWith("/cli.sock (deleted)", StringComparison.Ordinal) != true)
                throw new InvalidOperationException("Docker CLI and Buildx must share a private relay.");
            if (Transient == "handshake" && args[2] == "image" && args[3] == "rm" ||
                Transient == "response" && args[2] == "buildx" && args[3] == "inspect" && builderChecks == 1)
                await TransientAsync(args[1]);
            if (SwitchAfterInspection && EngineCalls == 1)
            {
                Host = "tcp://example.test:2375";
                Context = "changed";
                HostChanges++;
            }
            args = args.Skip(2).ToArray();
            if (args.Take(2).SequenceEqual(["buildx", "build"]))
            { Builds++; BuildToken = ct; BuildEntered.TrySetResult(); await Build.Task.WaitAsync(ct); return (0, []); }
            if (args.Take(2).SequenceEqual(["image", "rm"]))
            { Cleanups++; CleanupEntered.TrySetResult(); await Cleanup.Task; return (CleanupExitCode, []); }
            if (args.Take(2).SequenceEqual(["image", "ls"])) return (CleanupExitCode, []);
            if (args.Take(2).SequenceEqual(["image", "inspect"])) return (0, ["sha256:" + new string('b', 64)]);
            if (args.Take(2).SequenceEqual(["buildx", "inspect"]))
            {
                if (++builderChecks == 2 && HoldBuildPreflight)
                {
                    PreflightEntered.TrySetResult();
                    await PreflightCleanup.Task;
                    ct.ThrowIfCancellationRequested();
                }
                return (0, [.. BuilderDetails]);
            }
            if (args.Contains("{{.Config.User}}")) return (0, ["1000"]);
            if (args.Contains("{{.State.Running}}")) return (0, ["true"]);
            return (0, [$$"""{"Privileged":false,"Memory":1048576,"PidsLimit":64,"NanoCpus":1000000000,"NetworkMode":"test-network","Binds":false,"Mounts":{{(HasExplicitMounts ? "true" : "false")}},"VolumesFrom":false,"CapAdd":false}"""]);
        }
    }
}

using RelaxKonOS.ServerModule.Tailscale;
using RelaxKonOS.ServerModule.Tailscale.Contracts;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RelaxKonOS.ServerModules.Packaging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Settings;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Tailscale;

/// <summary>Real module graph and coordinator; only the external authenticated Helper port is controlled.</summary>
internal static class TailscaleBoundaryChecks
{
    private const string ModuleId = "relaxkonos.tailscale";
    internal static async Task RunAsync()
    {
        var count = 0;
        void Check(bool value, string text)
        { if (!value) throw new Exception(text); Console.WriteLine($"PASS TAILSCALE BOUNDARY {++count}: {text}"); }
        var implementation = typeof(TailscaleOperationCoordinator).Assembly;
        Check(implementation == typeof(TailscaleLoginCoordinator).Assembly
            && implementation == typeof(TailscaleOperationJournal).Assembly && implementation == typeof(TailscaleLoginJournal).Assembly
            && !implementation.GetReferencedAssemblies().Any(reference => reference.Name == "RelaxKonOS.Server"),
            "Tailscale coordinators and journals share an independent execution assembly");
        var root = Directory.CreateTempSubdirectory("tailscale-boundary-").FullName;
        try
        {
            Check(await VerifySignedExecutionPackageAsync(root),
                "The signed Tailscale execution package verifies, installs and replaces the bundled catalog entry");
            await using var f = new Fixture(root);
            var co = f.Coordinator;
            var kept = new List<Task>();
            Check(co.Describe(ModuleId) is { State: ModuleResidencyState.Dormant, ActiveLeases: 0 }
                && f.Transport.Calls == 0, "Resolving the three Host proxies does not construct or wake the Tailscale graph");
            Check(await f.MatchesDeactivationAsync(true) && co.Describe(ModuleId) is { State: ModuleResidencyState.Dormant, ActiveLeases: 0 },
                "A dormant module with no journals permits disable without activation");
            var graph = await CaptureGraphAsync(co);
            using (var cancellation = new CancellationTokenSource())
            {
                var gate = f.Transport.Block(PrivilegedOperationKind.TailscaleObserveNode);
                var pending = f.Reader.ReadAsync(cancellation.Token); kept.Add(pending);
                await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); cancellation.Cancel();
                Check(!pending.IsCompleted && co.Describe(ModuleId)!.ActiveLeases == 1
                    && await co.TrySleepAsync(ModuleId, default) == "module-active-work",
                    "Caller cancellation cannot detach a noncooperative actual status IPC Task or release its runtime");
                gate.Release.TrySetResult();
                try { await pending; throw new Exception("Canceled status was returned"); }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                Check(co.Describe(ModuleId)!.ActiveLeases == 0, "Status cancellation returns its real lease only after IPC completes");
            }
            await SleepAndCollectAsync(co, graph);
            Check(graph.All(reference => !reference.IsAlive), "Runtime, coordinators, Helper bridges and execution load context are collectable after release despite retained caller Tasks");

            for (var cycle = 0; cycle < 16; cycle++)
            {
                var status = f.Reader.ReadAsync(default); kept.Add(status); await status;
                graph = await CaptureGraphAsync(co);
                await SleepAndCollectAsync(co, graph);
            }
            Check(co.Describe(ModuleId) is { State: ModuleResidencyState.Dormant, ActiveLeases: 0 }
                && graph.All(reference => !reference.IsAlive), "Sixteen real graph wake/release cycles leave no graph or active lease behind; no ALC/code-unload claim");

            var controlRequest = Reviewed("connect", TailscaleNodeState.Offline);
            Task<TailscaleControlApproval> ControlBaseline(CancellationToken _) => Task.FromResult(new TailscaleControlApproval(f.Transport.Control.Revision));
            Task<string> LoginBaseline(CancellationToken _) => Task.FromResult(f.Transport.LoginObservation.Revision);
            using (var cancellation = new CancellationTokenSource())
            {
                var gate = f.Transport.Block(PrivilegedOperationKind.TailscaleControlExecute);
                var execution = f.Control.ExecuteReviewedAsync(f.Principal, controlRequest, ControlBaseline, cancellation.Token); kept.Add(execution);
                await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); cancellation.Cancel();
                Check(!execution.IsCompleted && !gate.Token.CanBeCanceled && co.Describe(ModuleId)!.ActiveLeases == 1
                    && await co.TrySleepAsync(ModuleId, default) == "module-active-work",
                    "Durable Applying transfers cancellation to the original Helper authority while the real method lease covers execution");
                gate.Release.TrySetResult();
                Check((await execution).State == TailscaleOperationState.Applied && f.Transport.Executions == 1,
                    "An accepted control mutation completes once after HTTP cancellation");
            }
            graph = await CaptureGraphAsync(co); await SleepAndCollectAsync(co, graph);
            Check((await f.Control.ExecuteReviewedAsync(f.Principal, controlRequest, ControlBaseline, default)).State == TailscaleOperationState.Applied
                && f.Transport.Executions == 1, "A reviewed plan and its own completed result survive object eviction without replay");

            var unknown = Reviewed("disconnect", TailscaleNodeState.Connected);
            f.Transport.DropControlReply = true; f.Transport.ExposeControlReceipt = false;
            Check((await f.Control.ExecuteReviewedAsync(f.Principal, unknown, ControlBaseline, default)).State == TailscaleOperationState.Unknown,
                "A lost original response remains Unknown in the encrypted journal");
            graph = await CaptureGraphAsync(co); await SleepAndCollectAsync(co, graph);
            Check((await f.Control.GetAsync(f.Principal, unknown.Plan.Request.OperationId, default)).State == TailscaleOperationState.Unknown
                && f.Transport.Executions == 2, "A later matching live host state cannot manufacture original success across generations");
            Check(await f.MatchesDeactivationAsync(false), "Unresolved control blocks inventory admission and disabled startup");
            f.Transport.ExposeControlReceipt = true;
            Check((await f.Control.GetAsync(f.Principal, unknown.Plan.Request.OperationId, default)).State == TailscaleOperationState.Applied
                && f.Transport.Executions == 2, "Only the external owner's original matching receipt resolves control Unknown, without a new execution");

            Check(await f.MatchesDeactivationAsync(true), "Observed original receipt clears the deactivation blocker");
            var loginRequest = Reviewed("login", TailscaleNodeState.NeedsLogin);
            using (var cancellation = new CancellationTokenSource())
            {
                var gate = f.Transport.Block(PrivilegedOperationKind.TailscaleLoginBegin);
                var begin = f.Login.ExecuteReviewedAsync(f.Principal, loginRequest, LoginBaseline, cancellation.Token); kept.Add(begin);
                await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); cancellation.Cancel();
                Check(!begin.IsCompleted && !gate.Token.CanBeCanceled && co.Describe(ModuleId)!.ActiveLeases == 1,
                    "A first-login Begin holds its actual runtime through the original noncancelable accepted IPC");
                gate.Release.TrySetResult();
                Check((await begin).State == TailscaleLoginState.Issued && f.Transport.Begins == 1
                    && f.Transport.LastIntent is { } intent && intent.HostId == f.HostId && intent.SessionId == f.Session,
                    "The issued first-login operation preserves host and original session identity across graph generations");
            }
            graph = await CaptureGraphAsync(co); await SleepAndCollectAsync(co, graph);
            var reconnected = Principal(f.Actor, Guid.NewGuid());
            Check((await f.Login.GetAsync(reconnected, loginRequest.Plan.Request.OperationId, default)).State == TailscaleLoginState.Issued
                && f.Transport.Begins == 1, "The same owner can observe an issued login after reconnect and eviction without rerunning login");
            Check(await f.MatchesDeactivationAsync(false), "An issued login challenge still requires recovery before disable");
            var deniedChallenge = f.Login.ReadReviewedChallengeAsync(reconnected, loginRequest.Plan.Request.OperationId, loginRequest.Plan.Request.ScopeRef, default);
            kept.Add(deniedChallenge);
            try { await deniedChallenge; throw new Exception("New session received old challenge"); }
            catch (TailscaleControlException failure) when (failure.StatusCode == 404) { }
            Check(f.Transport.Challenges == 0, "A new session cannot consume the old session's one-time browser challenge");
            var challengeTask = f.Login.ReadReviewedChallengeAsync(f.Principal, loginRequest.Plan.Request.OperationId, loginRequest.Plan.Request.ScopeRef, default); kept.Add(challengeTask);
            var challenge = await challengeTask;
            Check(TailscaleLoginUrl.IsOfficial(challenge.AuthenticationUrl) && f.Transport.Challenges == 1
                && !challenge.ToString().Contains(challenge.AuthenticationUrl, StringComparison.Ordinal),
                "The original session alone receives a redacted, one-time dedicated challenge response");
            graph = await CaptureGraphAsync(co); await SleepAndCollectAsync(co, graph);
            Check((await f.Login.ExecuteReviewedAsync(f.Principal, loginRequest, LoginBaseline, default)).State == TailscaleLoginState.Issued
                && f.Transport.Begins == 1 && f.Transport.Challenges == 1,
                "A retained challenge Task and issued durable login do not root the released graph or replay challenge/native Begin");
            var recovery = await f.Login.ReadRecoveryAsync(reconnected, loginRequest.Plan.Request.OperationId, default);
            graph = await CaptureGraphAsync(co); await SleepAndCollectAsync(co, graph);
            using (var cancellation = new CancellationTokenSource())
            {
                var gate = f.Transport.Block(PrivilegedOperationKind.TailscaleLoginClose);
                var closing = f.Login.CloseReviewedAsync(reconnected, loginRequest.Plan.Request.OperationId,
                    (revision,expires,_) => Task.FromResult(revision == recovery.Observation!.Revision && expires == recovery.ExpiresAt),
                    cancellation.Token);
                kept.Add(closing); await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); cancellation.Cancel();
                Check(!closing.IsCompleted && !gate.Token.CanBeCanceled && co.Describe(ModuleId)!.ActiveLeases == 1,
                    "A durable login ClosingRequest retains real execution protection and its original intent after reconnect");
                gate.Release.TrySetResult();
                Check((await closing).Closure is not null && f.Transport.Closes == 1, "Manual close records observation without inventing native login success");
            }
            graph = await CaptureGraphAsync(co); await SleepAndCollectAsync(co, graph);
            Check((await f.Login.GetAsync(reconnected, loginRequest.Plan.Request.OperationId, default)).Closure is not null
                && f.Transport.Closes == 1 && f.Transport.Begins == 1, "The original manual closure survives eviction without resubmitting Close or Begin");
            Check(await f.MatchesDeactivationAsync(true), "Verified manual closure releases the login deactivation blocker");
            var uncertainLogin = Reviewed("login", TailscaleNodeState.NeedsLogin);
            f.Transport.DropLoginReply = true; f.Transport.ExposeLoginReceipt = false;
            Check((await f.Login.ExecuteReviewedAsync(f.Principal, uncertainLogin, LoginBaseline, default)).State == TailscaleLoginState.Unknown
                && f.Transport.Begins == 2, "A dropped first-login response records Unknown while preserving the original external intent and receipt");
            graph = await CaptureGraphAsync(co); await SleepAndCollectAsync(co, graph);
            f.Transport.LoginObservation = f.Transport.LoginObservation with { BackendState = "Running", CanStart = false };
            Check((await f.Login.GetAsync(reconnected, uncertainLogin.Plan.Request.OperationId, default)).State == TailscaleLoginState.Unknown
                && f.Transport.Begins == 2, "A later Running daemon state does not replace a missing original login receipt after eviction");
            f.Transport.ExposeLoginReceipt = true;
            Check((await f.Login.GetAsync(reconnected, uncertainLogin.Plan.Request.OperationId, default)).State == TailscaleLoginState.Issued
                && f.Transport.Begins == 2, "Only the original login receipt resolves Unknown; later daemon state never upgrades Issued to Completed or replays Begin");
            f.Grants.Allowed = false;
            var calls = f.Transport.Calls;
            var deniedControl = f.Control.ExecuteReviewedAsync(f.Principal, Reviewed("connect", TailscaleNodeState.Offline), NoControlRetry, default);
            kept.Add(deniedControl);
            try { await deniedControl; throw new Exception("Grant bypass"); }
            catch (TailscaleControlException failure) when (failure.StatusCode == 403) { }
            Check(f.Transport.Calls == calls && f.Grants.Created == f.Grants.Disposed,
                "Fresh scoped grant checks are disposed and denied work reaches no external Helper action");

            graph = await CaptureGraphAsync(co); await SleepAndCollectAsync(co, graph);
            Check(deniedControl.IsFaulted && deniedChallenge.IsFaulted,
                "Retained denied control and challenge tasks release their execution contexts");
            static TailscaleScopedExecution Reviewed(string action, TailscaleNodeState before) =>
                new(new(new(Guid.NewGuid(), new('A', 64), new('B', 64), action), before, null,
                    DateTimeOffset.UtcNow.AddMinutes(1), new('C', 64)), true);
            static Task<TailscaleControlApproval> NoControlRetry(CancellationToken _) => throw new Exception("Reviewed control was repeated");
            static Task<string> NoRetry(CancellationToken _) => throw new Exception("Reviewed operation was repeated");
            static async Task Reject(Task task, int status)
            {
                try { await task; throw new Exception("Unexpected reviewed dispatch"); }
                catch (TailscaleControlException e) when (e.StatusCode == status) { }
            }

            f.Grants.Allowed = true;
            f.Transport.Control = f.Transport.Control with { Connected = false };
            f.Transport.LoginObservation = f.Transport.LoginObservation with { BackendState = "NeedsLogin", CanStart = true };
            var connect = Reviewed("connect", TailscaleNodeState.Offline);
            var login = Reviewed("login", TailscaleNodeState.NeedsLogin);
            var executions = f.Transport.Executions;
            var begins = f.Transport.Begins;
            await Reject(f.Control.ExecuteReviewedAsync(f.Principal, connect with { Confirmed = false }, NoControlRetry, default), 400);
            await Reject(f.Control.ExecuteReviewedAsync(f.Principal, connect, _ => Task.FromResult(new TailscaleControlApproval(new string('0', 64))), default), 409);
            await Reject(f.Login.ExecuteReviewedAsync(f.Principal, login, _ =>
            {
                f.Grants.Allowed = false;
                return Task.FromResult(f.Transport.LoginObservation.Revision);
            }, default), 403);
            f.Grants.Allowed = true;
            Check(f.Transport.Executions == executions && f.Transport.Begins == begins,
                "Missing confirmation, stale baseline and revoked grant never dispatch reviewed requests");

            f.Transport.DropControlReply = f.Transport.DropLoginReply = true;
            f.Transport.ExposeControlReceipt = f.Transport.ExposeLoginReceipt = false;
            Check((await f.Control.ExecuteReviewedAsync(f.Principal, connect, ControlBaseline, default)).State == TailscaleOperationState.Unknown
                && (await f.Login.ExecuteReviewedAsync(f.Principal, login, _ => Task.FromResult(f.Transport.LoginObservation.Revision), default)).State == TailscaleLoginState.Unknown,
                "Lost reviewed control and login replies remain unknown");
            await Reject(f.Control.ExecuteReviewedAsync(f.Principal, connect with { Plan = connect.Plan with { ReviewId = new('D', 64) } }, NoControlRetry, default), 409);
            await Reject(f.Login.ExecuteReviewedAsync(reconnected, login, NoRetry, default), 404);
            graph = await CaptureGraphAsync(co); await SleepAndCollectAsync(co, graph);
            var priorCloses = f.Transport.Closes;
            var controlPreview = await f.Control.ReadRecoveryAsync(reconnected, connect.Plan.Request.OperationId, default);
            var loginPreview = await f.Login.ReadRecoveryAsync(reconnected, login.Plan.Request.OperationId, default);
            Check(controlPreview.CanClose && loginPreview.CanClose, "Unresolved actions have independently scoped recovery previews");
            f.Transport.ExposeControlReceipt = f.Transport.ExposeLoginReceipt = true;
            await Reject(f.Control.CloseReviewedAsync(reconnected, connect.Plan.Request.OperationId, (_, _, _) => Task.FromResult(true), default), 409);
            await Reject(f.Login.CloseReviewedAsync(reconnected, login.Plan.Request.OperationId, (_, _, _) => Task.FromResult(true), default), 409);
            Check(f.Transport.Closes == priorCloses, "Late receipts invalidate both previews before any manual closure");
            Check((await f.Control.GetAsync(f.Principal, connect.Plan.Request.OperationId, default)).State == TailscaleOperationState.Applied
                && (await f.Login.GetAsync(f.Principal, login.Plan.Request.OperationId, default)).State == TailscaleLoginState.Issued
                && f.Transport.Executions == executions + 1 && f.Transport.Begins == begins + 1,
                "Reviewed requests recover original receipts after eviction without redispatch");
            await Reject(f.Login.ReadReviewedChallengeAsync(f.Principal, login.Plan.Request.OperationId, new('0', 64), default), 404);
            f.Transport.Challenges = 0;
            await f.Login.ReadReviewedChallengeAsync(f.Principal, login.Plan.Request.OperationId, login.Plan.Request.ScopeRef, default);
            Check(f.Transport.Challenges == 1, "Reviewed challenge requires the original scope and dedicated path");
            await VerifyFailedJournalOpenAsync(root, f.App.Services.GetRequiredService<IDataProtectionProvider>(), Check);
            Check(await VerifySignedExecutionPackageAsync(root, "2.0.0"), "The second signed package version installs alongside version one");
            var pendingUpdate = await f.DescribeAsync();
            Check(pendingUpdate is { EffectiveVersion: "1.0.0", InstalledVersion: "2.0.0", DesiredVersion: "2.0.0", RestartRequired: true },
                "Before restart inventory distinguishes the live Tailscale version from the installed update");
            await using var updated = new Fixture(root);
            Check(await updated.DescribeAsync() is { EffectiveVersion: "2.0.0", RestartRequired: false }
                && (await updated.Control.GetAsync(f.Principal, controlRequest.Plan.Request.OperationId, default)).State == TailscaleOperationState.Applied,
                "The next Core generation runs version two and reads the original control receipt");
            Check((await updated.Control.ExecuteReviewedAsync(f.Principal, connect, NoControlRetry, default)).State == TailscaleOperationState.Applied
                && (await updated.Login.ExecuteReviewedAsync(f.Principal, login, NoRetry, default)).State == TailscaleLoginState.Issued
                && updated.Transport.Executions == 0 && updated.Transport.Begins == 0,
                "A new Core generation returns both reviewed receipts without repeating the actions");
            await Reject(updated.Login.ReadReviewedChallengeAsync(f.Principal, login.Plan.Request.OperationId, login.Plan.Request.ScopeRef, default), 409);
            Check(updated.Transport.Challenges == 0, "A new Core generation cannot reclaim an already released challenge");
            await InstalledModuleInstaller.RollbackAsync(root, updated.App.Configuration, ModuleId, "1.0.0");
            Check(await updated.DescribeAsync() is { EffectiveVersion: "2.0.0", DesiredVersion: "1.0.0", RestartRequired: true },
                "A rollback preserves the effective version until Core restarts");
            await using var restored = new Fixture(root);
            Check(await restored.DescribeAsync() is { EffectiveVersion: "1.0.0", RestartRequired: false }
                && (await restored.Control.GetAsync(f.Principal, controlRequest.Plan.Request.OperationId, default)).State == TailscaleOperationState.Applied,
                "The restored version serves the same durable receipt");
            GC.KeepAlive(kept); GC.KeepAlive(challenge);
            Console.WriteLine($"Tailscale boundary checks passed: {count}");
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task<bool> VerifySignedExecutionPackageAsync(string root, string version = "1.0.0")
    {
        const string assemblyName = "RelaxKonOS.ServerModule.Tailscale.dll";
        const string entryType = "RelaxKonOS.ServerModule.Tailscale.TailscaleExecution";
        var publish = Path.Combine(root, "package-publish");
        Directory.CreateDirectory(publish);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Modules", "Tailscale", assemblyName),
            Path.Combine(publish, assemblyName), overwrite: true);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keyPath = Path.Combine(root, "package-key.pem");
        await File.WriteAllTextAsync(keyPath, key.ExportPkcs8PrivateKeyPem());
        var rid = ModulePackagePlatform.CurrentRid;
        var now = DateTimeOffset.UtcNow;
        var options = new ModulePackageBuildOptions(publish, Path.Combine(root, "package-output"), ModuleId,
            version, $"tailscale-boundary-{version}-{rid}", "boundary-fixture", "official", rid, assemblyName, entryType,
            "tailscale-boundary", new string('a', 40), "boundary-source", 1,
            "https://modules.example/", keyPath, "boundary-key", 3600, Capabilities: [ServerCapabilities.Tailscale]);
        var result = await ModulePackageBuilder.BuildAsync(options, now);
        var policy = new ModulePackageTrustPolicy(1, options.SourceId, 1, true, options.PublisherId, options.Purpose,
            options.ArtifactOrigin, [ModuleId], new Dictionary<string, string>
            {
                [options.KeyId] = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
            }, 3600);
        var context = new ModulePackageContext("tailscale-boundary", rid, "1.0.0", false);
        await using var archive = File.OpenRead(result.ArchivePath);
        var candidate = await ModulePackageVerifier.VerifyCandidateAsync(archive, await File.ReadAllBytesAsync(result.CatalogPath),
            policy, context, ModulePackageTrustHistory.Empty(policy, context), options.ReleaseId, now);
        if (!InstalledTailscaleModule.MatchesManifest(candidate.Manifest)
            || InstalledTailscaleModule.MatchesManifest(candidate.Manifest with { EntryType = "Unrelated.Entry" })
            || candidate.ArchiveSha256 != result.ArchiveSha256
            || candidate.Manifest.Files.Single().Path != $"server/{rid}/{assemblyName}") return false;
        archive.Position = 0;
        var record = await InstalledModuleInstaller.InstallVerifiedAsync(root, options.SourceId, candidate.Manifest,
            result.ManifestSha256, candidate.ArchiveSha256, archive, now);
        return InstalledModuleCatalog.Load(root).Single() is InstalledTailscaleModule installed
            && installed.InstalledVersion == record.Version && installed.ArtifactDigest == record.ArtifactSha256;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference[]> CaptureGraphAsync(ModuleResidencyCoordinator coordinator)
    {
        using var lease = await coordinator.AcquireAsync(ModuleId);
        var runtime = lease.Runtime;
        var control = runtime.Resolve(typeof(ITailscaleControl));
        var login = runtime.Resolve(typeof(ITailscaleLogin));
        var context = AssemblyLoadContext.GetLoadContext(control.GetType().Assembly);
        if (context?.IsCollectible != true || context != AssemblyLoadContext.GetLoadContext(login.GetType().Assembly))
            throw new Exception("Tailscale coordinators did not load in the same collectible generation.");
        return new[] { runtime, runtime.Resolve(typeof(ITailscaleNodeReader)), control, login, context,
            runtime.Resolve(typeof(ITailscaleControlHost)), runtime.Resolve(typeof(ITailscaleLoginHost)), runtime.Resolve(typeof(ITailscaleControlAuthorization)) }
            .Select(instance => new WeakReference(instance)).ToArray();
    }
    private static async Task SleepAndCollectAsync(ModuleResidencyCoordinator coordinator, WeakReference[] graph)
    {
        if (await coordinator.TrySleepAsync(ModuleId, default) is not null
            || coordinator.Describe(ModuleId) is not { State: ModuleResidencyState.Dormant, ActiveLeases: 0 })
            throw new Exception("The fully finished Tailscale object graph did not release.");
        // Collection is a test oracle for object roots, never a production memory-control action.
        for (var i = 0; i < 8 && graph.Any(reference => reference.IsAlive); i++)
        { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); await Task.Delay(20); }
        string[] names = ["runtime", "manager", "control", "login", "load context", "control host", "login host", "authorization"];
        if (graph.Any(reference => reference.IsAlive)) throw new Exception("A released Tailscale business graph remains rooted: " +
            string.Join(", ", names.Where((_, i) => graph[i].IsAlive)));
    }
    private static void AssertNoDatabaseHandle(string database)
    {
        if (OperatingSystem.IsLinux())
            foreach (var descriptor in Directory.EnumerateFiles("/proc/self/fd"))
            {
                string? target;
                try { target = new FileInfo(descriptor).LinkTarget; }
                catch (IOException) when (!File.Exists(descriptor)) { continue; }
                if (target == database) throw new Exception("A failed journal Open retained a native database descriptor.");
            }
        // On Windows this is an OS share-mode proof; on Linux only the /proc check above
        // observes SQLite's native POSIX open, which is independent of .NET FileShare locks.
        using var exclusive = new FileStream(database, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }
    private static Task VerifyFailedJournalOpenAsync(string root, IDataProtectionProvider protection, Action<bool, string> check)
    {
        foreach (var login in new[] { false, true })
        {
            var directory = Path.Combine(root, "corrupt-" + login); Directory.CreateDirectory(directory);
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = directory }); builder.Logging.ClearProviders();
            var data = Path.Combine(directory, "data", login ? "tailscale-login" : "tailscale-operations"); Directory.CreateDirectory(data);
            var database = Path.Combine(data, "operations.db"); var bytes = Enumerable.Repeat((byte)0xff, 4096).ToArray(); File.WriteAllBytes(database, bytes);
            for (var attempt = 0; attempt < 16; attempt++)
            {
                try
                {
                    if (login) _ = new TailscaleLoginJournal(builder.Environment, protection);
                    else _ = new TailscaleOperationJournal(builder.Environment, protection);
                    throw new Exception("Corrupt journal was silently reset.");
                }
                catch (SqliteException) { }
                // Deliberately no GC between failure and native-handle check.
                AssertNoDatabaseHandle(database);
            }
            check(File.ReadAllBytes(database).SequenceEqual(bytes), $"{(login ? "Login" : "Control")} journal repeated corrupt Open failures dispose unpublished native connections immediately and preserve the original corrupt file");
        }
        return Task.CompletedTask;
    }
    private static readonly Guid Workspace = Guid.NewGuid(), Device = Guid.NewGuid();
    private static ClaimsPrincipal Principal(Guid actor, Guid session) => new(new ClaimsIdentity([new("sub", actor.ToString()), new("sid", session.ToString()),
        new("workspace_id", Workspace.ToString()), new("device_id", Device.ToString())], "test"));
    private sealed class Fixture : IAsyncDisposable
    {
        internal readonly WebApplication App;
        internal readonly Transport Transport = new();
        internal readonly GrantState Grants = new();
        internal readonly Guid Actor = Guid.NewGuid(), Session = Guid.NewGuid();
        internal ClaimsPrincipal Principal => TailscaleBoundaryChecks.Principal(Actor, Session);
        internal ModuleResidencyCoordinator Coordinator => App.Services.GetRequiredService<ModuleResidencyCoordinator>();
        internal ITailscaleNodeReader Reader { get; }
        internal ITailscaleControl Control { get; }
        internal ITailscaleLogin Login { get; }
        internal Guid HostId => App.Services.GetRequiredService<ServerRuntimeSettingsStore>().Current.InstanceId;
        private readonly RelaxKonOS.Server.Startup.ServerModules _modules;
        private readonly ServerModuleContext _context;
        internal async Task<ServerModuleDto> DescribeAsync() =>
            (await _modules.DescribeAsync(App.Services, _context, default)).Single(module => module.Id == ModuleId);
        internal async Task<bool> MatchesDeactivationAsync(bool expected)
        {
            var calls = Transport.Calls;
            var description = await DescribeAsync();
            if (description.RecoveryState != (expected ? "none" : "required") ||
                description.OrphanedWork.Count != (expected ? 0 : 1)) return false;
            var disabled = RelaxKonOS.Server.Startup.ServerModules.Resolve(
                [new RelaxKonOS.Server.Startup.Modules.TailscaleModule()], new HashSet<string>());
            try { await disabled.ValidateDeactivationAsync(App.Services, _context, default); }
            catch (InvalidOperationException e) when (e.Message.Contains(ModuleId, StringComparison.Ordinal))
            {
                return !expected && Transport.Calls == calls;
            }
            return expected && Transport.Calls == calls;
        }
        internal Fixture(string root)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root }); builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["ModuleResidency:IdleGraceSeconds"] = "0" });
            var keys = Directory.CreateDirectory(Path.Combine(root, "keys"));
            builder.Services.AddSingleton<IDataProtectionProvider>(DataProtectionProvider.Create(keys));
            builder.Services.AddSingleton(new ServerRuntimeSettingsStore(Path.Combine(root, "settings.json")));
            builder.Services.AddSingleton<IPrivilegedOperationTransport>(Transport);
            builder.Services.AddScoped<IHostElevationSessionStore>(_ => new ScopedGrants(Grants));
            _modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { ModuleId }, InstalledModuleCatalog.Load(root));
            _context = ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory");
            _modules.ConfigureServices(builder, _context);
            App = builder.Build(); Reader = App.Services.GetRequiredService<ITailscaleNodeReader>(); Control = App.Services.GetRequiredService<ITailscaleControl>(); Login = App.Services.GetRequiredService<ITailscaleLogin>();
        }
        public ValueTask DisposeAsync() => App.DisposeAsync();
    }
    private sealed class GrantState { internal bool Allowed = true; internal int Created, Disposed; }
    private sealed class ScopedGrants : IHostElevationSessionStore, IDisposable
    {
        private readonly GrantState _state;
        internal ScopedGrants(GrantState state) { _state = state; _state.Created++; }
        public bool IsGranted(ClaimsPrincipal principal, HostElevationCapability capability, string target) =>
            _state.Allowed && principal.Identity?.IsAuthenticated == true && capability == HostElevationCapability.HostNetworkChange && target == TailscaleAccess.Resource;
        public DateTimeOffset Grant(ClaimsPrincipal principal, HostElevationCapability capability, string target, bool descendants, string method, string? correlation = null) => throw new NotSupportedException();
        public void Revoke(ClaimsPrincipal principal) => _state.Allowed = false;
        public void Dispose() => _state.Disposed++;
    }
    private sealed class Gate(PrivilegedOperationKind operation)
    {
        internal readonly PrivilegedOperationKind Operation = operation;
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken Token;
    }
    private sealed class Transport : IPrivilegedOperationTransport
    {
        internal TailscaleControlSnapshot Control = new(new('A', 64), false, true, true, Preferences: new(true,false,false,null,false,false,false,false));
        internal TailscaleLoginObservation LoginObservation = new(new('C', 64), new('D', 64), "NeedsLogin", true);
        private readonly Dictionary<Guid, TailscaleControlResult> _controlReceipts = [];
        private readonly Dictionary<Guid, TailscaleLoginReceipt> _loginReceipts = [];
        private readonly Dictionary<Guid, TailscaleLoginClosure> _closures = [];
        private Gate? _gate;
        internal int Calls, Executions, Begins, Challenges, Closes;
        internal bool DropControlReply, ExposeControlReceipt = true, DropLoginReply, ExposeLoginReceipt = true;
        internal TailscaleLoginIntent? LastIntent;
        internal Gate Block(PrivilegedOperationKind operation) => _gate = new(operation);
        public async Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken = default)
        {
            if (request.OperationId is not { } operationId || operationId == Guid.Empty)
                throw new InvalidDataException("Every controlled Helper call requires a nonempty original operation identity.");
            Calls++;
            if (_gate is { } gate && gate.Operation == request.Operation)
            { _gate = null; gate.Token = cancellationToken; gate.Entered.TrySetResult(); await gate.Release.Task; }
            switch (request.Operation)
            {
                case PrivilegedOperationKind.TailscaleObserveNode: return new(true, TailscaleNode: new(TailscaleNodeState.Unreachable, TailscaleServiceState.Unknown, null, null, false, false));
                case PrivilegedOperationKind.TailscaleControlRead: return new(true, TailscaleControl: Control);
                case PrivilegedOperationKind.TailscaleControlExecute:
                    Executions++; Control = Control with { Connected = request.TailscaleChange!.Action == TailscaleAction.Connect, Revision = new(Executions == 1 ? 'B' : 'E', 64) };
                    var receipt = new TailscaleControlResult(operationId, true, Control); _controlReceipts[operationId] = receipt;
                    if (DropControlReply) { DropControlReply = false; return new(false, ProblemCode: PrivilegedProblemCode.HelperUnavailable); }
                    return new(true, TailscaleResult: receipt);
                case PrivilegedOperationKind.TailscaleControlReceipt: return new(true, TailscaleResult: ExposeControlReceipt ? _controlReceipts.GetValueOrDefault(operationId) : null);
                case PrivilegedOperationKind.TailscaleRecoveryRead: return new(true, TailscaleRecovery: new(operationId, Control, true));
                case PrivilegedOperationKind.TailscaleRecoveryReceipt: return new(true);
                case PrivilegedOperationKind.TailscaleLoginObserve: return new(true, TailscaleLoginObservation: LoginObservation);
                case PrivilegedOperationKind.TailscaleLoginBegin:
                    Begins++; LastIntent = request.TailscaleLogin!.Intent;
                    var issued = new TailscaleLoginReceipt(operationId, TailscaleLoginState.Issued, DateTimeOffset.UtcNow, LoginObservation.PreferencesRevision, LoginObservation.Revision, TailscaleLoginUrl.Fingerprint("https://login.tailscale.com/a/testChallenge123"));
                    _loginReceipts[operationId] = issued;
                    if (DropLoginReply) { DropLoginReply = false; return new(false, ProblemCode: PrivilegedProblemCode.HelperUnavailable); }
                    return new(true, TailscaleLoginReceipt: issued);
                case PrivilegedOperationKind.TailscaleLoginReceipt: return new(true, TailscaleLoginReceipt: ExposeLoginReceipt ? _loginReceipts.GetValueOrDefault(operationId) : null);
                case PrivilegedOperationKind.TailscaleLoginChallenge:
                    Challenges++; if (Challenges != 1) return new(false, ProblemCode: PrivilegedProblemCode.Conflict);
                    return new(true, TailscaleLoginChallenge: new(operationId, "https://login.tailscale.com/a/testChallenge123", LoginObservation));
                case PrivilegedOperationKind.TailscaleLoginRecoveryRead: return new(true, TailscaleLoginRecovery: new(operationId, LoginObservation, true));
                case PrivilegedOperationKind.TailscaleLoginClose:
                    Closes++; var closure = new TailscaleLoginClosure(request.TailscaleLoginIdentity!, LoginObservation, DateTimeOffset.UtcNow); _closures[operationId] = closure;
                    return new(true, TailscaleLoginClosure: closure);
                case PrivilegedOperationKind.TailscaleLoginRecoveryReceipt: return new(true, TailscaleLoginClosure: _closures.GetValueOrDefault(operationId));
                default: throw new InvalidOperationException("Unexpected external Helper verb " + request.Operation);
            }
        }
    }
}

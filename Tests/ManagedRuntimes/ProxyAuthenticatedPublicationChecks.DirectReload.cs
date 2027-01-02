using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Protocol.Settings;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.ManagedRuntimes;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Proxy.Mihomo;
using RelaxKonOS.Server.Proxy.Platform;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;

internal static partial class ProxyAuthenticatedPublicationChecks
{
    private static async Task VerifyDirectReloadLossAsync(string root, string socket, ProxySystemdGuardProbe guard)
    {
        var paths = new RelaxKonOS.Server.Proxy.Platform.ProxyPlatformPaths();
        var protection = ManagedServiceChecks.OpenProtection(root);
        var secrets = new RelaxKonOS.Server.Proxy.Mihomo.DataProtectionProxyControllerSecretStore(
            new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { ContentRootPath = Path.Combine(root, "full-server") }, protection);
        var active = Path.Combine(paths.GetProtectedConfigurationDirectory(), "active.yaml");
        var nativeOptions = new RelaxKonOS.Server.Proxy.Mihomo.MihomoControllerOptions { Endpoint = new("http://127.0.0.1:9090/") };
        using var upstream = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = nativeOptions.Endpoint };
        using var native = new RelaxKonOS.Server.Proxy.Mihomo.MihomoControllerClient(upstream, secrets, nativeOptions);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var relay = builder.Build();
        var dropAfterDispatch = false;
        var holdResponse = true;
        var dropAppliedReloadReply = false;
        var relayWrites = 0;
        var nativeWrites = 0;
        var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource? releaseHeldReply = null;
        relay.Run(async context =>
        {
            var reload = HttpMethods.IsPut(context.Request.Method) && context.Request.Path == "/configs";
            if (reload)
            {
                Interlocked.Increment(ref relayWrites);
                if (!Volatile.Read(ref dropAfterDispatch)) { context.Abort(); return; }
            }
            using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), context.Request.Path + context.Request.QueryString);
            request.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToArray());
            if (reload)
            {
                request.Content = new StreamContent(context.Request.Body);
                request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(context.Request.ContentType!);
            }
            using var response = await upstream.SendAsync(request, context.RequestAborted);
            if (reload && response.IsSuccessStatusCode)
            {
                Interlocked.Increment(ref nativeWrites);
                committed.TrySetResult();
                if (Volatile.Read(ref dropAppliedReloadReply)) { context.Abort(); return; }
                if (Volatile.Read(ref holdResponse))
                {
                    if (Volatile.Read(ref releaseHeldReply) is { } release)
                    {
                        await release.Task.WaitAsync(context.RequestAborted);
                        context.Abort();
                        return;
                    }
                    await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
                    return;
                }
            }
            context.Response.StatusCode = (int)response.StatusCode;
            await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
        });
        await relay.StartAsync();
        var address = relay.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var previous = await new RelaxKonOS.Server.Proxy.ProxySettingsReader(paths).GetAsync(default);
        var original = await File.ReadAllBytesAsync(active);
        var pid = guard.RuntimePid;
        await guard.VerifyTrafficAsync(async (_, ct) =>
        {
            var oldLevel = await ReadLevelAsync(ct);
            if (oldLevel == "warning") throw new InvalidOperationException("The test must change the live log level.");
            var rejectedPaths = await CreatePathsAsync("before-dispatch", ct);
            var rejected = new RelaxKonOS.Server.Proxy.Mihomo.MihomoPublicationStore(rejectedPaths, protection);
            if (await ExecuteDirectReloadFixtureAsync(root, rejectedPaths.GetStateDirectory(), address, ct) != ProxyProblemCodes.RecoveryRequired
                || (await rejected.ReadAsync(ct)).DirectReload is null
                || Volatile.Read(ref relayWrites) != 1 || Volatile.Read(ref nativeWrites) != 0
                || !(await File.ReadAllBytesAsync(active, ct)).SequenceEqual(original) || await ReadLevelAsync(ct) != oldLevel)
                throw new InvalidOperationException("A pre-dispatch disconnect did not keep the original durable checkpoint and configuration.");

            var crashPaths = await CreatePathsAsync("after-dispatch", ct);
            var beforeCrash = new RelaxKonOS.Server.Proxy.Mihomo.MihomoPublicationStore(crashPaths, protection);
            Volatile.Write(ref dropAfterDispatch, true);
            var start = new ProcessStartInfo("dotnet") { UseShellExecute = false };
            foreach (var argument in new[] { typeof(ProxyAuthenticatedPublicationChecks).Assembly.Location,
                "runtime-proxy-direct-reload-crash", root, crashPaths.GetStateDirectory(), address })
                start.ArgumentList.Add(argument);
            using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start the private direct reload writer.");
            Guid operation;
            try
            {
                if (await Task.WhenAny(committed.Task, child.WaitForExitAsync(ct)).WaitAsync(ct) != committed.Task)
                    throw new InvalidOperationException($"The direct writer exited before the real controller acknowledgement. Exit={child.ExitCode}.");
                var checkpoint = (await beforeCrash.ReadAsync(ct)).DirectReload
                    ?? throw new InvalidOperationException("The original direct checkpoint was not durable before native apply.");
                operation = checkpoint.OperationId;
                if (RelaxKonOS.Server.Proxy.Mihomo.MihomoPublicationStore.Identity(await File.ReadAllTextAsync(active, ct)) != checkpoint.CandidateIdentity
                    || await ReadLevelAsync(ct) != "warning" || Volatile.Read(ref nativeWrites) != 1)
                    throw new InvalidOperationException("The crash barrier did not reach the actual candidate.");
                child.Kill();
                await child.WaitForExitAsync(ct);
                if (child.ExitCode == 0) throw new InvalidOperationException("The direct writer did not crash.");
            }
            finally { await StopAsync(child); }

            var afterCrash = new RelaxKonOS.Server.Proxy.Mihomo.MihomoPublicationStore(crashPaths, protection);
            var services = new ServiceCollection();
            services.AddSingleton(afterCrash);
            services.AddSingleton<RelaxKonOS.Server.Proxy.Mihomo.MihomoPublicationRecoveryService>();
            services.AddLogging();
            await using var provider = services.BuildServiceProvider();
            var recovery = new RelaxKonOS.Server.Proxy.Mihomo.MihomoPublicationRecoveryScheduler(
                provider.GetRequiredService<IServiceScopeFactory>(),
                provider.GetRequiredService<ILogger<RelaxKonOS.Server.Proxy.Mihomo.MihomoPublicationRecoveryScheduler>>());
            var blocked = await recovery.ScanAsync(null, ct);
            if (blocked != operation || await recovery.ScanAsync(blocked, ct) != operation
                || (await afterCrash.ReadAsync(ct)).DirectReload?.OperationId != operation
                || await ExecuteDirectReloadFixtureAsync(root, crashPaths.GetStateDirectory(), address, ct) != ProxyProblemCodes.RecoveryRequired
                || Volatile.Read(ref relayWrites) != 2 || Volatile.Read(ref nativeWrites) != 1
                || !(await File.ReadAllBytesAsync(active, ct)).SequenceEqual(original)
                || await new RelaxKonOS.Server.Proxy.ProxySettingsReader(crashPaths).GetAsync(ct) != previous
                || await ReadLevelAsync(ct) != "warning" || guard.RuntimePid != pid)
                throw new InvalidOperationException("Restart did not preserve the original identity, old disk state and live unknown result without replay.");

            // An external controller reload has no Helper receipt. Recovery must work without a
            // privileged transport and must not reinterpret the live candidate as a success.
            var runtime = new MihomoRuntimeService(null!, afterCrash, null!, null!, null!);
            var directRecovery = new MihomoRuntimeRecoveryService(afterCrash, runtime, null!, null!, null!);
            var pending = await new MihomoRuntimePublicationReader(afterCrash, null!, null!).RecoveryAsync(ct);
            var receipt = await directRecovery.RetryAsync(operation, ct);
            if (!pending.Required || pending.OperationId != operation || pending.Service is not null
                || receipt != new RuntimeSwitchResult(operation, RuntimeSwitchOutcome.RecoveryRequired, "runtime.direct_reload_unverified")
                || (await afterCrash.ReadAsync(ct)).DirectReload?.OperationId != operation
                || Volatile.Read(ref relayWrites) != 2 || Volatile.Read(ref nativeWrites) != 1
                || !(await File.ReadAllBytesAsync(active, ct)).SequenceEqual(original)
                || await ReadLevelAsync(ct) != "warning" || guard.RuntimePid != pid)
                throw new InvalidOperationException("Named direct recovery replayed or closed the unknown live result.");
            Console.WriteLine($"PASS MIHOMO DIRECT NAMED RECOVERY: original {operation}; recoveryRequired, one native candidate, zero replay");

            if (await native.ReloadAsync(ct) is not null || await ReadLevelAsync(ct) != oldLevel)
                throw new InvalidOperationException("Explicit fixture cleanup did not reload the original protected configuration.");
            Console.WriteLine($"PASS MIHOMO DIRECT RELOAD LOSS: original {operation}; pre-dispatch loss and real post-apply process crash, disk recovery without replay");
        });

        await guard.VerifyTrafficAsync(async (_, ct) =>
        {
            var fixturePaths = await CreatePathsAsync("direct-code", ct);
            var ledger = new MihomoPublicationStore(fixturePaths, protection);
            var loaded = new TaskCompletionSource<(WeakReference Code, Task Unloaded)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var priorNative = Volatile.Read(ref nativeWrites);
            var priorRelay = Volatile.Read(ref relayWrites);
            var oldLevel = await ReadLevelAsync(ct);
            committed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref releaseHeldReply, release);
            AppDomain.CurrentDomain.AssemblyLoad += Observe;
            try
            {
                var task = ExecuteDirectReloadFixtureAsync(root, fixturePaths.GetStateDirectory(), address, ct);
                var generation = await loaded.Task.WaitAsync(ct);
                await committed.Task.WaitAsync(ct);
                var pending = (await ledger.ReadAsync(ct)).DirectReload
                    ?? throw new InvalidOperationException("Missing the original direct publication checkpoint.");
                if (task.IsCompleted || generation.Unloaded.IsCompleted || !generation.Code.IsAlive
                    || Volatile.Read(ref nativeWrites) != priorNative + 1 || await ReadLevelAsync(ct) != "warning")
                    throw new InvalidOperationException("The direct execution generation did not retain the real native response.");
                release.TrySetResult();
                if (await task != ProxyProblemCodes.RecoveryRequired
                    || (await ledger.ReadAsync(ct)).DirectReload?.OperationId != pending.OperationId)
                    throw new InvalidOperationException("The direct response loss did not preserve the original checkpoint.");
                await generation.Unloaded.WaitAsync(ct);
                using var collection = CancellationTokenSource.CreateLinkedTokenSource(ct);
                collection.CancelAfter(TimeSpan.FromSeconds(10));
                while (generation.Code.IsAlive)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    await Task.Delay(50, collection.Token);
                }
                GC.KeepAlive(task);
                if (await ExecuteDirectReloadFixtureAsync(root, fixturePaths.GetStateDirectory(), address, ct) != ProxyProblemCodes.RecoveryRequired
                    || Volatile.Read(ref relayWrites) != priorRelay + 1
                    || !(await File.ReadAllBytesAsync(active, ct)).SequenceEqual(original)
                    || guard.RuntimePid != pid)
                    throw new InvalidOperationException("Retry replayed the original direct reload or changed native ownership.");
                if (await native.ReloadAsync(ct) is not null || await ReadLevelAsync(ct) != oldLevel)
                    throw new InvalidOperationException("Explicit fixture cleanup did not restore the initial log level.");
                Console.WriteLine($"PASS MIHOMO DIRECT EXECUTION COLLECTION: {pending.OperationId}; real reply held, original unknown receipt, collected code and no replay");
            }
            finally
            {
                release.TrySetResult();
                Volatile.Write(ref releaseHeldReply, null);
                AppDomain.CurrentDomain.AssemblyLoad -= Observe;
            }

            void Observe(object? sender, AssemblyLoadEventArgs args)
            {
                if (args.LoadedAssembly.GetName().Name != "RelaxKonOS.ServerModule.Proxy"
                    || System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(args.LoadedAssembly) is not { Name: { } name } context
                    || !name.StartsWith("proxy-direct-publication:", StringComparison.Ordinal)) return;
                var unloading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                context.Unloading += _ => unloading.TrySetResult();
                loaded.TrySetResult((new WeakReference(context), unloading.Task));
            }
        });

        Volatile.Write(ref holdResponse, false);
        foreach (var barrier in new[] { "before-sqlite", "after-sqlite" })
        {
            await guard.VerifyTrafficAsync(async (_, ct) =>
            {
                var profilePaths = await CreatePathsAsync(barrier, ct);
                var stateDir = profilePaths.GetStateDirectory();
                var repository = await MihomoProfilePublicationChecks.CreateAsync(stateDir);
                var profile = await repository.UpsertAsync(null, barrier, MihomoEngine.Id, null, static () => Task.FromResult(true), ct);
                var store = new MihomoPublicationStore(profilePaths, protection);
                var priorWrites = Volatile.Read(ref nativeWrites);
                var priorRequests = Volatile.Read(ref relayWrites);
                var start = new ProcessStartInfo("dotnet") { UseShellExecute = false };
                foreach (var argument in new[] { typeof(ProxyAuthenticatedPublicationChecks).Assembly.Location,
                    "runtime-proxy-direct-profile-crash", root, stateDir, address, guard.RuntimeExecutable, profile.Id.ToString("D"), barrier })
                    start.ArgumentList.Add(argument);
                using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start the direct profile writer.");
                MihomoDirectReload checkpoint;
                try
                {
                    while (!File.Exists(Path.Combine(stateDir, "commit-barrier")))
                    {
                        if (child.HasExited) throw new InvalidOperationException($"The direct profile writer exited before {barrier}. Exit={child.ExitCode}.");
                        await Task.Delay(30, ct);
                    }
                    checkpoint = (await store.ReadAsync(ct)).DirectReload
                        ?? throw new InvalidOperationException("The acknowledged profile checkpoint was not durable.");
                    var observed = await repository.GetAsync(profile.Id, ct);
                    var sqliteCommitted = barrier == "after-sqlite";
                    if (!checkpoint.ProfileReloadConfirmed || checkpoint.Profile?.ProfileId != profile.Id
                        || observed?.Revision != profile.Revision + (sqliteCommitted ? 1 : 0) || observed.IsActive != sqliteCommitted
                        || Volatile.Read(ref nativeWrites) != priorWrites + 1 || Volatile.Read(ref relayWrites) != priorRequests + 1
                        || await ReadConfigAsync("mode", ct) != "rule")
                        throw new InvalidOperationException($"Unexpected side effects at {barrier}.");
                    child.Kill();
                    await child.WaitForExitAsync(ct);
                    if (child.ExitCode == 0) throw new InvalidOperationException("The profile writer did not crash.");
                }
                finally { await StopAsync(child); }

                var reopened = new MihomoPublicationStore(profilePaths, protection);
                var services = new ServiceCollection().AddSingleton(reopened)
                    .AddSingleton<IProxyProfileRepository>(await MihomoProfilePublicationChecks.CreateAsync(stateDir))
                    .AddSingleton<MihomoPublicationRecoveryService>().AddLogging();
                await using var provider = services.BuildServiceProvider();
                var recovery = provider.GetRequiredService<MihomoPublicationRecoveryService>();
                var named = new MihomoRuntimeRecoveryService(reopened, null!, null!, null!, null!, repository);
                if (await recovery.ReconcileAsync(ct) is not null || await reopened.ReadPendingIdentityAsync(ct) is not null
                    || await named.RetryAsync(checkpoint.OperationId, ct) != new RuntimeSwitchResult(checkpoint.OperationId, RuntimeSwitchOutcome.Succeeded, null)
                    || await repository.GetAsync(profile.Id, ct) is not { IsActive: true } selected || selected.Revision != profile.Revision + 1
                    || MihomoPublicationStore.Identity(await File.ReadAllTextAsync(active, ct)) != checkpoint.CandidateIdentity
                    || Volatile.Read(ref nativeWrites) != priorWrites + 1 || Volatile.Read(ref relayWrites) != priorRequests + 1
                    || guard.RuntimePid != pid)
                    throw new InvalidOperationException($"Restart did not settle the original profile commit at {barrier}.");
                Console.WriteLine($"PASS MIHOMO DIRECT PROFILE RECOVERY: {barrier}, original {checkpoint.OperationId}, one native reload and one profile revision");
                await File.WriteAllBytesAsync(active, original, ct);
                if (await native.ReloadAsync(ct) is not null) throw new InvalidOperationException("Could not restore the private runtime after the profile case.");
            });
        }

        foreach (var barrier in new[] { "before-settings-file", "after-settings-file" })
        {
            await guard.VerifyTrafficAsync(async (_, ct) =>
            {
                var settingsPaths = await CreatePathsAsync(barrier, ct);
                var stateDir = settingsPaths.GetStateDirectory();
                var store = new MihomoPublicationStore(settingsPaths, protection);
                var reader = new ProxySettingsReader(settingsPaths);
                var prior = await reader.GetAsync(ct);
                if (!prior.SystemProxyEnabled || prior.LogLevel == "warning")
                    throw new InvalidOperationException("The native settings case requires the original active system proxy and a distinct log level.");
                var priorWrites = Volatile.Read(ref nativeWrites);
                var priorRequests = Volatile.Read(ref relayWrites);
                var start = new ProcessStartInfo("dotnet") { UseShellExecute = false };
                foreach (var argument in new[] { typeof(ProxyAuthenticatedPublicationChecks).Assembly.Location,
                    "runtime-proxy-direct-settings-crash", root, stateDir, address, socket, barrier })
                    start.ArgumentList.Add(argument);
                using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start the private settings writer.");
                MihomoDirectReload checkpoint;
                try
                {
                    while (!File.Exists(Path.Combine(stateDir, "settings-commit-barrier")))
                    {
                        if (child.HasExited) throw new InvalidOperationException($"The direct settings writer exited before {barrier}. Exit={child.ExitCode}.");
                        await Task.Delay(30, ct);
                    }
                    checkpoint = (await store.ReadAsync(ct)).DirectReload
                        ?? throw new InvalidOperationException("The acknowledged settings checkpoint was not durable.");
                    var expected = barrier == "before-settings-file" ? prior : prior with { LogLevel = "warning" };
                    if (checkpoint.ConfirmedSettings is null || await reader.GetAsync(ct) != expected
                        || await ReadLevelAsync(ct) != "warning" || Volatile.Read(ref nativeWrites) != priorWrites + 1
                        || Volatile.Read(ref relayWrites) != priorRequests + 1
                        || (await File.ReadAllLinesAsync(Path.Combine(stateDir, "host-applied"), ct)).Length != 1)
                        throw new InvalidOperationException($"Unexpected settings side effects at {barrier}.");
                    child.Kill();
                    await child.WaitForExitAsync(ct);
                    if (child.ExitCode == 0) throw new InvalidOperationException("The direct settings writer did not crash.");
                }
                finally { await StopAsync(child); }

                var reopened = new MihomoPublicationStore(settingsPaths, protection);
                var noHost = MihomoPublicationTransactionChecks.Stub<IHostSystemProxyService>(
                    _ => throw new InvalidOperationException("Local settings recovery must not dispatch the host proxy."));
                var files = new MihomoSettingsPublicationFiles(settingsPaths, noHost);
                var services = new ServiceCollection().AddSingleton(reopened).AddSingleton(files)
                    .AddSingleton<MihomoPublicationRecoveryService>().AddLogging();
                await using var provider = services.BuildServiceProvider();
                var recovery = provider.GetRequiredService<MihomoPublicationRecoveryService>();
                var named = new MihomoRuntimeRecoveryService(reopened, null!, null!, null!, null!, settingsFiles: files);
                var settingsFile = Path.Combine(stateDir, "mihomo-settings.json");
                var beforeCommit = await File.ReadAllBytesAsync(settingsFile, ct);
                var lastWrite = File.GetLastWriteTimeUtc(settingsFile);
                if (await recovery.ReconcileAsync(ct) is not null || await reopened.ReadPendingIdentityAsync(ct) is not null
                    || await named.RetryAsync(checkpoint.OperationId, ct) != new RuntimeSwitchResult(checkpoint.OperationId, RuntimeSwitchOutcome.Succeeded, null)
                    || await reader.GetAsync(ct) != (prior with { LogLevel = "warning" })
                    || Volatile.Read(ref nativeWrites) != priorWrites + 1 || Volatile.Read(ref relayWrites) != priorRequests + 1
                    || await ReadLevelAsync(ct) != "warning" || guard.RuntimePid != pid
                    || barrier == "after-settings-file" && (!(await File.ReadAllBytesAsync(settingsFile, ct)).SequenceEqual(beforeCommit)
                        || File.GetLastWriteTimeUtc(settingsFile) != lastWrite))
                    throw new InvalidOperationException($"Restart did not settle the original settings commit at {barrier}.");
                Console.WriteLine($"PASS MIHOMO DIRECT SETTINGS COMMIT RECOVERY: {barrier}, original {checkpoint.OperationId}, one native reload, one real Host acknowledgement, zero replay");
                await File.WriteAllBytesAsync(active, original, ct);
                if (await native.ReloadAsync(ct) is not null) throw new InvalidOperationException("Could not restore the private runtime after the settings case.");
            });
        }

        var newPort = ReserveProxyPort();
        foreach (var (name, drift, fault) in new[]
        {
            ("tracked-host-reply", false, ""), ("tracked-host-drift", true, ""),
            ("tracked-host-disable", false, ""), ("tracked-host-enable", false, ""),
            ($"tracked-host-port-{newPort}", false, ""), ($"tracked-host-port-{newPort}", true, ""),
            ($"tracked-host-port-{newPort}", true, "-reload-loss"), ($"tracked-host-port-{newPort}", true, "-reload-unapplied"),
            ($"tracked-host-port-{newPort}", true, "-reload-unobservable"), ($"tracked-host-port-{newPort}", true, "-helper-loss"),
            ($"tracked-host-port-{newPort}", true, "-guard-ready"), ($"tracked-host-port-{newPort}", true, "-defer-current")
        })
        {
            await guard.VerifyTrafficAsync(async (_, ct) =>
            {
                const string environment = "/etc/environment";
                const string journal = "/var/lib/relaxkonos-system-proxy/recovery.json";
                var portDrift = drift && name.StartsWith("tracked-host-port-", StringComparison.Ordinal);
                var caseName = portDrift ? name + "-drift" + fault : name;
                var settingsPaths = await CreatePathsAsync(caseName, ct);
                var stateDir = settingsPaths.GetStateDirectory();
                var store = new MihomoPublicationStore(settingsPaths, protection);
                var reader = new ProxySettingsReader(settingsPaths);
                var originalSettings = await reader.GetAsync(ct);
                var originalBypass = ReadEnvironment("no_proxy");
                var originalEndpoint = ReadEnvironment("http_proxy");
                var cleanupHost = new HostSystemProxyService(new UnixSocketPrivilegedOperationTransport(new() { SocketPath = socket },
                    NullLogger<UnixSocketPrivilegedOperationTransport>.Instance));
                var prior = originalSettings;
                if (name == "tracked-host-enable")
                {
                    prior = prior with { SystemProxyEnabled = false };
                    if (await cleanupHost.ApplyAsync(prior, originalSettings, enforce: false, ct) is not null || File.Exists(journal))
                        throw new InvalidOperationException("Could not establish the private disabled starting state.");
                    await File.WriteAllBytesAsync(Path.Combine(stateDir, "mihomo-settings.json"), JsonSerializer.SerializeToUtf8Bytes(prior), ct);
                }
                var priorEndpoint = ReadEnvironment("http_proxy");
                var candidate = TrackedCandidate(prior, name);
                var baselineYaml = original;
                if (fault is "-reload-loss" or "-reload-unapplied")
                {
                    var baselineFiles = new MihomoSettingsPublicationFiles(settingsPaths, cleanupHost);
                    var baselineWriter = new MihomoSettingsService(settingsPaths, native, secrets, nativeOptions,
                        cleanupHost, store, baselineFiles);
                    if (await baselineWriter.UpdateAsync(SettingsRequest(prior), static () => Task.FromResult(true), ct) is not null)
                        throw new InvalidOperationException("Could not establish the application's canonical starting configuration.");
                    baselineYaml = await File.ReadAllBytesAsync(active, ct);
                }
                var expectedEndpoint = candidate.SystemProxyEnabled ? $"http://127.0.0.1:{candidate.MixedPort}" : null;
                var priorWrites = Volatile.Read(ref nativeWrites);
                await using var hostRelay = new ReplyRelay("/run/rk-tracked-settings.sock", socket, ct,
                    static (kind, _) => kind == "LinuxSystemProxyApplyTracked");
                var start = new ProcessStartInfo("dotnet") { UseShellExecute = false };
                foreach (var argument in new[] { typeof(ProxyAuthenticatedPublicationChecks).Assembly.Location,
                    "runtime-proxy-direct-settings-crash", root, stateDir, address, hostRelay.Path, name })
                    start.ArgumentList.Add(argument);
                using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start the tracked settings writer.");
                Guid id;
                try
                {
                    if (await Task.WhenAny(hostRelay.Committed.Task, child.WaitForExitAsync(ct)).WaitAsync(ct) != hostRelay.Committed.Task)
                        throw new InvalidOperationException($"Tracked settings writer exited before the real Helper reply. Exit={child.ExitCode}.");
                    id = await hostRelay.Committed.Task;
                    var pending = (await store.ReadAsync(ct)).DirectReload;
                    if (pending is not { TrackedHostPolicy: true } || pending.OperationId != id
                        || pending.ConfirmedSettings?.Candidate != candidate
                        || candidate.SystemProxyEnabled && ReadEnvironment("http_proxy") != expectedEndpoint
                        || !candidate.SystemProxyEnabled && (File.Exists(journal) || ReadEnvironment("http_proxy") == originalEndpoint)
                        || (name is "tracked-host-reply" or "tracked-host-drift")
                            && ReadEnvironment("no_proxy")?.Contains("tracked-fixture.invalid", StringComparison.Ordinal) != true
                        || await reader.GetAsync(ct) != prior || Volatile.Read(ref nativeWrites) != priorWrites + 1)
                        throw new InvalidOperationException("The actual Helper mutation did not precede the lost response and local commit.");
                    child.Kill();
                    await child.WaitForExitAsync(ct);
                    hostRelay.DropHeldResponse();
                }
                finally { await StopAsync(child); }

                var deferCurrent = fault == "-defer-current";
                byte[]? frozenCandidate = null;
                if (deferCurrent)
                {
                    frozenCandidate = await File.ReadAllBytesAsync(active, ct);
                    await File.AppendAllTextAsync(active, "\n# Private fixture drift\n", ct);
                }
                else if (drift)
                {
                    var target = LinuxSystemProxyOperations.EnvironmentTarget;
                    var read = LinuxEnvironmentOperations.Execute(new(PrivilegedOperationKind.HostEnvironmentRead, EnvironmentTarget: target));
                    var edit = LinuxEnvironmentOperations.Execute(new(PrivilegedOperationKind.HostEnvironmentApply,
                        EnvironmentTarget: target, ExpectedRevision: read.HostEnvironment?.Revision,
                        EnvironmentChange: new([new("no_proxy", EnvironmentMutationKind.Set, "independent-fixture.invalid")], ConfirmHighImpact: true)));
                    if (!edit.Success) throw new InvalidOperationException("Could not introduce isolated host drift.");
                }
                var transport = new TrackedSettingsRecoveryTransport(new UnixSocketPrivilegedOperationTransport(new() { SocketPath = socket },
                    NullLogger<UnixSocketPrivilegedOperationTransport>.Instance), id);
                var host = new HostSystemProxyService(transport);
                var files = new MihomoSettingsPublicationFiles(settingsPaths, host);
                var reopened = new MihomoPublicationStore(settingsPaths, protection);
                var guardPass = new MihomoSystemProxyReconciler(settingsPaths, reader, secrets, host, reopened, settingsFiles: files,
                    observeController: () => native);
                var named = new MihomoRuntimeRecoveryService(reopened, null!, null!, null!, null!, settingsFiles: files);
                var afterEffect = await File.ReadAllBytesAsync(environment, ct);
                var afterEffectTime = File.GetLastWriteTimeUtc(environment);
                if (await guardPass.ReconcileSystemProxyAsync(true, ct) != (portDrift ? ProxyProblemCodes.RecoveryRequired : null))
                    throw new InvalidOperationException("The restarted guard did not maintain the persisted host policy.");
                var receipt = await named.RetryAsync(id, ct);
                var state = await reopened.ReadAsync(ct);
                if (receipt.OperationId != id || transport.Observations != (portDrift && !deferCurrent ? 2 : 1)
                    || transport.GuardWrites != (drift && !deferCurrent ? 1 : 0)
                    || Volatile.Read(ref nativeWrites) != priorWrites + 1 || guard.RuntimePid != pid
                    || (drift
                        ? receipt.Outcome != RuntimeSwitchOutcome.RecoveryRequired || state.DirectReload is null
                            || state.DirectReload.HostGuardSuperseded != !deferCurrent || state.DirectReload.HostGuardDeferred != deferCurrent
                            || await reader.GetAsync(ct) != prior || ReadEnvironment("http_proxy") != (portDrift ? expectedEndpoint : priorEndpoint)
                        : receipt.Outcome != RuntimeSwitchOutcome.Succeeded || state.DirectReload is not null
                            || await reader.GetAsync(ct) != candidate || !(await File.ReadAllBytesAsync(environment, ct)).SequenceEqual(afterEffect)
                            || File.GetLastWriteTimeUtc(environment) != afterEffectTime))
                    throw new InvalidOperationException("Guard attributed a new host effect to the original operation or failed to commit the original.");
                if (candidate.MixedPort != prior.MixedPort)
                {
                    await VerifyProxyListenerAsync(candidate.MixedPort, ct);
                    if (await CanConnectToProxyAsync(prior.MixedPort, ct))
                        throw new InvalidOperationException("Mihomo still accepted new connections on the old listener after the port changed.");
                    if (portDrift)
                    {
                        var guardedEffect = await File.ReadAllBytesAsync(environment, ct);
                        var guardedTime = File.GetLastWriteTimeUtc(environment);
                        var revision = state.Revision;
                        var reloadedGuardStore = new MihomoPublicationStore(settingsPaths, protection);
                        var restartedGuard = new MihomoSystemProxyReconciler(settingsPaths, reader, secrets, host, reloadedGuardStore,
                            settingsFiles: files, observeController: () => native);
                        if (await restartedGuard.ReconcileSystemProxyAsync(true, ct) != ProxyProblemCodes.RecoveryRequired
                            || (await reloadedGuardStore.ReadAsync(ct)).Revision != revision || transport.GuardWrites != (deferCurrent ? 0 : 1)
                            || !(await File.ReadAllBytesAsync(environment, ct)).SequenceEqual(guardedEffect)
                            || File.GetLastWriteTimeUtc(environment) != guardedTime || ReadEnvironment("no_proxy") != originalBypass)
                            throw new InvalidOperationException("Restarted guard changed the deferred host policy or its checkpoint.");
                        Console.WriteLine($"PASS MIHOMO GUARD PORT DEFERRED: original {id}, forwarding candidate, {transport.GuardWrites} distinct guard writes");
                    }
                }
                else if (name is "tracked-host-enable" or "tracked-host-disable")
                    await VerifyProxyListenerAsync(candidate.MixedPort, ct);
                Console.WriteLine($"PASS MIHOMO TRACKED HOST SETTINGS: {caseName}, original {id}, {receipt.Outcome}, one original Helper mutation, {transport.GuardWrites} separate guard calls");
                if (deferCurrent)
                {
                    await File.WriteAllBytesAsync(active, frozenCandidate!, ct);
                    if (await guardPass.ReconcileSystemProxyAsync(true, ct) is not null || transport.GuardWrites != 0
                        || (await named.RetryAsync(id, ct)).Outcome != RuntimeSwitchOutcome.Succeeded
                        || ReadEnvironment("http_proxy") != expectedEndpoint)
                        throw new InvalidOperationException("Deferral invalidated the original tracked receipt.");
                    Console.WriteLine($"PASS MIHOMO GUARD ORIGINAL RECEIPT: original {id}, no host replay");
                    await File.WriteAllBytesAsync(active, original, ct);
                    if (await native.ReloadAsync(ct) is not null
                        || await cleanupHost.ApplyAsync(prior, candidate, enforce: true, ct) is not null)
                        throw new InvalidOperationException("Could not restore the disposable proxy fixture.");
                }
                else if (fault == "-guard-ready")
                {
                    await File.WriteAllBytesAsync(active, original, ct);
                    if (await native.ReloadAsync(ct) is not null)
                        throw new InvalidOperationException("Could not establish the restored private listener.");
                    await VerifyProxyListenerAsync(prior.MixedPort, ct);
                    if (await guardPass.ReconcileSystemProxyAsync(true, ct) is not null || transport.GuardWrites != 2
                        || (await reopened.ReadAsync(ct)).DirectReload is not { HostGuardDeferred: false, HostGuardSuperseded: true }
                        || (await named.RetryAsync(id, ct)).Outcome != RuntimeSwitchOutcome.RecoveryRequired
                        || ReadEnvironment("http_proxy") != priorEndpoint)
                        throw new InvalidOperationException("The guard did not resume the saved policy with a separate authority.");
                    Console.WriteLine($"PASS MIHOMO GUARD PORT READY: original {id}, one distinct guard write, original still pending");
                }
                else if (portDrift)
                {
                    await using var compensationRelay = new ReplyRelay("/run/rk-settings-compensate.sock", socket, ct,
                        (kind, _) => fault == "-helper-loss" && kind == "LinuxSystemProxyApplyTracked");
                    var compensationTransport = new CompensationTransport(new UnixSocketPrivilegedOperationTransport(
                        new() { SocketPath = compensationRelay.Path }, NullLogger<UnixSocketPrivilegedOperationTransport>.Instance), id);
                    var compensationFiles = new MihomoSettingsPublicationFiles(settingsPaths, new HostSystemProxyService(compensationTransport));
                    using var controller = new MihomoControllerClient(new HttpClient(new SocketsHttpHandler { UseProxy = false }), secrets,
                        new() { Endpoint = new(address + "/") });
                    var service = new MihomoDirectSettingsCompensationService(settingsPaths, reopened, compensationFiles, controller, secrets);
                    var attemptsBefore = Volatile.Read(ref relayWrites);
                    RuntimeSwitchResult restored;
                    var unapplied = fault == "-reload-unapplied";
                    var staysPending = unapplied || fault == "-reload-unobservable";
                    Volatile.Write(ref dropAppliedReloadReply, fault is "-reload-loss" or "-reload-unobservable");
                    if (unapplied) Volatile.Write(ref dropAfterDispatch, false);
                    try
                    {
                        if (fault == "-helper-loss")
                        {
                            restored = await VerifyDirectCompensationHttpAsync(settingsPaths, reopened, compensationFiles, controller,
                                secrets, compensationRelay, id, ct);
                        }
                        else restored = await service.CompensateAsync(id, true, ct);
                    }
                    finally
                    {
                        Volatile.Write(ref dropAppliedReloadReply, false);
                        if (unapplied) Volatile.Write(ref dropAfterDispatch, true);
                    }
                    if (restored.CompensationOperationId is not { } compensationId || compensationId == id
                        || restored.OperationId != id || restored.Outcome != (fault == "" ? RuntimeSwitchOutcome.Interrupted : RuntimeSwitchOutcome.RecoveryRequired))
                        throw new InvalidOperationException("Compensation did not return a separate operation identity and the expected original state.");
                    CompensationRecovery recovery;
                    if (fault is "-reload-loss" or "-reload-unapplied" or "-reload-unobservable" or "-helper-loss")
                    {
                        var recover = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true };
                        foreach (var argument in new[] { typeof(ProxyAuthenticatedPublicationChecks).Assembly.Location,
                            "runtime-proxy-direct-compensation-recover", root, stateDir, address, compensationRelay.Path, id.ToString() })
                            recover.ArgumentList.Add(argument);
                        using var restarted = Process.Start(recover) ?? throw new InvalidOperationException("Could not restart compensation recovery.");
                        try
                        {
                            var output = await restarted.StandardOutput.ReadToEndAsync(ct);
                            await restarted.WaitForExitAsync(ct);
                            if (restarted.ExitCode != 0 || JsonSerializer.Deserialize<CompensationRecovery>(output) is not { } observed)
                                throw new InvalidOperationException("The fresh compensation reader did not return its original receipt.");
                            if (fault == "-helper-loss" && observed.Applies != 0)
                                throw new InvalidOperationException("The restarted reader dispatched the original Helper compensation again.");
                            recovery = fault == "-helper-loss"
                                ? new(observed.Result, compensationTransport.Applies, compensationTransport.AppliedId)
                                : observed;
                        }
                        finally { await StopAsync(restarted); }
                    }
                    else
                    {
                        var reopenedCompensation = new MihomoDirectSettingsCompensationService(settingsPaths,
                            new MihomoPublicationStore(settingsPaths, protection), compensationFiles, controller, secrets);
                        var recovered = await reopenedCompensation.CompensateAsync(id, true, ct);
                        recovery = new(recovered, compensationTransport.Applies, compensationTransport.AppliedId);
                    }
                    var replay = recovery.Result;
                    var originalReceipt = await named.RetryAsync(id, ct);
                    var nativeCompensationReloads = unapplied ? 0 : 1;
                    if (replay != originalReceipt || replay.CompensationOperationId != compensationId
                        || replay.Outcome != (staysPending ? RuntimeSwitchOutcome.RecoveryRequired : RuntimeSwitchOutcome.Interrupted)
                        || Volatile.Read(ref relayWrites) != attemptsBefore + 1 || Volatile.Read(ref nativeWrites) != priorWrites + 1 + nativeCompensationReloads
                        || recovery.Applies != (staysPending ? 0 : 1) || guard.RuntimePid != pid
                        || recovery.Applies > 0 && recovery.AppliedId != compensationId
                        || !(await File.ReadAllBytesAsync(active, ct)).SequenceEqual(baselineYaml))
                        throw new InvalidOperationException($"Compensation {caseName} returned {replay.Outcome} with {recovery.Applies} Helper applies, or lost the original evidence.");
                    if (staysPending)
                    {
                        if (await guardPass.ReconcileSystemProxyAsync(true, ct) != (unapplied ? ProxyProblemCodes.RecoveryRequired : null)
                            || transport.GuardWrites != (unapplied ? 1 : 2)
                            || ReadEnvironment("http_proxy") != (unapplied ? expectedEndpoint : priorEndpoint)
                            || (await named.RetryAsync(id, ct)) != originalReceipt)
                            throw new InvalidOperationException("Guard maintenance claimed the pending compensation or chose an unready endpoint.");
                    }
                    if (unapplied)
                    {
                        await VerifyProxyListenerAsync(candidate.MixedPort, ct);
                        if (await CanConnectToProxyAsync(prior.MixedPort, ct))
                            throw new InvalidOperationException("The blocked reload unexpectedly restored the original listener.");
                        // Only the disposable fixture resets the service after checking the unchanged pending receipt.
                        if (await native.ReloadAsync(ct) is not null)
                            throw new InvalidOperationException("Could not restore the private listener for the next test.");
                    }
                    await VerifyProxyListenerAsync(prior.MixedPort, ct);
                    Console.WriteLine($"PASS MIHOMO EXPLICIT PORT COMPENSATION: {caseName}, original {id}, compensation {compensationId}, {replay.Outcome}, one reload attempt, {nativeCompensationReloads} native reloads, {recovery.Applies} Helper applies");
                    if (!baselineYaml.SequenceEqual(original))
                    {
                        await File.WriteAllBytesAsync(active, original, ct);
                        if (await native.ReloadAsync(ct) is not null)
                            throw new InvalidOperationException("Could not restore the private baseline configuration.");
                    }
                    if (staysPending && await cleanupHost.ApplyAsync(prior, prior, enforce: true, ct) is not null)
                        throw new InvalidOperationException("Could not restore the private host policy after the pending case.");
                }
                else
                {
                    await File.WriteAllBytesAsync(active, original, ct);
                    if (await native.ReloadAsync(ct) is not null) throw new InvalidOperationException("Could not restore the private runtime.");
                }
                if (!drift
                    && await cleanupHost.ApplyAsync(originalSettings, candidate, enforce: false, ct) is not null)
                    throw new InvalidOperationException("Could not restore the private proxy fixture.");
                if (ReadEnvironment("no_proxy") != originalBypass || ReadEnvironment("http_proxy") != originalEndpoint)
                    throw new InvalidOperationException("The original private system proxy policy was not restored.");
            });
        }

        static string? ReadEnvironment(string name)
        {
            var observed = LinuxEnvironmentOperations.Execute(new(PrivilegedOperationKind.HostEnvironmentRead,
                EnvironmentTarget: LinuxSystemProxyOperations.EnvironmentTarget));
            return observed.HostEnvironment?.Values.SingleOrDefault(value => value.Name == name)?.Value;
        }

        async Task<DirectReloadFixturePaths> CreatePathsAsync(string name, CancellationToken ct)
        {
            var state = Directory.CreateDirectory(Path.Combine(root, "direct-reload", name)).FullName;
            var source = Path.Combine(paths.GetStateDirectory(), "mihomo-settings.json");
            await File.WriteAllBytesAsync(Path.Combine(state, "mihomo-settings.json"), await File.ReadAllBytesAsync(source, ct), ct);
            return new(state);
        }

        Task<string?> ReadLevelAsync(CancellationToken ct) => ReadConfigAsync("log-level", ct);

        async Task<string?> ReadConfigAsync(string property, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "configs");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await secrets.GetOrCreateAsync(ct));
            using var response = await upstream.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            return body.RootElement.GetProperty(property).GetString();
        }
    }
}

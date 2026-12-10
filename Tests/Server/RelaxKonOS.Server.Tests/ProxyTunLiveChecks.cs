using Microsoft.AspNetCore.Builder;
using RelaxKonOS.Server.Startup;
using System.Diagnostics;

internal static class ProxyTunLiveChecks
{
    private const string Device = "rk-mb04-tun";
    private const string ManagementPeer = "192.0.2.4";
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(15);

    internal static async Task RunAsync(string originalNamespace, string? mihomoExecutable = null)
    {
        await RequirePrivateNamespaceAsync(originalNamespace);
        if (System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Any(network => network.Name != "lo"))
            throw new InvalidOperationException("The private namespace already contains network devices.");
        await RunIpAsync("link", "add", "rk-egress", "type", "veth", "peer", "name", "rk-peer");
        try
        {
            await RunIpAsync("address", "add", "192.0.2.2/24", "dev", "rk-egress");
            await RunIpAsync("address", "add", "192.0.2.3/24", "dev", "rk-peer");
            await RunIpAsync("link", "set", "rk-egress", "up");
            await RunIpAsync("link", "set", "rk-peer", "up");
            await AddDefaultRouteAsync();
            await RunIpAsync("link", "set", "lo", "up");
            var baselineRules = await ReadRulesAsync();
            var directory = Directory.CreateTempSubdirectory("relaxkonos-tun-crash-");
            try
            {
                var paths = new TestProxyPaths(directory.FullName);
                var port = mihomoExecutable is null ? 0 : ReservePort();
                var calls = new ControllerRequestCounter();
                using var http = new HttpClient(calls);
                using var mihomo = mihomoExecutable is null ? null : await StartMihomoAsync(mihomoExecutable, directory.FullName, paths, port);
                try
                {
                    var publication = new MihomoPublicationStore(paths, new EphemeralDataProtectionProvider());
                    var runtime = new NamespaceTunRuntime(inner: port == 0 ? null : CreateMihomoRuntime(paths, port, http, publication));
                    var safety = new ProxyTunSafetyService(paths, new HostProxyNetworkSafetyPlatform(), runtime);
                    using (var worker = DockerProcessRecoveryChecks.StartWorker("--proxy-tun-live-worker", originalNamespace, directory.FullName, port.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                    {
                        try
                        {
                            var response = await worker.StandardOutput.ReadLineAsync().WaitAsync(Budget);
                            TestAssert.Assert(response == "TUN_ACTIVE" && !worker.HasExited && await DeviceExistsAsync(),
                                "The original worker must own a real TUN transition before termination.");
                            TestAssert.Assert((await safety.GetStatusAsync(default)) is { RecoveryRequired: true, HasRecoveryMarker: true },
                                "The original incomplete marker must be durable before the crash.");
                            if (mihomo is not null)
                            {
                                var tunneled = await RunIpAsync("route", "get", "198.51.100.53");
                                var management = await RunIpAsync("route", "get", "192.0.2.1");
                                TestAssert.Assert(tunneled.Contains($" dev {Device} ", StringComparison.Ordinal)
                                    && management.Contains(" dev rk-egress ", StringComparison.Ordinal)
                                    && await ReadRulesAsync() != baselineRules,
                                    $"Automatic routing must select TUN while excluding the management gateway. Probe={tunneled}; gateway={management}");
                                await VerifyDnsHijackAsync();
                            }
                            worker.Kill();
                            await worker.WaitForExitAsync().WaitAsync(Budget);
                            TestAssert.Assert(worker.ExitCode != 0 && await DeviceExistsAsync(),
                                "The original worker must exit while leaving its persistent test TUN behind.");
                        }
                        finally { await DockerProcessRecoveryChecks.StopWorkerAsync(worker); }
                    }

                    var original = await safety.CaptureRecoveryAsync(includeCurrentSession: true, default)
                        ?? throw new InvalidOperationException("The original TUN marker was lost.");
                    if (mihomo is not null)
                    {
                        var publicationId = Guid.NewGuid();
                        var activePath = Path.Combine(paths.GetProtectedConfigurationDirectory(), "active.yaml");
                        var yaml = await File.ReadAllTextAsync(activePath);
                        var candidate = new RelaxKonOS.Protocol.ManagedRuntimes.MihomoPublishedRuntime(
                            yaml, [], port, "fixture-schedule-secret", [new("127.0.0.1", port)]);
                        await publication.Gate.WaitAsync();
                        try { await publication.BeginAsync(publicationId, 0, candidate, default); }
                        finally { publication.Gate.Release(); }
                        var schedulePath = Path.Combine(paths.GetStateDirectory(), "mihomo-publication.protected.schedule");
                        File.Delete(schedulePath);
                        TestAssert.Assert(await publication.ReadPendingIdentityAsync(default) == publicationId && File.Exists(schedulePath),
                            "The schedule must rebuild the original pending publication identity.");
                        TestAssert.Assert(await safety.RecoverAsync(original, default) == ProxyProblemCodes.RecoveryRequired
                            && await DeviceExistsAsync() && calls.Reloads == 0
                            && await File.ReadAllTextAsync(activePath) == yaml
                            && await safety.CaptureRecoveryAsync(includeCurrentSession: true, default) == original,
                            "Pending publication must block a competing live TUN reload and preserve both authorities.");
                        await publication.Gate.WaitAsync();
                        try { await publication.AbortAsync(publicationId, null, notStarted: true, default); }
                        finally { publication.Gate.Release(); }
                        TestAssert.Assert(await publication.ReadPendingIdentityAsync(default) is null,
                            "The schedule must observe the exact not-started publication closure.");
                        Console.WriteLine($"PASS MIHOMO LIVE PUBLICATION GATE: publication={publicationId}; TUN recovery={original.OperationId}; competing reloads=0");
                    }
                    if (mihomo is not null)
                    {
                        calls.BlockNextReload = true;
                        TestAssert.Assert(await safety.RecoverAsync(original, default) == ProxyProblemCodes.RecoveryRequired
                            && await DeviceExistsAsync() && calls.Reloads == 0 && calls.BlockedReloads == 1
                            && await safety.CaptureRecoveryAsync(includeCurrentSession: true, default) == original
                            && (await runtime.IsEnabledAsync(default)) is { Succeeded: true, Enabled: true },
                            "A controller that reconnects but still reports TUN enabled cannot close the original recovery.");
                        Console.WriteLine($"PASS MIHOMO LIVE UNAPPLIED RELOAD: operation={original.OperationId}; marker retained; native reloads=0");
                    }
                    calls.DropNextReloadResponse = mihomo is not null;
                    await RunIpAsync("route", "del", "default", "via", "192.0.2.1", "dev", "rk-egress");
                    TestAssert.Assert(await safety.RecoverAsync(original, default) == ProxyProblemCodes.RecoveryRequired
                        && !await DeviceExistsAsync() && await safety.CaptureRecoveryAsync(includeCurrentSession: true, default) == original,
                        "Unknown management route must preserve the original recovery marker after real TUN removal.");
                    TestAssert.Assert(await safety.EnableAsync(Guid.NewGuid(), null, default) == ProxyProblemCodes.RecoveryRequired,
                        "An unresolved marker must block a new TUN activation.");

                    var disableRequests = calls.Reloads;
                    if (mihomo is not null) TestAssert.Assert(disableRequests == 1 && calls.DroppedResponses == 1, "Initial recovery must issue exactly one real disable reload.");
                    await AddDefaultRouteAsync();
                    await RunIpAsync("route", "add", ManagementPeer + "/32", "dev", "rk-peer");
                    try
                    {
                        TestAssert.Assert((await RunIpAsync("route", "get", "192.0.2.1")).Contains(" dev rk-egress ", StringComparison.Ordinal)
                            && (await RunIpAsync("route", "get", ManagementPeer)).Contains(" dev rk-peer ", StringComparison.Ordinal)
                            && await safety.RecoverAsync(original, default) == ProxyProblemCodes.RecoveryRequired
                            && await safety.CaptureRecoveryAsync(includeCurrentSession: true, default) == original
                            && runtime.LastOperationId == original.OperationId && calls.Reloads == disableRequests,
                            "A peer-route override must retain the original recovery even with the default gateway present.");
                        Console.WriteLine($"PASS TUN MANAGEMENT PEER ROUTE: operation={original.OperationId}; default route present, wrong peer route retained original marker; no reload replay");
                    }
                    finally
                    {
                        await RunIpAsync("route", "del", ManagementPeer + "/32", "dev", "rk-peer");
                        await RunIpAsync("route", "del", "default", "via", "192.0.2.1", "dev", "rk-egress");
                    }
                    var recoveryLog = new RecoveryAttemptLog();
                    var builder = WebApplication.CreateBuilder();
                    builder.Logging.ClearProviders();
                    builder.AddProxyRuntimeServices();
                    builder.Services.AddSingleton<IProxyPlatformPaths>(paths);
                    builder.Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
                    builder.Services.AddSingleton(publication);
                    builder.Services.AddSingleton<IProxyTunSafetyService>(safety);
                    builder.Services.AddSingleton<ILogger<ProxyRecoveryHostedService>>(recoveryLog);
                    var context = ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory");
                    var catalog = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string>());
                    var modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(catalog.KnownModuleIds.Where(id => id != RelaxKonOS.Server.Startup.ServerModules.ProxyId).ToHashSet(StringComparer.Ordinal));
                    modules.ConfigureServices(builder, context);
                    var recoveryRegistration = builder.Services.Single(service => service.ServiceType == typeof(IHostedService)
                        && service.ImplementationType == typeof(ProxyRecoveryHostedService));
                    // Resolve only the production TUN worker; other Core workers may require
                    // host integrations that this namespace does not provide.
                    builder.Services.AddSingleton(typeof(ProxyRecoveryHostedService), recoveryRegistration.ImplementationType!);
                    await using (var owner = builder.Build())
                    {
                        await modules.ValidateDeactivationAsync(owner.Services, context, default);
                        TestAssert.Assert(owner.Services.GetService<IProxyEngineRegistry>() is null,
                            "The disabled management graph must stay absent during live Core recovery.");
                        var recovery = owner.Services.GetRequiredService<ProxyRecoveryHostedService>();
                        await recovery.StartAsync(default);
                        try
                        {
                            await recoveryLog.Pending.Task.WaitAsync(Budget);
                            TestAssert.Assert(!recovery.ExecuteTask!.IsCompleted
                                && await safety.CaptureRecoveryAsync(includeCurrentSession: true, default) == original
                                && calls.Reloads == disableRequests,
                                "The same Core worker must retain the original marker while the route is missing.");
                            var markerPath = Path.Combine(paths.GetStateDirectory(), "proxy-tun-recovery.json");
                            var savedMarker = markerPath + ".fixture";
                            File.Move(markerPath, savedMarker);
                            try
                            {
                                File.CreateSymbolicLink(markerPath, savedMarker);
                                await recoveryLog.Unreadable.Task.WaitAsync(TimeSpan.FromSeconds(45));
                                TestAssert.Assert(!recovery.ExecuteTask.IsCompleted && calls.Reloads == disableRequests,
                                    "A temporarily unsafe marker path must not end recovery or repeat the native reload.");
                            }
                            finally
                            {
                                File.Delete(markerPath);
                                File.Move(savedMarker, markerPath);
                            }
                            await AddDefaultRouteAsync();
                            await WaitForMarkerRemovalAsync(safety);
                            TestAssert.Assert(runtime.Removals == 1 && calls.Reloads == disableRequests,
                                "The Core worker must close the startup marker without another native disable.");

                            TestAssert.Assert(await safety.EnableAsync(Guid.NewGuid(), null, default) is null,
                                "A live session can start after Core restores the startup marker.");
                            var activeSession = await safety.CaptureRecoveryAsync(includeCurrentSession: true, default);
                            var beforeDisable = calls.Reloads;
                            await Task.Delay(TimeSpan.FromSeconds(31));
                            TestAssert.Assert(activeSession is not null && await DeviceExistsAsync()
                                && await safety.CaptureRecoveryAsync(includeCurrentSession: true, default) == activeSession
                                && calls.Reloads == beforeDisable,
                                "The running Core scanner must leave a completed session and its native configuration intact.");

                            await RunIpAsync("route", "del", "default", "via", "192.0.2.1", "dev", "rk-egress");
                            TestAssert.Assert(await safety.DisableAsync(default) == ProxyProblemCodes.RecoveryRequired
                                && !await DeviceExistsAsync()
                                && await safety.CaptureRecoveryAsync(includeCurrentSession: false, default) == activeSession,
                                "An interrupted teardown must retain the original session ID as unfinished work.");
                            var afterDisable = calls.Reloads;
                            await AddDefaultRouteAsync();
                            await WaitForMarkerRemovalAsync(safety);
                            TestAssert.Assert(!await DeviceExistsAsync() && calls.Reloads == afterDisable
                                && runtime.Removals == 2 && await ReadRulesAsync() == baselineRules,
                                "The same Core worker must close the post-start teardown after route repair without another disable.");
                            Console.WriteLine($"PASS TUN LIVE SAME-HOST RECOVERY: operation={activeSession!.OperationId}; completed session survived scan; recovered without a second disable");
                            if (mihomo is not null)
                                await VerifyCancelledActivationAsync(safety, calls, baselineRules);
                        }
                        finally { await recovery.StopAsync(default).WaitAsync(Budget); }
                    }
                    TestAssert.Assert(await safety.CaptureRecoveryAsync(includeCurrentSession: true, default) is null
                        && runtime.Removals == (mihomo is null ? 2 : 3),
                        "Every original marker must be resolved by the same Core worker.");
                    if (mihomo is not null)
                    {
                        await VerifyRecoveryDrainAsync(paths, safety, runtime, calls, baselineRules);
                        var restoredRoute = await RunIpAsync("route", "get", "198.51.100.53");
                        TestAssert.Assert(await ReadRulesAsync() == baselineRules
                            && restoredRoute.Contains(" via 192.0.2.1 dev rk-egress ", StringComparison.Ordinal),
                            $"Recovery must remove TUN policy rules and restore the baseline route. Probe={restoredRoute}");
                    }

                    TestAssert.Assert(await safety.EnableAsync(Guid.NewGuid(), null, default) is null,
                        "A fresh activation should succeed after the original route is verified.");
                    var replacement = await safety.CaptureRecoveryAsync(includeCurrentSession: true, default);
                    TestAssert.Assert(replacement is not null && replacement != original
                        && await safety.RecoverAsync(original, default) is null
                        && await safety.CaptureRecoveryAsync(includeCurrentSession: true, default) == replacement && await DeviceExistsAsync(),
                        "A stale recovery reference must leave a newer TUN session intact.");
                    TestAssert.Assert(await safety.DisableAsync(default) is null && !await DeviceExistsAsync(),
                        "The replacement TUN session must drain and remove its own device.");
                    if (mihomo is not null)
                    {
                        TestAssert.Assert(!mihomo.HasExited && (await runtime.IsEnabledAsync(default)) is { Succeeded: true, Enabled: false },
                            "The original Mihomo process must remain reachable with TUN disabled.");
                        var activePath = Path.Combine(paths.GetProtectedConfigurationDirectory(), "active.yaml");
                        var yaml = await File.ReadAllTextAsync(activePath);
                        var publicationId = Guid.NewGuid();
                        var candidate = new RelaxKonOS.Protocol.ManagedRuntimes.MihomoPublishedRuntime(
                            yaml, [], port, "fixture-schedule-secret", [new("127.0.0.1", port)]);
                        await publication.Gate.WaitAsync();
                        try
                        {
                            var state = await publication.ReadAsync(default);
                            await publication.BeginAsync(publicationId, state.Revision, candidate, default);
                        }
                        finally { publication.Gate.Release(); }
                        var reloads = calls.Reloads;
                        TestAssert.Assert(await safety.EnableAsync(Guid.NewGuid(), null, default) == ProxyProblemCodes.RecoveryRequired
                            && await publication.ReadPendingIdentityAsync(default) == publicationId
                            && await safety.CaptureRecoveryAsync(includeCurrentSession: true, default) is null && !await DeviceExistsAsync()
                            && calls.Reloads == reloads && await File.ReadAllTextAsync(activePath) == yaml && await ReadRulesAsync() == baselineRules,
                            "A publication gate rejection must leave neither a new TUN marker nor a native mutation.");
                        Console.WriteLine($"PASS MIHOMO LIVE TUN ADMISSION: publication={publicationId}; new TUN markers and reloads=0");

                        // The admission case only seeded an intent and proved no dispatch. Close that fixture before testing direct recovery.
                        await publication.Gate.WaitAsync();
                        try { await publication.AbortAsync(publicationId, null, notStarted: true, default); }
                        finally { publication.Gate.Release(); }
                        TestAssert.Assert(await safety.EnableAsync(Guid.NewGuid(), null, default) is null && await DeviceExistsAsync(),
                            "The direct checkpoint case requires a live TUN and verified original route.");
                        var tun = await safety.CaptureRecoveryAsync(includeCurrentSession: true, default);
                        var previous = await File.ReadAllTextAsync(activePath);
                        const string unconfirmed = "# private unconfirmed direct candidate";
                        var directCandidate = previous + "\n" + unconfirmed + "\n";
                        MihomoDirectReload direct;
                        await publication.Gate.WaitAsync();
                        try
                        {
                            direct = await publication.BeginDirectReloadAsync(previous, directCandidate, default);
                            await File.WriteAllTextAsync(activePath, directCandidate);
                        }
                        finally { publication.Gate.Release(); }
                        reloads = calls.Reloads;
                        TestAssert.Assert(tun is not null && await safety.EmergencyDisableAsync(default) is null
                            && calls.Reloads == reloads + 1 && !await DeviceExistsAsync() && await ReadRulesAsync() == baselineRules
                            && await safety.CaptureRecoveryAsync(includeCurrentSession: true, default) is null
                            && (await publication.ReadAsync(default)).DirectReload == direct && !mihomo.HasExited
                            && !(await File.ReadAllTextAsync(activePath)).Contains(unconfirmed, StringComparison.Ordinal),
                            "Emergency teardown must use the original configuration and retain the independent direct checkpoint.");
                        Console.WriteLine($"PASS MIHOMO LIVE DIRECT CHECKPOINT TUN SAFETY: direct={direct.OperationId}; TUN={tun!.OperationId}; one teardown from original YAML");
                    }
                    Console.WriteLine($"PASS TUN LIVE RECOVERY: operation={original.OperationId}; real device removed once, management disabled, same Core worker retried unsafe marker and verified route, stale recovery rejected; initial recovery reloads={disableRequests}; auto-route={mihomo is not null}; dns={mihomo is not null}; mihomo={mihomo is not null}");
                }
                finally { if (mihomo is not null) await DockerProcessRecoveryChecks.StopWorkerAsync(mihomo); }
            }
            finally
            {
                if (await DeviceExistsAsync()) await RunIpAsync("tuntap", "del", "dev", Device, "mode", "tun");
                directory.Delete(recursive: true);
            }
        }
        finally { await RunIpAsync("link", "del", "rk-egress"); }
    }

    private static async Task VerifyRecoveryDrainAsync(TestProxyPaths paths, ProxyTunSafetyService safety,
        NamespaceTunRuntime runtime, ControllerRequestCounter calls, string baselineRules)
    {
        TestAssert.Assert(await safety.EnableAsync(Guid.NewGuid(), null, default) is null, "The dedicated TUN must be active.");
        var original = await safety.CaptureRecoveryAsync(includeCurrentSession: true, default);
        var restarted = new ProxyTunSafetyService(paths, new HostProxyNetworkSafetyPlatform(), runtime);
        using var worker = new ProxyRecoveryHostedService(restarted, NullLogger<ProxyRecoveryHostedService>.Instance);
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deliver = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        calls.HoldNextReloadResponse = received;
        calls.DeliverHeldResponse = deliver.Task;
        var before = calls.Reloads;
        await worker.StartAsync(default);
        try
        {
            await received.Task.WaitAsync(Budget);
            using var deadline = new CancellationTokenSource();
            deadline.Cancel();
            var stopping = worker.StopAsync(deadline.Token);
            TestAssert.Assert(!stopping.IsCompleted && worker.ExecuteTask is { IsCompleted: false }
                && (await restarted.GetStatusAsync(default)).RecoveryRequired,
                "An expired stop waiter must preserve the actual response task and the unfinished marker.");
            deliver.SetResult();
            await stopping.WaitAsync(Budget);
            TestAssert.Assert(original is not null && !await DeviceExistsAsync() && await ReadRulesAsync() == baselineRules
                && await restarted.CaptureRecoveryAsync(includeCurrentSession: true, default) is null
                && calls.Reloads == before + 1,
                "Shutdown must drain route verification and close the original marker after exactly one native reload.");
            Console.WriteLine($"PASS MIHOMO LIVE RECOVERY DRAIN: operation={original!.OperationId}; one native disable; route and marker closed");
        }
        finally
        {
            deliver.TrySetResult();
            await worker.StopAsync(default).WaitAsync(Budget);
        }
    }

    private static async Task VerifyCancelledActivationAsync(ProxyTunSafetyService safety,
        ControllerRequestCounter calls, string baselineRules)
    {
        var initialReloads = calls.Reloads;
        var dispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        calls.HoldNextReloadResponse = dispatched;
        using var cancellation = new CancellationTokenSource();
        var activation = safety.EnableAsync(Guid.NewGuid(), null, cancellation.Token);
        try
        {
            await dispatched.Task.WaitAsync(Budget);
            using var deviceBudget = new CancellationTokenSource(Budget);
            while (!await DeviceExistsAsync()) await Task.Delay(50, deviceBudget.Token);
            TestAssert.Assert(!activation.IsCompleted && (await safety.GetStatusAsync(default)).RecoveryRequired
                && await ReadRulesAsync() != baselineRules,
                "The actual reload must install a device and leave the original task and safety marker active.");
            await RunIpAsync("route", "del", "default", "via", "192.0.2.1", "dev", "rk-egress");
        }
        finally
        {
            cancellation.Cancel();
            try { await activation.WaitAsync(Budget); }
            catch (OperationCanceledException) when (activation.IsCanceled) { }
        }
        TestAssert.Assert(activation.IsCanceled, "The caller must observe cancellation after the real activation.");
        var original = await safety.CaptureRecoveryAsync(includeCurrentSession: false, default)
            ?? throw new InvalidOperationException("Cancelled activation lost its durable marker.");
        await AddDefaultRouteAsync();
        await WaitForMarkerRemovalAsync(safety);
        TestAssert.Assert(!await DeviceExistsAsync() && await ReadRulesAsync() == baselineRules
            && calls.Reloads == initialReloads + 2,
            "Recovery must compensate once and must not replay activation after cancellation.");
        Console.WriteLine($"PASS MIHOMO LIVE CANCELLED ACTIVATION: operation={original.OperationId}; actual activation and compensation each reloaded once");
    }

    private static async Task WaitForMarkerRemovalAsync(IProxyTunSafetyService safety)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        while ((await safety.GetStatusAsync(budget.Token)).HasRecoveryMarker)
            await Task.Delay(100, budget.Token);
    }

    internal static async Task RunWorkerAsync(string originalNamespace, string root, int port)
    {
        await RequirePrivateNamespaceAsync(originalNamespace);
        var paths = new TestProxyPaths(root);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        var runtime = new NamespaceTunRuntime(pauseAfterCreate: true, inner: port == 0 ? null : CreateMihomoRuntime(paths, port, http));
        var safety = new ProxyTunSafetyService(paths, new HostProxyNetworkSafetyPlatform(), runtime);
        await safety.EnableAsync(Guid.NewGuid(), IPAddress.Parse(ManagementPeer).MapToIPv6(), default);
        throw new InvalidOperationException("The TUN activation crash barrier was bypassed.");
    }

    private static async Task VerifyDnsHijackAsync()
    {
        using var budget = new CancellationTokenSource(Budget);
        using var socket = new UdpClient(AddressFamily.InterNetwork);
        socket.Connect(IPAddress.Parse("198.51.100.53"), 53);
        // DNS query ID 0x4d04, one recursive question for mb04.test IN A.
        byte[] query = [0x4d, 4, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0,
            4, (byte)'m', (byte)'b', (byte)'0', (byte)'4',
            4, (byte)'t', (byte)'e', (byte)'s', (byte)'t', 0, 0, 1, 0, 1];
        await socket.SendAsync(query.AsMemory(), budget.Token);
        var answer = (await socket.ReceiveAsync(budget.Token)).Buffer;
        TestAssert.Assert(answer.Length >= query.Length + 16 && answer[0] == query[0] && answer[1] == query[1]
            && (answer[2] & 0x80) != 0 && (answer[3] & 0x0f) == 0 && answer[6] == 0 && answer[7] == 1
            && answer.AsSpan(answer.Length - 4).SequenceEqual(new byte[] { 203, 0, 113, 42 }),
            "Mihomo TUN must return the configured A answer for the isolated DNS query.");
    }

    private static int ReservePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static MihomoControllerClient CreateController(int port, HttpClient http) =>
        new(http, new StaticProxySecretStore(), new MihomoControllerOptions { Endpoint = new($"http://127.0.0.1:{port}/") });

    private static MihomoTunRuntimeController CreateMihomoRuntime(TestProxyPaths paths, int port, HttpClient http, MihomoPublicationStore? publication = null) =>
        new(paths, new NamespaceSettings(), CreateController(port, http),
            publication ?? new MihomoPublicationStore(paths, new EphemeralDataProtectionProvider()), new HostProxyTunDeviceObserver());

    private static async Task<Process> StartMihomoAsync(string executable, string root, TestProxyPaths paths, int port)
    {
        const string expected = "/var/lib/relaxkonos/proxy/engines/mihomo/versions/v1.19.33-linux-x64/mihomo";
        if (executable != expected || !File.Exists(executable))
            throw new ArgumentException("Expected the installed Mihomo acceptance binary.");
        Directory.CreateDirectory(paths.GetProtectedConfigurationDirectory());
        var config = Path.Combine(paths.GetProtectedConfigurationDirectory(), "active.yaml");
        await File.WriteAllTextAsync(config, $"""
            external-controller: 127.0.0.1:{port}
            secret: controller-secret
            mode: direct
            log-level: error
            hosts:
              "mb04.test": 203.0.113.42
            dns:
              enable: true
              enhanced-mode: redir-host
              use-hosts: true
              nameserver:
                - udp://127.0.0.1:65534
            tun:
              enable: false
            """);
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        foreach (var argument in new[] { "-d", root, "-f", config }) start.ArgumentList.Add(argument);
        var process = Process.Start(start) ?? throw new InvalidOperationException("Unable to launch isolated Mihomo.");
        try
        {
            // Use a separate client because the production controller configures its base address.
            using var probe = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            var controller = CreateController(port, probe);
            using var budget = new CancellationTokenSource(Budget);
            while (!process.HasExited)
            {
                if ((await controller.IsReachableAsync(budget.Token)).Succeeded) return process;
                await Task.Delay(50, budget.Token);
            }
            throw new InvalidOperationException($"Isolated Mihomo exited with {process.ExitCode}.");
        }
        catch
        {
            await DockerProcessRecoveryChecks.StopWorkerAsync(process);
            process.Dispose();
            throw;
        }
    }

    private sealed class RecoveryAttemptLog : ILogger<ProxyRecoveryHostedService>
    {
        internal readonly TaskCompletionSource Unreadable = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (level != LogLevel.Warning) return;
            var message = formatter(state, exception);
            if (message.StartsWith("Proxy TUN recovery evaluation requires operator attention:", StringComparison.Ordinal))
                Pending.TrySetResult();
            if (message == "Proxy TUN recovery state could not be verified; recovery remains pending.")
                Unreadable.TrySetResult();
        }
    }

    private sealed class ControllerRequestCounter() : DelegatingHandler(new SocketsHttpHandler { UseProxy = false })
    {
        internal int Reloads;
        internal int DroppedResponses;
        internal bool DropNextReloadResponse;
        internal TaskCompletionSource? HoldNextReloadResponse;
        internal Task? DeliverHeldResponse;
        internal bool BlockNextReload;
        internal int BlockedReloads;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Put && BlockNextReload)
            {
                BlockNextReload = false;
                Interlocked.Increment(ref BlockedReloads);
                throw new HttpRequestException("Isolated fixture interrupted the connection before forwarding the reload.");
            }
            if (request.Method == HttpMethod.Put) Interlocked.Increment(ref Reloads);
            var response = await base.SendAsync(request, cancellationToken);
            if (request.Method == HttpMethod.Put && response.IsSuccessStatusCode && HoldNextReloadResponse is { } dispatched)
            {
                HoldNextReloadResponse = null;
                if (DeliverHeldResponse is { } deliver)
                {
                    DeliverHeldResponse = null;
                    dispatched.SetResult();
                    try { await deliver.WaitAsync(cancellationToken); }
                    catch { response.Dispose(); throw; }
                    return response;
                }
                using (response)
                {
                    dispatched.SetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
            }
            if (request.Method == HttpMethod.Put && DropNextReloadResponse && response.IsSuccessStatusCode)
            {
                DropNextReloadResponse = false;
                Interlocked.Increment(ref DroppedResponses);
                response.Dispose();
                throw new HttpRequestException("Isolated fixture dropped the real reload response.");
            }
            return response;
        }
    }

    private sealed class NamespaceSettings : IProxySettingsReader
    {
        public Task<ProxySettingsDto> GetAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ProxySettingsDto(false, false, false, false, false, "error", 0,
                Tun: ProxyTunSettingsDto.Default with { DeviceName = Device, AutoRoute = true, AutoDetectInterface = false }));
    }

    private static async Task RequirePrivateNamespaceAsync(string originalNamespace)
    {
        if (!OperatingSystem.IsLinux() || !System.Text.RegularExpressions.Regex.IsMatch(originalNamespace, @"^net:\[\d+\]$"))
            throw new ArgumentException("Expected the host Linux network namespace identity.");
        var (code, current) = await RunToolAsync("/usr/bin/readlink", "/proc/self/ns/net");
        if (code != 0 || current.Trim() == originalNamespace || !System.Text.RegularExpressions.Regex.IsMatch(current.Trim(), @"^net:\[\d+\]$"))
            throw new InvalidOperationException("TUN live checks require a distinct private network namespace.");
    }

    private static Task AddDefaultRouteAsync() => RunIpAsync("route", "add", "default", "via", "192.0.2.1", "dev", "rk-egress");

    private static async Task<bool> DeviceExistsAsync() =>
        (await RunToolAsync("/usr/sbin/ip", "link", "show", "dev", Device)).Code == 0;

    private static async Task<string> ReadRulesAsync() =>
        await RunIpAsync("-4", "rule", "show") + await RunIpAsync("-6", "rule", "show");

    private static async Task<string> RunIpAsync(params string[] args)
    {
        var (code, output) = await RunToolAsync("/usr/sbin/ip", args);
        if (code != 0) throw new InvalidOperationException($"Isolated ip {string.Join(' ', args)} failed: {output}");
        return output;
    }

    private static async Task<(int Code, string Output)> RunToolAsync(string executable, params string[] args)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in args) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Unable to launch namespace tool.");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(Budget);
            return (process.ExitCode, await output + await errors);
        }
        finally { await DockerProcessRecoveryChecks.StopWorkerAsync(process); }
    }

    private sealed class NamespaceTunRuntime(bool pauseAfterCreate = false, IProxyTunRuntimeController? inner = null) : IProxyTunRuntimeController
    {
        internal int Removals;
        internal Guid LastOperationId;

        public async Task<string?> SetEnabledAsync(Guid operationId, ProxyManagementRouteSnapshot snapshot, bool enabled,
            Func<CancellationToken, Task>? beforeActivation, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastOperationId = operationId;
            if (inner is not null)
            {
                var existed = await DeviceExistsAsync();
                var problem = await inner.SetEnabledAsync(operationId, snapshot, enabled, beforeActivation, cancellationToken);
                if (problem is not null) return problem;
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                budget.CancelAfter(Budget);
                while (await DeviceExistsAsync() != enabled) await Task.Delay(50, budget.Token);
                if (!enabled && existed) Removals++;
            }
            else if (enabled)
            {
                await beforeActivation!(cancellationToken);
                await RunIpAsync("tuntap", "add", "dev", Device, "mode", "tun");
                await RunIpAsync("link", "set", Device, "up");
            }
            else if (await DeviceExistsAsync())
            {
                await RunIpAsync("tuntap", "del", "dev", Device, "mode", "tun");
                Removals++;
            }
            if (enabled && pauseAfterCreate)
            {
                Console.WriteLine("TUN_ACTIVE");
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            return null;
        }

        public async Task<ProxyTunRuntimeObservation> IsEnabledAsync(CancellationToken cancellationToken) =>
            inner is null ? new(true, await DeviceExistsAsync()) : await inner.IsEnabledAsync(cancellationToken);
    }
}

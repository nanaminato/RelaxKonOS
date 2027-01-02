using System.Diagnostics;
using System.Security.Cryptography;
using RelaxKonOS.Server.Observations;

// Only run from run-frpc-external-linux.ps1 with the pinned binaries on isolated loopback.
internal static class FrpcExternalLiveChecks
{
    private const string ClientSha = "F79FFF8DE3089EC711FF8BDD4B73E00DFE491A1C3D754983C8B0F8D58C21B068";
    private const string ServerSha = "B95DEE2BF29A021C562565CDF2116376B9FA7590361BD36EF57041A04D0E6654";
    private const int Control = 17385, Remote = 17386;

    internal static async Task RunAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var ct = timeout.Token;
        var client = Path.GetFullPath("frpc");
        var server = Path.GetFullPath("frps");
        foreach (var (path, digest) in new[] { (client, ClientSha), (server, ServerSha) })
        {
            await using var file = File.OpenRead(path);
            TestAssert.Assert(Convert.ToHexString(await SHA256.HashDataAsync(file, ct)) == digest, "Unexpected FRP executable.");
        }
        var root = Directory.CreateTempSubdirectory();
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var config = Path.Combine(root.FullName, "frps.toml");
        await File.WriteAllTextAsync(config, $$"""
            bindAddr = "127.0.0.1"
            bindPort = {{Control}}
            proxyBindAddr = "127.0.0.1"
            auth.method = "token"
            auth.token = "{{token}}"
            allowPorts = [{ single = {{Remote}} }]
            log.level = "error"
            """, ct);
        using var frps = Process.Start(new ProcessStartInfo(server)
        {
            UseShellExecute = false, ArgumentList = { "-c", config },
            RedirectStandardOutput = true, RedirectStandardError = true
        }) ?? throw new Exception("FRPS launch failed");
        try
        {
            await WaitForPortAsync(Control, true, ct);
            using var origin = new TcpListener(IPAddress.Loopback, 0);
            origin.Start();
            var port = ((IPEndPoint)origin.LocalEndpoint).Port;
            await ExerciseAsync(root.FullName, client, port, token, origin, ct);
            TestAssert.Assert(!frps.HasExited, "Stopping a client terminated the independent server.");
            Console.WriteLine("PASS independent loopback frps remained alive after provider shutdown.");
        }
        finally
        {
            if (!frps.HasExited) frps.Kill(entireProcessTree: true);
            await frps.WaitForExitAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(true);
        }
    }

    private static async Task ExerciseAsync(string root, string client, int port, string token, TcpListener origin, CancellationToken ct)
    {
        using var execution = new CollectibleTunnelExecution();
        var env = new TestHostEnvironment(root);
        var operations = new ManagedRuntimeOperations(new CapturingPrivilegedTransport());
        var options = Options.Create(new FrpRuntimeOptions { ObservedChildPath = client, ObservedChildSha256 = ClientSha });
        var runtime = new FrpRuntimeManager(env, new FixtureHttpClientFactory([]), options, operations, new TestRuntimeDownloadProxyProvider());
        var actor = new ObservationScope("host", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "tunnels", ObservationPolicy.Tunnels, null);
        var user = actor.SubjectId.ToString("D");
        var services = new ServiceCollection();
        services.AddDbContext<RelaxKonOsDbContext>(o => o.UseSqlite($"Data Source={Path.Combine(root, "draft.db")}"));
        services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(root, "keys")));
        services.AddScoped<DataProtectionSecretStore>();
        services.AddScoped<ITunnelAudit, TunnelAudit>();
        await using var container = services.BuildServiceProvider();
        await using var scope = container.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>();
        await db.Database.EnsureCreatedAsync(ct);
        var drafts = new TunnelService(db, scope.ServiceProvider.GetRequiredService<DataProtectionSecretStore>(),
            new TunnelAudit(db), execution.Module);
        static Task<bool> Write() => Task.FromResult(true);
        static Task<bool> External(TunnelRuntimeMode mode) => Task.FromResult(mode == TunnelRuntimeMode.External);
        var profile = await drafts.UpsertProfileAsync(null, new("edge", "127.0.0.1", Control, TunnelAuthKind.Token,
            TunnelTlsMode.Default, TunnelRuntimeMode.External, client), user, Write, ct);
        await drafts.SetProfileTokenAsync(profile.Id, new(token, profile.Revision), user, Write, ct);
        await drafts.UpsertTunnelAsync(null, new(profile.Id, "loopback", TunnelProtocol.Tcp, "127.0.0.1",
            port, Remote, null, true, false, false), user, Write, ct);
        var store = new FrpcAccessStore(db, TimeProvider.System);
        await store.ProvisionAsync(ct);
        var target = new FrpcTarget(FrpcOwner.ServerChild, profile.Id.ToString("N"));
        var generation = await store.AssignAsync(actor, new(actor, target, FrpcAccess.Read, DateTimeOffset.UtcNow.AddMinutes(5)),
            (_, _, _) => Write(), ct) ?? throw new Exception("Grant denied");
        var provider = new FrpTunnelProvider(container.GetRequiredService<IServiceScopeFactory>(), env, runtime,
            operations, () => execution.Module, options);
        var observer = new FrpcObserver(provider.ChildSource());
        Task<FrpcObservation?> Read(string? reference = null) => observer.ReadAsync(actor, target, store.AuthorizeAsync, reference, ct);
        try
        {
            var applied = await provider.ApplyAsync(profile.Id, user, External, ct);
            TestAssert.Assert(applied.Succeeded, $"FRPC apply failed {applied.ProblemCode}");
            await TrafficAsync(origin, ct);
            var state = (await provider.ListAsync(user, ct)).Single();
            TestAssert.Assert(state.State == TunnelConnectionState.Connected, $"FRPC traffic passed but state was {state.State}");
            var initial = await Read();
            if (initial?.Configuration is not { TokenDeclared: true, Proxies: [var proxy] } parsed ||
                parsed.ServerPort != Control || proxy.LocalPort != port || proxy.RemotePort != Remote ||
                !initial.Instance.StopsWithServer) throw new Exception("Invalid native observation");
            var reference = initial.Instance.InstanceRef;
            TestAssert.Assert((await Read(reference))?.Instance == initial.Instance, "Unstable native reference.");
            TestAssert.Assert((await provider.GetLogsAsync(profile.Id, user, ct))?.All(l => !l.Message.Contains(token)) == true,
                "Token appeared in runtime logs.");
            Console.WriteLine("PASS pinned external frpc with encrypted draft token, connected state, native projection and stable reference.");
            TestAssert.Assert(await store.RevokeAsync(actor, actor, target, generation, (_, _, _, _) => Write(), ct)
                && await Read(reference) == null, "Revoked observation remained visible.");
            await TrafficAsync(origin, ct);
            Console.WriteLine("PASS observation revoked while traffic continued.");
            TestAssert.Assert((await provider.StopAsync(profile.Id, user, External, ct)).Succeeded, "Stop failed");
            await WaitForPortAsync(Remote, false, ct);
            TestAssert.Assert((await provider.ListAsync(user, ct)).Single().State == TunnelConnectionState.Disconnected,
                "Stopped tunnel still shown connected.");
            TestAssert.Assert((await provider.ApplyAsync(profile.Id, user, External, ct)).Succeeded, "Reapply failed");
            await TrafficAsync(origin, ct);
            TestAssert.Assert(await store.AssignAsync(actor, new(actor, target, FrpcAccess.Read, DateTimeOffset.UtcNow.AddMinutes(5)),
                (_, _, _) => Write(), ct) != null && await Read(reference) == null && await Read() != null,
                "Replaced child accepted prior reference.");
            Console.WriteLine("PASS explicit stop closed port, reapply restored traffic and rejected prior reference.");
        }
        finally { await provider.StopAsync(CancellationToken.None); }
        await WaitForPortAsync(Remote, false, ct);
        TestAssert.Assert(await Read() == null, "Shutdown left an observable child.");

        // Rebuild all scoped storage and Data Protection services. The native file still
        // exists, but is not a source of credentials for a new application request.
        foreach (var recover in new[] { false, true })
        {
            var restartedServices = new ServiceCollection();
            restartedServices.AddDbContext<RelaxKonOsDbContext>(o => o.UseSqlite($"Data Source={Path.Combine(root, "draft.db")}"));
            restartedServices.AddDataProtection().PersistKeysToFileSystem(
                new DirectoryInfo(Path.Combine(root, recover ? "keys" : "unrelated")));
            restartedServices.AddScoped<DataProtectionSecretStore>();
            restartedServices.AddScoped<ITunnelAudit, TunnelAudit>();
            await using var restarted = restartedServices.BuildServiceProvider();
            var fresh = new FrpTunnelProvider(restarted.GetRequiredService<IServiceScopeFactory>(), env, runtime,
                operations, () => execution.Module, options);
            try
            {
                var result = await fresh.ApplyAsync(profile.Id, user, External, ct);
                if (!recover)
                {
                    TestAssert.Assert(!result.Succeeded && result.ProblemCode == "tunnel.secret_unavailable",
                        "Unrelated key ring accepted the protected token.");
                    await WaitForPortAsync(Remote, false, ct);
                    Console.WriteLine("PASS unrelated key ring blocked FRPC launch despite retained native file.");
                }
                else
                {
                    TestAssert.Assert(result.Succeeded, "Restored key ring could not reopen the FRPC draft.");
                    await TrafficAsync(origin, ct);
                    Console.WriteLine("PASS fresh provider reopened encrypted FRPC draft with original keys and restored traffic.");
                }
            }
            finally { await fresh.StopAsync(CancellationToken.None); }
            await WaitForPortAsync(Remote, false, ct);
        }
    }

    private static async Task WaitForPortAsync(int port, bool open, CancellationToken ct)
    {
        while (true)
        {
            using var probe = new TcpClient();
            try { await probe.ConnectAsync(IPAddress.Loopback, port, ct); }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused) { }
            if (probe.Connected == open) return;
            await Task.Delay(50, ct);
        }
    }

    private static async Task TrafficAsync(TcpListener origin, CancellationToken ct)
    {
        using var forwarded = new TcpClient();
        while (true)
        {
            try { await forwarded.ConnectAsync(IPAddress.Loopback, Remote, ct); break; }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused) { await Task.Delay(50, ct); }
        }
        using var local = await origin.AcceptTcpClientAsync(ct);
        foreach (var (a, b) in new[] { (forwarded, local), (local, forwarded) })
        {
            var challenge = RandomNumberGenerator.GetBytes(64);
            var received = new byte[challenge.Length];
            await a.GetStream().WriteAsync(challenge, ct);
            await b.GetStream().ReadExactlyAsync(received, ct);
            TestAssert.Assert(challenge.SequenceEqual(received), "Tunnel payload mismatch.");
        }
        Console.WriteLine("PASS bidirectional random payload through real frpc and frps.");
    }
}

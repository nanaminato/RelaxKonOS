internal static class ManagedFrpsChecks
{
    internal static async Task VerifyConfigurationValuesAsync(string root)
    {
        var services = new ServiceCollection();
        services.AddDbContext<RelaxKonOsDbContext>(options => options.UseSqlite($"Data Source={Path.Combine(root, "values-audit.db")}"));
        services.AddScoped<ITunnelAudit, TunnelAudit>();
        await using var container = services.BuildServiceProvider();
        await using (var scope = container.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>().Database.EnsureCreatedAsync();
        var protection = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root, "values-keys")));
        var environment = new TestHostEnvironment(root);
        var runtime = new FixtureRuntime(Path.Combine(root, "unused-frps"));
        var windows = new ManagedRuntimeOperations(new CapturingPrivilegedTransport());
        using var server = new ManagedFrpsService(environment, protection, runtime, container.GetRequiredService<IServiceScopeFactory>(), windows);
        var request = new UpdateManagedFrpsConfigurationRequest(true, "127.0.0.1", 7000, [new(6000, 6010)], null, null, true,
            "saved-token", true, "127.0.0.1", 7500, "admin", "saved-dashboard-password", 0);
        var saved = await server.UpdateAsync(request, "actor", () => Task.FromResult(true), default);
        TestAssert.Assert(saved.Token == request.Token && saved.DashboardPassword == request.DashboardPassword, "Save omitted configured credentials.");
        foreach (var text in new[] { request.ToString(), saved.ToString() })
            TestAssert.Assert(!text.Contains("saved-token") && !text.Contains("saved-dashboard-password"),
                "FRPS diagnostics included credentials.");
        var directory = Path.Combine(root, "data", "runtimes", "frp", "frps");
        var before = await File.ReadAllBytesAsync(Path.Combine(directory, "config.json"));
        try
        {
            await server.UpdateAsync(request with { ExpectedRevision = 1, Token = "denied" }, "actor", () => Task.FromResult(false), default);
            throw new InvalidOperationException("Revoked FRPS configuration committed.");
        }
        catch (TunnelAccessDeniedException) { }
        var after = await File.ReadAllBytesAsync(Path.Combine(directory, "config.json"));
        TestAssert.Assert(before.SequenceEqual(after) &&
            !Directory.EnumerateFiles(directory, "*.tmp").Any(), "Denied FRPS publication changed the file or leaked staging.");
        Console.WriteLine("PASS FRPS revoked publication retained encrypted bytes and removed staging.");
        using (var unavailable = new ManagedFrpsService(environment, new EphemeralDataProtectionProvider(),
            runtime, container.GetRequiredService<IServiceScopeFactory>(), windows))
        {
            var redacted = await unavailable.GetAsync(default);
            TestAssert.Assert(redacted.TokenConfigured && redacted.DashboardPasswordConfigured && redacted.Token == null &&
                redacted.DashboardPassword == null, "Observer needed the unavailable key.");
            foreach (var action in new Func<Task>[]
            {
                () => unavailable.GetForEditingAsync("actor", default),
                () => unavailable.UpdateAsync(request with { ExpectedRevision = 1, Token = null }, "actor", () => Task.FromResult(true), default),
                () => unavailable.UpdateAsync(request with { ExpectedRevision = 1, DashboardPassword = null }, "actor", () => Task.FromResult(true), default)
            })
            {
                try { await action(); throw new Exception("Unreadable FRPS secret accepted."); }
                catch (SecretValidationException ex) when (ex.ProblemCode == "tunnel.secret_unavailable") { }
            }
        }
        var unchanged = await File.ReadAllBytesAsync(Path.Combine(directory, "config.json"));
        TestAssert.Assert(before.SequenceEqual(unchanged), "Failed FRPS key recovery modified protected data.");
        using (var restored = new ManagedFrpsService(environment,
            DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root, "values-keys"))),
            runtime, container.GetRequiredService<IServiceScopeFactory>(), windows))
        {
            var recovered = await restored.GetForEditingAsync("actor", default);
            TestAssert.Assert(recovered.Token == saved.Token && recovered.DashboardPassword == saved.DashboardPassword &&
                recovered.Revision == 1, "Reopening FRPS with original key failed.");
        }
        Console.WriteLine("PASS FRPS wrong key refused both partial edits, retained bytes and recovered credentials with original key ring.");
        var observer = await server.GetAsync(default);
        TestAssert.Assert(observer.Token is null && observer.DashboardPassword is null &&
            observer.TokenConfigured && observer.DashboardPasswordConfigured, "Observer received FRPS credentials or lost status.");
        var refreshed = await server.GetAsync(default);
        var editing = await server.GetForEditingAsync("actor", default);
        TestAssert.Assert(refreshed is { Token: null, DashboardPassword: null, TokenConfigured: true, DashboardPasswordConfigured: true }
            && editing.Token == saved.Token && editing.DashboardPassword == saved.DashboardPassword, "Refresh exposed credentials or editor lost them.");
        var retained = await server.UpdateAsync(request with { ExpectedRevision = 1, Token = null, DashboardPassword = null }, "actor", () => Task.FromResult(true), default);
        TestAssert.Assert(retained.Token == saved.Token && retained.DashboardPassword == saved.DashboardPassword, "Blank updates did not retain and return credentials.");
        using var reopened = new ManagedFrpsService(environment, protection, runtime, container.GetRequiredService<IServiceScopeFactory>(), windows);
        var edited = await reopened.UpdateAsync(request with { ExpectedRevision = retained.Revision, Token = null,
            DashboardPassword = null }, "actor", () => Task.FromResult(true), default);
        TestAssert.Assert(saved.State == ManagedFrpsState.Stopped && edited.State == ManagedFrpsState.Unknown &&
            edited.Revision == retained.Revision + 1, "Saving after reopen invented runtime state.");
        Console.WriteLine("PASS FRPS reopen and edit preserved unknown service state until native status read.");
        var persisted = await File.ReadAllTextAsync(Path.Combine(root, "data", "runtimes", "frp", "frps", "config.json"));
        TestAssert.Assert(!persisted.Contains("saved-token") && !persisted.Contains("saved-dashboard-password"), "Configuration persisted plaintext credentials.");
    }

    internal static async Task RunAsync(string root)
    {
        Directory.CreateDirectory(root);
        var services = new ServiceCollection();
        services.AddDbContext<RelaxKonOsDbContext>(options => options.UseSqlite($"Data Source={Path.Combine(root, "audit.db")}"));
        services.AddScoped<ITunnelAudit, TunnelAudit>();
        await using var container = services.BuildServiceProvider();
        await using (var scope = container.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>().Database.EnsureCreatedAsync();
        var protector = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root, "keys")));
        var transport = new IndependentManagedRuntimeTransport();
        var runtime = new FixtureRuntime("independent-fixture");
        var operations = new ManagedRuntimeOperations(transport);
        var environment = new TestHostEnvironment(root);
        var request = new UpdateManagedFrpsConfigurationRequest(true, "127.0.0.1", FreePort(), [new(6000, 6010)], null, null, true,
            "private-fixture-token", false, "127.0.0.1", null, null, null, 0);
        var server = new ManagedFrpsService(environment, protector, runtime, container.GetRequiredService<IServiceScopeFactory>(), operations);
        await server.UpdateAsync(request, "actor", () => Task.FromResult(true), default);
        try
        {
            await server.StartAsync("actor", () => Task.FromResult(false), default);
            throw new InvalidOperationException("Revoked FRPS start was accepted.");
        }
        catch (TunnelAccessDeniedException) { }
        TestAssert.Assert((await server.StartAsync("actor", () => Task.FromResult(true), default)).Succeeded, "Independent frps did not start.");
        TestAssert.Assert((await server.GetAsync(default)).AppliedRevision == 1, "Independent service did not persist applied revision.");
        await server.UpdateAsync(request with { ExpectedRevision = 1, Token = null, ForceTls = false }, "actor", () => Task.FromResult(true), default);
        TestAssert.Assert((await server.GetAsync(default)).AppliedRevision == 1, "Saving a configuration falsely applied it.");
        var unchanged = await server.StartAsync("actor", () => Task.FromResult(true), default);
        TestAssert.Assert(!unchanged.Succeeded && unchanged.ProblemCode == "tunnel.frps_restart_required", "Running service silently accepted another revision.");
        server.Dispose();
        TestAssert.Assert(transport.FrpsState.Running, "Disposing Server stopped the independent component.");
        using var reopened = new ManagedFrpsService(environment, protector, runtime, container.GetRequiredService<IServiceScopeFactory>(), operations);
        var restored = await reopened.GetAsync(default);
        TestAssert.Assert(restored.State == ManagedFrpsState.Running && restored.Revision == 2 && restored.AppliedRevision == 1,
            "Reopened Server lost the running service or its applied revision.");
        TestAssert.Assert((await reopened.GetForEditingAsync("actor", default)).Token == request.Token, "Reopened Server lost saved credentials.");
        try
        {
            await reopened.StopAsync("actor", () => Task.FromResult(false), default);
            throw new InvalidOperationException("Revoked FRPS stop was accepted.");
        }
        catch (TunnelAccessDeniedException) { }
        TestAssert.Assert((await reopened.GetAsync(default)).AppliedRevision == 1, "Revoked stop disturbed FRPS.");
        Console.WriteLine("PASS FRPS denied start and stop on independent runtime fixture.");
        var stopped = await reopened.StopAsync("actor", () => Task.FromResult(true), default);
        TestAssert.Assert(stopped.Succeeded && !transport.FrpsState.Running && (await reopened.GetAsync(default)).AppliedRevision is null,
            "Explicit stop failed to stop the independent service.");
        TestAssert.Assert((await reopened.StartAsync("actor", () => Task.FromResult(true), default)).Succeeded && (await reopened.GetAsync(default)).AppliedRevision == 2,
            "Reapplication did not commit the saved revision.");
        await reopened.StopAsync("actor", () => Task.FromResult(true), default);
        using (var occupied = new TcpListener(IPAddress.Loopback, request.BindPort))
        {
            occupied.Start();
            TestAssert.Assert(!(await reopened.StartAsync("actor", () => Task.FromResult(true), default)).Succeeded, "Occupied bind port was accepted.");
        }
        var persisted = await File.ReadAllTextAsync(Path.Combine(root, "data", "runtimes", "frp", "frps", "config.json"));
        TestAssert.Assert(!persisted.Contains(request.Token!), "FRPS credentials were persisted in plaintext.");
        await using var auditScope = container.CreateAsyncScope();
        var audit = await auditScope.ServiceProvider.GetRequiredService<ITunnelAudit>().ListFrpsAsync(default);
        TestAssert.Assert(audit.Any(x => x.Action == "frps.token.read") && !JsonSerializer.Serialize(audit).Contains(request.Token!),
            "FRPS secret audit was missing or exposed credentials.");
    }
    private static int FreePort() { using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); return ((IPEndPoint)listener.LocalEndpoint).Port; }
    internal sealed class FixtureRuntime(string path) : IRuntimeManager
    {
        public Task<TunnelRuntimeDto> GetManagedFrpsStatusAsync(CancellationToken ct) => Task.FromResult(new TunnelRuntimeDto("frp", TunnelRuntimeMode.Managed, TunnelRuntimeState.Available, "fixture", path));
        public Task<TunnelRuntimeDto> GetManagedFrpcStatusAsync(CancellationToken ct) => GetManagedFrpsStatusAsync(ct);
        public Task<TunnelRuntimeDto> DetectExternalFrpcAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task<TunnelRuntimeDownloadDto?> GetManagedFrpcDownloadAsync(string version, CancellationToken ct) => throw new NotSupportedException();
        public Task<TunnelOperationResultDto> InstallManagedFrpcAsync(string version, IInstallationProgress progress, CancellationToken ct) => throw new NotSupportedException();
        public Task<TunnelOperationResultDto> InstallManagedFrpcFromArchiveAsync(string version, Stream archive, long length, IInstallationProgress progress, CancellationToken ct) => throw new NotSupportedException();
        public Task<TunnelOperationResultDto> UninstallManagedFrpcAsync(bool includeDetachedServices, CancellationToken ct) => throw new NotSupportedException();
        public Task<TunnelOperationResultDto> RollbackManagedFrpcAsync(CancellationToken ct) => throw new NotSupportedException();
    }
}

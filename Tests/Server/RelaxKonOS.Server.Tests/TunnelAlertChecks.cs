using Microsoft.AspNetCore.Builder;
using RelaxKonOS.Protocol.EventAlerts;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Startup.Modules;

internal static class TunnelAlertChecks
{
    // Projection starts after the event writer has been acquired and its checkpoint updated.
    private sealed class DuringProjection(IObservabilitySanitizer inner) : IObservabilitySanitizer
    {
        internal Action? Once;
        public string ToReference(string? value)
        {
            var action = Once;
            Once = null;
            action?.Invoke();
            return inner.ToReference(value);
        }

        public string SanitizeSummary(string? value, int maximumLength) => inner.SanitizeSummary(value, maximumLength);
        public SanitizedException SanitizeException(Exception exception) => inner.SanitizeException(exception);
    }

    private sealed class BindingClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        internal bool ExpireAfterRead;
        public override DateTimeOffset GetUtcNow()
        {
            var current = Now;
            if (ExpireAfterRead)
            {
                ExpireAfterRead = false;
                Now = Now.AddMinutes(5);
            }
            return current;
        }
    }

    private sealed class BindingDelay(BindingClock clock) : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        internal bool ExpireOnRead;
        internal Action? DuringLookup;
        internal bool ExpireBeforeDispatch;

        public override ValueTask<System.Data.Common.DbDataReader> ReaderExecutedAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandExecutedEventData eventData,
            System.Data.Common.DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (DuringLookup is { } lookup)
            {
                DuringLookup = null;
                lookup();
            }
            if (ExpireBeforeDispatch && command.CommandText.Contains("FROM frpc_bindings", StringComparison.Ordinal))
            {
                ExpireBeforeDispatch = false;
                clock.ExpireAfterRead = true;
            }
            if (ExpireOnRead && command.CommandText.Contains("FROM frpc_bindings", StringComparison.Ordinal))
            {
                ExpireOnRead = false;
                clock.Now = clock.Now.AddMinutes(5);
            }
            return ValueTask.FromResult(result);
        }
    }

    private sealed class Status(Guid profile) : IPrivilegedOperationTransport
    {
        internal ManagedProcessSnapshot? Snapshot;
        internal Func<Task>? DuringRead;
        internal int Calls;

        public async Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken ct = default)
        {
            TestAssert.Assert(request.ManagedRuntime == new ManagedRuntimeRequest(ManagedRuntime.Frpc,
                ManagedRuntimeAction.Status, ProfileId: profile), "Tunnel monitoring can only query one profile.");
            Calls++;
            if (DuringRead != null) await DuringRead();
            return new(Snapshot != null, ComponentProcess: Snapshot);
        }
    }

    private static void CheckWindowsSettings(string root)
    {
        var data = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Server:Mode"] = "system",
            ["PrivilegedHelper:UserExecutionBackend"] = "disabled",
            ["Observability:InstanceId"] = Guid.NewGuid().ToString(),
            ["Storage:Provider"] = "sqlite",
            ["Storage:DatabasePath"] = Path.Combine(data, "relaxkonos.db")
        }).Build();
        bool Valid() => WindowsTunnelWatchService.ValidConfiguration(root, config);
        TestAssert.Assert(Valid(), "Unconfigured standby should be idle.");
        config["EventAlerts:TunnelServiceId"] = Guid.NewGuid().ToString();
        TestAssert.Assert(!Valid(), "Missing definition allowed.");
        config["EventAlerts:TunnelDefinitionId"] = Guid.NewGuid().ToString();
        TestAssert.Assert(!Valid(), "Missing private channel allowed.");
        config["PrivilegedHelper:SharedSecret"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(48));
        config["PrivilegedHelper:PipeName"] = "relaxkonos-privileged-helper-tunnel-watch";
        TestAssert.Assert(Valid(), "Configured standby rejected.");
        foreach (var (key, value) in new Dictionary<string, string>
        {
            ["PrivilegedHelper:PipeName"] = "relaxkonos-privileged-helper",
            ["PrivilegedHelper:SharedSecret"] = "AA==",
            ["PrivilegedHelper:UserExecutionBackend"] = "helper",
            ["Server:Mode"] = "user",
            ["EventAlerts:TunnelSampleSeconds"] = "4",
            ["EventAlerts:TunnelServiceId"] = Guid.Empty.ToString(),
            ["EventAlerts:DatabasePath"] = "data/other.db",
            ["Storage:DatabasePath"] = Path.Combine(root, "other.db"),
            ["Jwt:Secret"] = "unnecessary"
        })
        {
            var previous = config[key];
            config[key] = value;
            TestAssert.Assert(!Valid(), "Unsafe Windows standby setting admitted: " + key);
            config[key] = previous;
        }
        Console.WriteLine("PASS Windows tunnel standby rejects interactive startup, foreign storage and elevated channels.");
    }

    internal static async Task RunAsync(string root, ObservabilitySanitizer sanitizer)
    {
        if (OperatingSystem.IsWindows())
        {
            TestAssert.Assert(await TunnelWatchHost.RunAsync() == 64,
                "Interactive caller became the tunnel service.");
            CheckWindowsSettings(Directory.CreateDirectory(Path.Combine(root, "windows-watch")).FullName);
        }
        var id = Guid.NewGuid();
        var profile = new TunnelServerProfile { Id = Guid.NewGuid(), UserId = "private-owner", Name = "private-name",
            RuntimeMode = TunnelRuntimeMode.Managed, Revision = 1, AuthKind = TunnelAuthKind.Token };
        var tunnel = new TunnelDefinition { Id = id, UserId = profile.UserId, Name = "private-tunnel",
            ServerProfileId = profile.Id, Enabled = true, Revision = 1 };
        var token = new TunnelSecret { Id = Guid.NewGuid(), ServerProfileId = profile.Id, ProtectedValue = "private-value" };
        var options = new EventAlertsOptions { DatabasePath = "tunnel-alerts.db" };
        bool Registered(string storage)
        {
            var builder = WebApplication.CreateBuilder();
            builder.Services.AddSingleton(options);
            builder.Services.AddSingleton<IServerModeResolver>(new FrpcIpcChecks());
            new TunnelsModule().ConfigureServices(builder, ServerModuleContext.Create(builder.Configuration,
                builder.Environment, storage));
            return builder.Services.Any(d => d.ImplementationType == typeof(TunnelAvailabilityMonitor));
        }
        TestAssert.Assert(!Registered("sqlite"), "Unconfigured tunnel monitor was enabled.");
        options.TunnelDefinitionId = id;
        try { options.Validate(); throw new Exception("Missing service accepted."); }
        catch (InvalidOperationException) { }
        options.TunnelServiceId = profile.Id;
        options.Validate();
        TestAssert.Assert(Registered("sqlite") && !Registered("memory"), "Incorrect tunnel monitoring registration.");
        options.Enabled = false;
        TestAssert.Assert(!Registered("sqlite"), "Disabled event center still sampled tunnels.");
        options.Enabled = true;
        var projection = new DuringProjection(sanitizer);
        var store = new EventAlertStore(new TestHostEnvironment(root), options, projection);
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var clock = new BindingClock();
        var delay = new BindingDelay(clock);
        await using var services = new ServiceCollection().AddSingleton<TimeProvider>(clock)
            .AddScoped<FrpcAccessStore>().AddDbContext<RelaxKonOsDbContext>(
            o => o.UseSqlite(connection).AddInterceptors(delay)).BuildServiceProvider();
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>();
        await db.Database.EnsureCreatedAsync();
        db.AddRange(profile, tunnel, token);
        await db.SaveChangesAsync();
        var transport = new Status(profile.Id);
        TunnelAvailabilityMonitor Monitor() => new(options, store, services.GetRequiredService<IServiceScopeFactory>(),
            new ManagedRuntimeOperations(transport), NullLogger<TunnelAvailabilityMonitor>.Instance, clock);
        var monitor = Monitor();
        var up = new ManagedProcessSnapshot(true, FrpcLoginState.Connected, DateTimeOffset.UtcNow, [],
            FrpcAppliedState.Fingerprint(profile, [tunnel], token.ProtectedValue));
        var down = up with { Login = FrpcLoginState.ConnectionFailed };
        async Task Sample(ManagedProcessSnapshot? snapshot, int count)
        {
            transport.Snapshot = snapshot;
            for (var i = 0; i < count; i++) await monitor.SampleAsync(default);
        }
        async Task Check(int events)
        {
            var history = (await store.ListEventsAsync(10, null, "tunnel.disconnected", null, null, default)).Items;
            var rows = (await store.ListAlertsAsync(10, null, null, null, default)).Items;
            var json = System.Text.Json.JsonSerializer.Serialize(new { history, rows });
            TestAssert.Assert(history.Count == events && !json.Contains("private-") &&
                !json.Contains(up.AppliedIdentity!) && (events == 0 ? rows.Count == 0 :
                    rows.Single().OccurrenceCount == 1 && rows.Single().Status ==
                        (events == 1 ? OperationalAlertStatus.Open : OperationalAlertStatus.Resolved)),
                "Unexpected tunnel projection or leaked metadata.");
        }
        await Sample(down, 4);
        await Sample(up, 2);
        await Sample(down, 2);
        await Sample(null, 1);
        await Sample(down, 2);
        await Sample(down with { StartedAt = up.StartedAt!.Value.AddSeconds(1) }, 2);
        await Check(0);

        if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows())
        {
            // The last failure is in flight when a new Core takes ownership.
            // Launch real module stores at identical revisions while the Helper is pending.
            var host = Directory.CreateDirectory(Path.Combine(root, "tunnel-host")).FullName;
            var config = new ConfigurationBuilder().Build();
            using var generations = new OfflineGeneration();
            var ownership = new TunnelWatchHost.Ownership(new TestHostEnvironment(host), config, generations);
            monitor = new(options, store, services.GetRequiredService<IServiceScopeFactory>(),
                new ManagedRuntimeOperations(transport), NullLogger<TunnelAvailabilityMonitor>.Instance, clock, ownership);
            using (var live = new ModuleManagementStore(config, host))
            {
                var before = transport.Calls;
                await Sample(down, 1);
                TestAssert.Assert(transport.Calls == before, "Standby sampled during Core ownership.");
            }
            // A Core can start and stop entirely while SQLite is returning a target.
            var beforeLookup = transport.Calls;
            delay.DuringLookup = () => { using var restarted = new ModuleManagementStore(config, host); };
            await Sample(down, 1);
            TestAssert.Assert(delay.DuringLookup == null && transport.Calls == beforeLookup,
                "Standby dispatched a stale FRPC status request after Core restarted during target lookup.");
            ModuleManagementStore? running = null;
            try
            {
                delay.DuringLookup = () => running = new ModuleManagementStore(config, host);
                await Sample(down, 1);
                TestAssert.Assert(running != null && transport.Calls == beforeLookup,
                    "Standby queried Helper after Core acquired ownership during target lookup.");
            }
            finally { running?.Dispose(); }
            Console.WriteLine("PASS FRPC standby skipped Helper when Core took ownership or restarted during target lookup.");
            await Sample(down, 2);
            var state = Path.Combine(host, "data", "module-management", "state.json");
            var original = File.ReadAllBytes(state);
            var switched = false;
            transport.DuringRead = () =>
            {
                using (var first = new ModuleManagementStore(config, host)) { }
                if (OperatingSystem.IsLinux())
                    TestAssert.Assert(Directory.EnumerateFiles("/proc/self/fd").Any(path =>
                        new FileInfo(path).LinkTarget == state + " (deleted)"),
                        "The replaced module state could be recycled during the status request.");
                using var second = new ModuleManagementStore(config, host);
                switched = true;
                return Task.CompletedTask;
            };
            await Sample(down, 1);
            transport.DuringRead = null;
            TestAssert.Assert(switched && original.SequenceEqual(File.ReadAllBytes(state)),
                "Fixture did not restart twice at identical policy.");
            await Sample(down, 2);
            await Check(0);
            await Sample(down, 1);
            await Check(1);
            Console.WriteLine("PASS tunnel standby yields host lock, rejects late status across two Core generations and resets debounce.");
        }
        monitor = Monitor();
        await Sample(down with { Login = FrpcLoginState.AuthenticationFailed }, 4);
        await Check(1);
        monitor = Monitor();
        await Sample(down, 3);
        await Sample(up with { Running = false }, 3);
        await Sample(up with { Login = FrpcLoginState.Unknown }, 2);
        await Sample(up with { AppliedIdentity = "wrong" }, 2);
        await Sample(up, 1);
        transport.DuringRead = async () => { token.ProtectedValue = "private-replaced"; await db.SaveChangesAsync(); };
        await Sample(up, 1);
        transport.DuringRead = null;
        await Sample(up, 2);
        await Check(1);
        var calls = transport.Calls;
        tunnel.Enabled = false;
        await db.SaveChangesAsync();
        await Sample(up, 3);
        TestAssert.Assert(transport.Calls == calls, "Disabled definition queried the Helper.");
        tunnel.Enabled = true;
        tunnel.Revision++;
        await db.SaveChangesAsync();
        var reapplied = up with { AppliedIdentity = FrpcAppliedState.Fingerprint(profile, [tunnel], token.ProtectedValue) };
        await Sample(reapplied, 1);
        await Check(1);
        await Sample(reapplied, 2);
        await Check(2);
        var access = scope.ServiceProvider.GetRequiredService<FrpcAccessStore>();
        await access.ProvisionAsync(default);
        var native = Guid.NewGuid();
        var grant = Guid.NewGuid();
        var owner = OperatingSystem.IsLinux() ? FrpcOwner.LinuxSystemd : FrpcOwner.WindowsComponent;
        var expires = clock.Now.AddMinutes(5).ToUnixTimeSeconds();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO frpc_grants VALUES ({grant},'fixture',{(int)owner},{native.ToString("N")},1,{expires})
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO frpc_bindings VALUES ({Guid.NewGuid()},{grant},'fixture',{profile.Id},{profile.Revision})
            """);
        options.TunnelServiceId = native;
        transport = new Status(native);
        monitor = Monitor();
        delay.ExpireOnRead = true;
        await Sample(reapplied, 1);
        TestAssert.Assert(!delay.ExpireOnRead && transport.Calls == 0, "Binding expired during SQLite lookup still queried Helper.");

        async Task RenewAsync()
        {
            expires = clock.Now.AddMinutes(5).ToUnixTimeSeconds();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE frpc_grants SET Expires={expires} WHERE Generation={grant}");
        }
        await RenewAsync();
        delay.ExpireBeforeDispatch = true;
        await Sample(reapplied, 1);
        TestAssert.Assert(!delay.ExpireBeforeDispatch && !clock.ExpireAfterRead && transport.Calls == 0,
            "Grant expired between target lookup and Helper dispatch.");
        Console.WriteLine("PASS FRPC grant expiring after the SQLite result blocked dispatch.");
        await RenewAsync();
        var failed = down with { AppliedIdentity = reapplied.AppliedIdentity };
        await Sample(failed, 2);
        transport.DuringRead = () => { delay.ExpireOnRead = true; return Task.CompletedTask; };
        await Sample(failed, 1);
        transport.DuringRead = null;
        TestAssert.Assert(!delay.ExpireOnRead && transport.Calls == 3, "Expected expiry during the final binding query.");
        await Check(2);
        await RenewAsync();
        await Sample(failed, 2);
        await Check(2);
        Console.WriteLine("PASS FRPC grant expiry during SQLite lookup prevents Helper dispatch, late alerts and stale failure counts.");
        // Renewal can leave the binding ID and the applied fingerprint unchanged.
        var beforeRenew = transport.Calls;
        transport.DuringRead = async () =>
        {
            clock.Now = clock.Now.AddSeconds(1);
            await RenewAsync();
        };
        await Sample(failed, 1);
        transport.DuringRead = null;
        await Sample(failed, 2);
        TestAssert.Assert(transport.Calls == beforeRenew + 3, "Renewal stopped subsequent FRPC sampling.");
        await Check(2);
        Console.WriteLine("PASS FRPC renewal during Helper read discarded the in-flight status and restarted failure counting.");
        var notifications = 0;
        store.AlertChanged += _ => { notifications++; return Task.CompletedTask; };
        projection.Once = () => clock.Now = DateTimeOffset.FromUnixTimeSeconds(expires);
        await Sample(failed, 1);
        TestAssert.Assert(projection.Once == null && notifications == 0, "Expired binding published a late alert.");
        await Check(2);
        await RenewAsync();
        await Sample(failed, 2);
        projection.Once = () => db.Database.ExecuteSqlInterpolated($"UPDATE frpc_grants SET Rights=0 WHERE Generation={grant}");
        await Sample(failed, 1);
        TestAssert.Assert(projection.Once == null && notifications == 0, "Revoked binding published a late alert.");
        await Check(2);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE frpc_grants SET Rights=1 WHERE Generation={grant}");
        await Sample(failed, 2);
        await Check(2);
        TestAssert.Assert(notifications == 0, "A stale failure contributed to a replacement observation.");
        await using (var checkpoint = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            { DataSource = Path.Combine(root, options.DatabasePath), Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly }.ToString()))
        {
            await checkpoint.OpenAsync();
            using var read = checkpoint.CreateCommand();
            read.CommandText = "SELECT sequence FROM event_source_checkpoints WHERE source_name='tunnel' AND source_instance_id=$id";
            read.Parameters.AddWithValue("$id", id.ToString("N"));
            TestAssert.Assert(await read.ExecuteScalarAsync() is 2L, "Rejected observation advanced the FRPC checkpoint.");
        }
        Console.WriteLine("PASS expired and revoked FRPC grants during projection rolled back checkpoint, events and notifications.");
        // Starting from an empty event file also checks the baseline-only commit.
        store = new EventAlertStore(new TestHostEnvironment(root),
            new EventAlertsOptions { DatabasePath = "tunnel-projection.db" }, projection);
        monitor = Monitor();
        await Sample(reapplied, 2);
        await Sample(failed, 3);
        await Check(1);
        notifications = 0;
        store.AlertChanged += _ => { notifications++; return Task.CompletedTask; };
        projection.Once = () => { tunnel.Enabled = false; db.SaveChanges(); };
        await Sample(reapplied, 2);
        TestAssert.Assert(projection.Once == null && notifications == 0, "Disabled definition resolved an open alert.");
        await Check(1);
        tunnel.Enabled = true;
        await db.SaveChangesAsync();
        await Sample(reapplied, 1);
        await Check(1);
        await Sample(reapplied, 1);
        await Check(2);
        TestAssert.Assert(notifications == 1, "Valid recovery did not publish exactly once.");
        Console.WriteLine("PASS disabled FRPC definition blocked recovery at projection, two fresh successes resolved the original incident.");
        var beforeRevoke = transport.Calls;
        await Sample(reapplied, 2);
        transport.DuringRead = async () =>
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM frpc_grants WHERE Generation={grant}");
        await Sample(down with { AppliedIdentity = reapplied.AppliedIdentity }, 3);
        TestAssert.Assert(transport.Calls == beforeRevoke + 3, "Revoked binding continued polling a native service.");
        await Check(2);
        Console.WriteLine("PASS bound native FRPC service ID and revocation during status read.");
        Console.WriteLine("PASS opt-in FRPC login alerts, grace, applied identity, rotation, planned stop and restart recovery.");
    }
}

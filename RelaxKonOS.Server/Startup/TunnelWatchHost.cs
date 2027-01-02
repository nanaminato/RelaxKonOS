using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.HostMode;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Startup.Modules;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.Tunnels;
using RelaxKonOS.Server.UserExecution;

namespace RelaxKonOS.Server.Startup;

// System standby. Only the configured status read and event projection are registered.
internal static class TunnelWatchHost
{
    internal static async Task<int> RunAsync()
    {
        if (OperatingSystem.IsWindows()) return await WindowsTunnelWatchService.RunAsync();
        if (!OperatingSystem.IsLinux()) return 64;
        var builder = Host.CreateApplicationBuilder();
        var config = builder.Configuration;
        config.AddJsonFile("appsettings.host.json", optional: true, reloadOnChange: false);
        var mode = new ServerModeResolver(config, UserExecutionBackendResolver.Resolve(config, builder.Environment));
        var helper = config.GetSection("PrivilegedHelper").Get<PrivilegedHelperOptions>();
        var storage = config.GetSection("Storage").Get<StorageOptions>() ?? new();
        var options = config.GetSection(EventAlertsOptions.SectionName).Get<EventAlertsOptions>() ?? new();
        options.Validate();
        if (!builder.Environment.IsProduction() || mode.Mode != ServerMode.System ||
            !Directory.Exists("/run/systemd/system") || helper == null || !Path.IsPathFullyQualified(helper.SocketPath) ||
            !Guid.TryParse(config["Observability:InstanceId"], out var id) || id == Guid.Empty) return 64;

        const string directory = "/run/relaxkonos-tunnel-watch";
        const string path = directory + "/owner";
        if (!Directory.Exists(directory) || new DirectoryInfo(directory).LinkTarget != null ||
            new FileInfo(path).LinkTarget != null) return 78;
        FileStream stream;
        try { stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) when (ex.HResult == 11) { return 75; }
        using var owner = stream;
        using var lease = new WatchLease(directory, owner);
        builder.Services.AddSingleton(lease);
        builder.Services.AddHostedService<WatchLease.Monitor>();

        return await RunHostAsync(builder, options, mode, storage, helper, id);
    }

    internal static async Task<int> RunHostAsync(HostApplicationBuilder builder, EventAlertsOptions options,
        ServerModeResolver mode, StorageOptions storage, PrivilegedHelperOptions helper, Guid id)
    {
        // Login observations contain only catalog values. Keep audit credentials out of this host.
        builder.Services.AddSingleton<Observability.IObservabilitySanitizer>(
            new Observability.ObservabilitySanitizer(new() { InstanceId = id.ToString() }));
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<OfflineGeneration>();
        builder.Services.AddStandbyEventStore();
        if (OperatingSystem.IsWindows() && options.Enabled && options.HasDockerProbes && mode.Supports(ServerHostFeature.Docker))
            DockerWatchHost.AddWindowsStandby(builder.Services, id);
        if (OperatingSystem.IsWindows() && options.Enabled && builder.Configuration.GetValue<bool>("GuardianHeartbeat"))
            GuardianWatchHost.AddStandby(builder.Services,
                ProcessGuardian.NamedPipeProcessGuardianService.ResourceIdForPipe("relaxkonos-guardian"),
                ProcessGuardian.WindowsGuardianHeartbeat.ProbeAsync);
        if (options.Enabled && options.TunnelDefinitionId.HasValue &&
            mode.Supports(ServerHostFeature.Tunnels) && mode.Supports(ServerHostFeature.PrivilegedOperations) &&
            StorageOptions.ResolveProvider(storage.Provider) == "sqlite")
        {
            var pathToDb = Path.GetFullPath(storage.DatabasePath, builder.Environment.ContentRootPath);
            var db = new SqliteConnectionStringBuilder
            {
                DataSource = pathToDb, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 1
            };
            builder.Services.AddDbContext<RelaxKonOsDbContext>(o => o.UseSqlite(db.ToString()));
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddScoped<FrpcAccessStore>();
            builder.Services.AddSingleton(helper);
            if (OperatingSystem.IsWindows())
                builder.Services.AddSingleton<IPrivilegedOperationTransport, WindowsNamedPipePrivilegedOperationTransport>();
            else
                builder.Services.AddSingleton<IPrivilegedOperationTransport, UnixSocketPrivilegedOperationTransport>();
            builder.Services.AddSingleton<ManagedRuntimeOperations>();
            builder.Services.AddSingleton<Ownership>();
            builder.Services.AddHostedService<TunnelAvailabilityMonitor>();
        }
        using var host = builder.Build();
        var lost = host.Services.GetService<WatchLease>()?.Lost ?? CancellationToken.None;
        await host.RunAsync(lost);
        return lost.IsCancellationRequested ? 75 : 0;
    }

    internal sealed class Ownership(IHostEnvironment environment, IConfiguration config, OfflineGeneration generations, WatchLease? owner = null)
    {
        internal ModuleManagementStore.OfflineOwnership? Acquire(out object? stamp)
        {
            owner?.Verify();
            stamp = null;
            var root = environment.ContentRootPath;
            var lease = ModuleManagementStore.AcquireOfflineOwnership(root);
            if (lease == null) return null;
            try
            {
                if (!lease.AllowsExecution(config, TunnelsModule.ModuleId))
                {
                    lease.Dispose();
                    return null;
                }
                stamp = OperatingSystem.IsWindows() ? generations.ObserveWindows(root, lease) : generations.Observe(root);
                return lease;
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }
    }
}

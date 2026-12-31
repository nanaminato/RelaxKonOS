using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Tunnels;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace RelaxKonOS.Server.Startup.Modules;

internal class TunnelsModule : IServerModule, IServerModuleDeactivationGuard
{
    internal const string ModuleId = "relaxkonos.tunnels";
    public string Id => ModuleId;
    public IReadOnlyList<string> Capabilities => [ServerCapabilities.Tunnels];
    public IReadOnlyList<string> Requires => [];

    public ValueTask<IReadOnlyList<ServerModuleOrphanedWork>> InspectOrphanedWorkAsync(
        IServiceProvider services, ServerModuleContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (context.StorageProvider == "sqlite")
            {
                var storage = context.Configuration.GetSection("Storage").Get<StorageOptions>() ?? new();
                var path = Path.GetFullPath(storage.DatabasePath, context.ContentRootPath);
                if (!PurgeSafety.FrpcSettled(path, allowMissing: true))
                    return Blocked("FRPC publication evidence is incomplete or a receipt is still pending.");
            }
            return ValueTask.FromResult<IReadOnlyList<ServerModuleOrphanedWork>>([]);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return Blocked($"FRPC publication ledger cannot be inspected ({error.GetType().Name}).");
        }

        ValueTask<IReadOnlyList<ServerModuleOrphanedWork>> Blocked(string reason) =>
            ValueTask.FromResult<IReadOnlyList<ServerModuleOrphanedWork>>([new(Id, reason, RecoveryRequired: true)]);
    }

    private protected virtual CollectibleTunnelExecution LoadExecution() => new();

    public virtual void ConfigureServices(WebApplicationBuilder builder, ServerModuleContext context)
    {
        builder.Services.AddSingleton(_ => LoadExecution());
        builder.Services.AddSingleton(sp => sp.GetRequiredService<CollectibleTunnelExecution>().Module);
        builder.Services.AddSingleton(sp => new FrpcServiceReader(
            sp.GetRequiredService<IPrivilegedOperationTransport>(),
            sp.GetRequiredService<IServerModeResolver>()));
        builder.Services.AddSingleton<IFrpcObservationSource>(sp =>
            ((FrpTunnelProvider)sp.GetRequiredService<ITunnelProvider>()).ChildSource());
        builder.Services.AddSingleton(sp => new FrpcObserver(
            sp.GetRequiredService<IFrpcObservationSource>(),
            sp.GetRequiredService<FrpcServiceReader>(), sp.GetRequiredService<IFrpcPublicationHost>()));
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddScoped<FrpcAccessStore>();
        builder.Services.AddSingleton<IFrpcPublicationHost>(_ =>
            new HostFrpcPublicationHost(Path.Combine(context.Environment.ContentRootPath, "data")));
        builder.Services.AddScoped<FrpcPublicationTransaction>();
        if (context.StorageProvider == "sqlite" && (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) &&
            builder.Services.Any(d => d.ImplementationInstance is EventAlertsOptions { Enabled: true, TunnelDefinitionId: not null, TunnelServiceId: not null }) &&
            builder.Services.Any(d => d.ImplementationInstance is IServerModeResolver mode &&
                mode.Mode == ServerMode.System && mode.Supports(ServerHostFeature.Tunnels) &&
                mode.Supports(ServerHostFeature.PrivilegedOperations)))
            builder.Services.AddHostedService<TunnelAvailabilityMonitor>();
    }

    public virtual void MapEndpoints(IEndpointRouteBuilder endpoints, ServerModuleContext context)
    {
        if (context.StorageProvider == "sqlite")
        {
            endpoints.MapTunnelEndpoints();
            var native = endpoints.MapGroup("").RequireHostFeature(ServerHostFeature.Tunnels);
            native.MapFrpcObservation();
            native.MapTunnelRemovals();
            native.MapFrpcAdministration();
            native.MapFrpcPublication();
        }
    }
}

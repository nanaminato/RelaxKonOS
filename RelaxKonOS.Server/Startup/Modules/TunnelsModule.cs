using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Tunnels;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace RelaxKonOS.Server.Startup.Modules;

internal class TunnelsModule : IServerModule
{
    internal const string ModuleId = "relaxkonos.tunnels";
    public string Id => ModuleId;
    public IReadOnlyList<string> Capabilities => [ServerCapabilities.Tunnels];
    public IReadOnlyList<string> Requires => [];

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
    }

    public virtual void MapEndpoints(IEndpointRouteBuilder endpoints, ServerModuleContext context)
    {
        if (context.StorageProvider == "sqlite")
        {
            endpoints.MapTunnelEndpoints();
            var native = endpoints.MapGroup("").RequireHostFeature(ServerHostFeature.Tunnels);
            native.MapFrpcObservation();
            native.MapFrpcAdministration();
            native.MapFrpcPublication();
        }
    }
}

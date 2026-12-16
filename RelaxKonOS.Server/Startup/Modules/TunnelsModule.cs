using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Tunnels;

namespace RelaxKonOS.Server.Startup.Modules;

internal class TunnelsModule : IServerModule
{
    private sealed class EmptyChildObservationSource : IFrpcObservationSource
    {
        public Task<FrpcSample?> SampleAsync(FrpcTarget target, CancellationToken ct) => Task.FromResult<FrpcSample?>(null);
        public Task<FrpcConfiguration?> ProjectAsync(FrpcSample expected, ReadOnlyMemory<byte> key, CancellationToken ct) =>
            Task.FromResult<FrpcConfiguration?>(null);
    }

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
        builder.Services.AddSingleton(sp => new FrpcObserver(
            new EmptyChildObservationSource(),
            sp.GetRequiredService<FrpcServiceReader>()));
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
            endpoints.MapFrpcObservation();
            endpoints.MapFrpcPublication();
        }
    }
}

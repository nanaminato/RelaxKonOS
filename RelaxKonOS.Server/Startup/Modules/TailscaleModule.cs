using RelaxKonOS.Server.Endpoints;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Server.Tailscale;
using RelaxKonOS.ServerModule.Tailscale.Contracts;

namespace RelaxKonOS.Server.Startup.Modules;

internal class TailscaleModule : IServerModule, IServerModuleResidency
{
    internal const string ModuleId = "relaxkonos.tailscale";
    public string Id => ModuleId;
    public IReadOnlyList<string> Capabilities => [ServerCapabilities.Tailscale];
    public virtual IReadOnlyList<string> Requires => [];
    public virtual IServerModuleRuntimeFactory RuntimeFactory { get; } = new TailscaleModuleRuntimeFactory(static () => new CollectibleTailscaleExecution());
    public virtual void ConfigureServices(WebApplicationBuilder builder, ServerModuleContext context)
    {
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddTailscaleObservation();
        builder.Services.AddSingleton<ITailscaleManager>(services =>
            ModuleServiceProxy<ITailscaleManager>.Create(services.GetRequiredService<ModuleResidencyCoordinator>(), Id));
        builder.Services.AddSingleton<ITailscaleControl>(services =>
            new TailscaleServiceBoundary.Control(ModuleServiceProxy<ITailscaleControl>.Create(
                services.GetRequiredService<ModuleResidencyCoordinator>(), Id)));
        builder.Services.AddSingleton<ITailscaleLogin>(services =>
            new TailscaleServiceBoundary.Login(ModuleServiceProxy<ITailscaleLogin>.Create(
                services.GetRequiredService<ModuleResidencyCoordinator>(), Id)));
    }
    public virtual void MapEndpoints(IEndpointRouteBuilder endpoints, ServerModuleContext context)
    {
        endpoints.MapTailscaleStatus((scope, _) => Task.FromResult(scope.SessionId));
        endpoints.MapTailscaleReviewedControl((scope, _) => Task.FromResult(scope.SessionId),
            TailscaleRecoveryConsole.InspectAsync);
    }
}

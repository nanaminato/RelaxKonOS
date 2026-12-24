using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.ServerModule.Firewall.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace RelaxKonOS.Server.Startup.Modules;

/// <summary>
/// Host firewall editing. The module only selects the platform implementation; every change still
/// runs through the Core-owned privileged Helper transport and the elevation grant check, so
/// enabling or disabling it never widens the authorization surface.
/// </summary>
internal class FirewallModule : IServerModule, IServerModuleResidency
{
    public string Id => ServerModules.FirewallId;
    public IReadOnlyList<string> Capabilities => [ServerCapabilities.Firewall];
    public virtual IReadOnlyList<string> Requires => [];
    public virtual IServerModuleRuntimeFactory RuntimeFactory { get; } = new FirewallModuleRuntimeFactory();

    public virtual void ConfigureServices(WebApplicationBuilder builder, ServerModuleContext context)
    {
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddFirewallObservation();
        builder.Services.AddSingleton<FirewallReferenceLedger>();
        builder.Services.AddSingleton<IHostFirewallService>(services => ModuleServiceProxy<IHostFirewallService>.Create(
            services.GetRequiredService<ModuleResidencyCoordinator>(), Id));
    }

    public virtual void MapEndpoints(IEndpointRouteBuilder endpoints, ServerModuleContext context)
    {
        // The routes only exist on hosts with a firewall backend; the group additionally re-checks
        // the deployment mode on every request through RequireHostFeature.
        if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows()) endpoints.MapFirewallEndpoints();
    }
}

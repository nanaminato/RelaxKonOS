using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Server.WebServer.Native;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Identity;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Server.WebsitePublishing;

namespace RelaxKonOS.Server.Startup.Modules;

/// <summary>
/// The web server manager and the durable website publication loop.
///
/// Nginx discovery and the marker-owned conf.d integration stay in Core (<c>IWebServerManager</c>),
/// because application deployment publishes reverse-proxy sites through it and the component center
/// reads the Nginx package state. This module owns the management routes and the publication
/// transaction, which binds a site to a certificate: hence the hard dependency on
/// <c>relaxkonos.certificates</c>. The dependency is declared instead of being discovered at request
/// time, so disabling certificates without disabling this module stops startup with a clear message
/// rather than leaving a half-working publication path.
/// </summary>
internal class WebServerModule : IServerModule, IServerModuleDeactivationGuard, IServerModuleWorkResidency
{
    public string Id => ServerModules.WebServerId;
    public RelaxKonOS.Server.Residency.IServerModuleRuntimeFactory RuntimeFactory { get; } = new RelaxKonOS.Server.Residency.ResidentModuleWorkRuntimeFactory(ServerModules.WebServerId);
    public IReadOnlyList<string> Capabilities => [ServerCapabilities.WebServer];
    public IReadOnlyList<string> Requires => [ServerModules.CertificatesId];
    private protected virtual WebServerExecutionCode Execution => WebServerExecutionCode.Shared;

    public virtual void ConfigureServices(WebApplicationBuilder builder, ServerModuleContext context)
    {
        builder.Services.AddSingleton(Execution);
        builder.Services.AddScoped<NginxSystemChanges>();
        builder.Services.AddScoped<NginxPublicationApi>();
        builder.Services.AddSingleton(new NginxSiteObservation(TimeProvider.System));
        builder.Services.AddScoped(services => new NginxReadSession(
            services.GetRequiredService<ObservationScopeFactory>(), services.GetRequiredService<SessionValidityService>(),
            new LocalNginxDiscovery(NginxHostCatalog.ForHost(services.GetRequiredService<NginxManagedOptions>()), TimeProvider.System),
            services.GetRequiredService<NginxSiteObservation>(), services.GetRequiredService<IAuthorizationService>(),
            services.GetRequiredService<IPrivilegedOperationTransport>()));
        builder.Services.AddHostedService(services => services.GetRequiredService<RelaxKonOS.Server.WebServer.WebServerOperationStore>());
        builder.Services.AddHostedService<NginxPublicationRecovery>();
        builder.Services.AddScoped<RelaxKonOS.Server.WebServer.NginxWebServerManager.DirectExecution>();
        builder.Services.AddHostedService<RelaxKonOS.Server.WebServer.NginxCertificateRenewalCoordinator>();
        builder.Services.AddSingleton<WebsitePublicationStore>();
        builder.Services.AddSingleton<WebsitePublicationCoordinator>();
        builder.Services.AddScoped<WebsitePublicationExecution>();
        builder.Services.AddHostedService(services => services.GetRequiredService<WebsitePublicationCoordinator>());
        builder.Services.AddHttpClient("WebsitePublicationVerification", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
        });
    }

    /// <summary>
    /// A queued or running site publication is only resolvable by this module's coordinator: it
    /// re-checks the site against the certificate and the web server instead of replaying the request.
    /// The ledger is read through the store's read-only view, so asking the question never turns an
    /// operation into "interrupted" by itself.
    /// </summary>
    public ValueTask<IReadOnlyList<ServerModuleOrphanedWork>> InspectOrphanedWorkAsync(
        IServiceProvider services, ServerModuleContext context, CancellationToken cancellationToken)
    {
        IReadOnlyList<RelaxKonOS.Protocol.WebsitePublishing.WebsitePublicationOperationDto> pending;
        IReadOnlyList<RelaxKonOS.Protocol.WebServers.WebServerOperationDto> operations;
        if (services.GetService<RelaxKonOS.Server.Residency.ModuleResidencyCoordinator>()?.HasBackgroundWork(Id) == true)
            return ValueTask.FromResult<IReadOnlyList<ServerModuleOrphanedWork>>([new ServerModuleOrphanedWork(Id, "Website publication execution or cleanup remains owned in this process.")]);
        try
        {
            // The module's own registration is absent while it is disabled, so the ledger is opened
            // directly at the same path the coordinator uses.
            pending = new WebsitePublicationStore(context.Environment,
                services.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>()).Pending();
            operations = RelaxKonOS.Server.WebServer.WebServerOperationStore.ReadPending(context.Environment);
        }
        catch (Exception exception)
        {
            return ValueTask.FromResult<IReadOnlyList<ServerModuleOrphanedWork>>(
            [
                new ServerModuleOrphanedWork(Id, $"the website publication ledger cannot be read ({exception.GetType().Name}); "
                                                 + "its state must be established before this module can stay disabled."),
            ]);
        }

        return ValueTask.FromResult<IReadOnlyList<ServerModuleOrphanedWork>>(
            pending.Select(operation => new ServerModuleOrphanedWork(Id,
                $"website publication {operation.OperationId} is still {operation.State} "
                + $"({operation.Stage})."))
                .Concat(operations.Select(operation => new ServerModuleOrphanedWork(Id,
                    $"Web server operation {operation.OperationId} for instance {operation.InstanceId} still owns execution or native receipt cleanup.")))
                .ToArray());
    }

    public virtual void MapEndpoints(IEndpointRouteBuilder endpoints, ServerModuleContext context)
    {
        endpoints.MapWebServerEndpoints();
        endpoints.MapSystemNginx();
        endpoints.MapWebsitePublicationEndpoints();
    }
}

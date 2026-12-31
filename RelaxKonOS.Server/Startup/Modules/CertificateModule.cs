using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.ServerModule.Certificates.Contracts;

namespace RelaxKonOS.Server.Startup.Modules;

/// <summary>
/// ACME issuance, renewal and the certificate management surface.
///
/// The TLS boot path deliberately stays in Core: <c>ICertificateStore</c>,
/// <c>CertificateDeploymentRepository</c>, <c>KestrelCertificateRegistry</c> and
/// <c>KestrelCertificateStartupService</c> all live there, because a Server whose listener cannot
/// start is not a Server at all — disabling this module must never take the HTTPS endpoint with it.
/// The module owns only the ACME account workflow, the renewal loop, the operation ledger it serves,
/// and the management routes.
/// </summary>
internal class CertificateModule : IServerModule, IServerModuleDeactivationGuard, IServerModuleWorkResidency
{
    public string Id => ServerModules.CertificatesId;
    public RelaxKonOS.Server.Residency.IServerModuleRuntimeFactory RuntimeFactory { get; } = new RelaxKonOS.Server.Residency.ResidentModuleWorkRuntimeFactory(ServerModules.CertificatesId);
    public IReadOnlyList<string> Capabilities => [ServerCapabilities.Certificates];
    public IReadOnlyList<string> Requires => [];
    private protected virtual AcmeExecution Execution => AcmeExecution.Shared;

    public virtual void ConfigureServices(WebApplicationBuilder builder, ServerModuleContext context)
    {
        builder.Services.AddSingleton(Execution);
        // FileHttp01ChallengeStore stays in Core: the Nginx manager writes the challenge location
        // that points at its root, so it must exist whether or not ACME issuance is enabled.
        builder.Services.AddSingleton<DirectHttp01ChallengeStore>();
        builder.Services.AddSingleton<IAcmeService, AnvilAcmeService>();
        builder.Services.AddSingleton<IAcmeRenewalInfoProvider>(services => (AnvilAcmeService)services.GetRequiredService<IAcmeService>());
        builder.Services.AddSingleton<CertificateRenewalAttemptRepository>();
        builder.Services.AddSingleton<CertificateOperationStore>();
        builder.Services.AddHostedService(services => services.GetRequiredService<CertificateOperationStore>());
        builder.Services.AddSingleton<CertificateRenewalRunRepository>();
        builder.Services.AddSingleton(services => new CertificateInboundGuard(
            services.GetService<HostMode.IServerModeResolver>()?.Mode, services.GetService<ProxyServer.ProxyServerStore>()));
        builder.Services.AddSingleton<ICertificateManager, CertificateManager>();
        builder.Services.AddScoped<CertificateRenewalScan>();
        builder.Services.AddHostedService<CertificateRenewalWorker>();
        // Only Core owns the alert database. The listener-free renewal host
        // records the same attempts without needing any event-center secrets.
        if (builder.Services.Any(d => d.ImplementationInstance is EventAlertsOptions { Enabled: true }))
        {
            builder.Services.AddHostedService<CertificateRenewalAlertCollector>();
            builder.Services.AddHostedService<CertificateExpiryAlertCollector>();
        }
    }

    public virtual void MapEndpoints(IEndpointRouteBuilder endpoints, ServerModuleContext context) =>
        endpoints.MapCertificateEndpoints();

    public ValueTask<IReadOnlyList<ServerModuleOrphanedWork>> InspectOrphanedWorkAsync(IServiceProvider services, ServerModuleContext context, CancellationToken ct)
    {
        if (services.GetService<RelaxKonOS.Server.Residency.ModuleResidencyCoordinator>()?.HasBackgroundWork(Id) == true)
            return ValueTask.FromResult<IReadOnlyList<ServerModuleOrphanedWork>>([new ServerModuleOrphanedWork(Id, "Certificate execution or cleanup remains owned in this process.")]);
        try
        {
            return ValueTask.FromResult<IReadOnlyList<ServerModuleOrphanedWork>>(CertificateOperationStore.ReadPending(context.Environment)
                .Select(id => new ServerModuleOrphanedWork(Id, $"Certificate operation {id} still requires startup recovery.")).ToArray());
        }
        catch (Exception error)
        { return ValueTask.FromResult<IReadOnlyList<ServerModuleOrphanedWork>>([new ServerModuleOrphanedWork(Id, $"Certificate operation ledger cannot be read ({error.GetType().Name}).")]); }
    }
}

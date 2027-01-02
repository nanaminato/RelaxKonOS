using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.HostMode;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.ImageMirrors;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Startup.Modules;

/// <summary>
/// The Docker *manager*: container/image/network/volume editing, compose stacks, the durable stack
/// operation coordinator, engine lifecycle control, the Docker proxy preference UI and the
/// <c>server.docker</c> capability.
///
/// The engine transport itself stays in Core on purpose. Application deployment, the installation
/// domain and the managed-runtime download path all need to reach the Engine without ever showing
/// the manager, and the design forbids a shared behaviour from disappearing because a management
/// surface was disabled. Core therefore keeps <c>IDockerEngineService</c>,
/// <c>IDockerRuntimeInstaller</c>, <c>IDockerProxyResolver</c> and
/// <c>IOutboundProxyHttpClientFactory</c>; this module only adds the management layer on top.
/// </summary>
internal class DockerModule : IServerModule, IServerModuleDeactivationGuard, IServerModuleWorkResidency
{
    public string Id => ServerModules.DockerId;
    public RelaxKonOS.Server.Residency.IServerModuleRuntimeFactory RuntimeFactory { get; } = new RelaxKonOS.Server.Residency.ResidentModuleWorkRuntimeFactory(ServerModules.DockerId);
    public IReadOnlyList<string> Capabilities => [ServerCapabilities.Docker];
    public virtual IReadOnlyList<string> Requires => [];
    private protected virtual DockerComposeExecution Execution => DockerComposeExecution.Shared;

    public virtual void ConfigureServices(WebApplicationBuilder builder, ServerModuleContext context)
    {
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddScoped(DockerEndpointReader.Local);
        builder.Services.AddScoped(Databases.DatabaseContainerDiscovery.Local);
        builder.Services.AddSingleton<ComposeDeploymentJournal>();
        builder.Services.AddSingleton<DockerChangeJournal<DockerEngineChange, DockerEngineSnapshot>>();
        builder.Services.AddSingleton<DockerChangeJournal<DockerImageRemoval, ImageSnapshot>>();
        builder.Services.AddSingleton<DockerChangeJournal<DockerImageBuild, ImageBuildSnapshot>>();
        builder.Services.AddSingleton<DockerChangeJournal<DockerImageImport, ImageImportSnapshot>>();
        builder.Services.AddSingleton<DockerChangeJournal<DockerImageOperationRequest, ImagePullSnapshot>>();
        builder.Services.AddSingleton<DockerChangeJournal<DockerVolumeChange, VolumeSnapshot>>();
        builder.Services.AddSingleton<DockerChangeJournal<DockerContainerCreateRequest, ContainerCreationSnapshot>>();
        builder.Services.AddSingleton<DockerChangeJournal<DockerNetworkCreateRequest, NetworkCreationSnapshot>>();
        builder.Services.AddSingleton<DockerChangeJournal<DockerNetworkRemoval, NetworkSnapshot>>();
        builder.Services.AddSingleton<DockerChangeJournal<DockerContainerChange, ContainerSnapshot>>();
        builder.Services.AddSingleton(services =>
        {
            var settings = services.GetRequiredService<IOptions<DockerComposeOptions>>().Value;
            return new IsolatedComposeRenderer(settings.ReviewedExecutablePath ?? "", settings.ReviewedExecutableSha256 ?? "");
        });
        builder.Services.AddSingleton<IComposePreviewRenderer>(services => services.GetRequiredService<IsolatedComposeRenderer>());
        builder.Services.AddSingleton<IReviewedComposeHost>(services => LocalReviewedComposeHost.Create(
            services.GetRequiredService<IsolatedComposeRenderer>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddScoped<IDockerImageMirrorResolver>(services => new DockerImageMirrorResolver(
            services.GetRequiredService<IImageMirrorRepository>()) { Execution = Execution });
        builder.Services.AddScoped<IDockerComposeService>(services => new DockerComposeService(
            services.GetRequiredService<IHostEnvironment>(), services.GetRequiredService<IOptions<DockerComposeOptions>>(), Execution));
        // Compose stack operations are durable: the ledger outlives the HTTP request, the phone that
        // started it, and this process. The ledger itself is Core-owned (the deactivation gate reads it
        // while this module is disabled); the coordinator below is its only writer and reconciles an
        // interrupted operation against the real Engine on startup instead of replaying it.
        builder.Services.AddSingleton(Execution);
        builder.Services.AddSingleton(services => new RelaxKonOS.Server.Docker.DockerProjectReviews(
            principal => services.GetRequiredService<RelaxKonOS.Server.Identity.SessionValidityService>().HasWorkspaceAccess(principal, true)));
        builder.Services.AddSingleton<RelaxKonOS.Server.Docker.DockerStackOperationCoordinator>();
        builder.Services.AddHostedService(services => services.GetRequiredService<RelaxKonOS.Server.Docker.DockerStackOperationCoordinator>());
        if (builder.Services.Any(d => d.ImplementationInstance is EventAlertsOptions { Enabled: true }))
            builder.Services.AddHostedService<ComposeAlertCollector>();
        // The configurator owns the platform difference internally (systemd drop-in on Linux, Docker
        // Desktop settings on Windows) and reports Unsupported elsewhere.
        builder.Services.AddSingleton<RelaxKonOS.Server.Docker.IDockerEngineProxyConfigurator, RelaxKonOS.Server.Docker.DockerEngineProxyConfigurator>();
        // Docker Desktop is the only host that hides the real upstream behind an internal relay, so the
        // reader that knows its settings file is selected here instead of probing for a file that cannot
        // exist on the other platforms.
        builder.Services.AddSingleton<RelaxKonOS.Server.Docker.IDockerDesktopProxyReader>(_ =>
            OperatingSystem.IsWindows()
                ? new RelaxKonOS.Server.Docker.WindowsDockerDesktopProxyReader()
                : new RelaxKonOS.Server.Docker.UnsupportedDockerDesktopProxyReader());
        builder.Services.AddSingleton<DockerChangeJournal<DockerProxyChange, DockerProxySnapshot>>();
        builder.Services.AddSingleton<IDockerProxyService>(services => services.GetRequiredService<DockerProxyService>());
        builder.Services.AddSingleton<DockerProxyService>(services =>
        {
            var proxy = ActivatorUtilities.CreateInstance<DockerProxyService>(services);
            proxy.Execution = Execution;
            return proxy;
        });
        // Engine lifecycle control reuses the same platform split as the proxy configurator: a systemd
        // unit driven through the privileged Helper, or the Docker Desktop CLI.
        builder.Services.AddSingleton<RelaxKonOS.Server.Docker.IDockerEngineHostController, RelaxKonOS.Server.Docker.DockerEngineHostController>();
        if ((OperatingSystem.IsLinux() || OperatingSystem.IsWindows()) &&
            builder.Services.Any(d => d.ImplementationInstance is EventAlertsOptions { Enabled: true }) &&
            builder.Services.Any(d => d.ImplementationInstance is IServerModeResolver mode && mode.Supports(ServerHostFeature.Docker)))
        {
            builder.Services.AddSingleton<DockerApiHealth>();
            builder.Services.AddHostedService<DockerAvailabilityMonitor>();
        }
        builder.Services.AddSingleton<DockerEngineControlService>(services => new DockerEngineControlService(
            services.GetRequiredService<IDockerEngineHostController>(), services.GetRequiredService<IDockerEngineService>(),
            services.GetRequiredService<ILogger<DockerEngineControlService>>()) { Execution = Execution });
    }

    /// <summary>
    /// A stack operation that was queued or running when this process last stopped is only resolvable
    /// by the coordinator: it observes the project against the real Engine instead of replaying the
    /// command. Starting without it would leave the ledger claiming work nobody owns.
    /// </summary>
    public ValueTask<IReadOnlyList<ServerModuleOrphanedWork>> InspectOrphanedWorkAsync(
        IServiceProvider services, ServerModuleContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var orphaned = new List<ServerModuleOrphanedWork>();
        if (services.GetService<RelaxKonOS.Server.Residency.ModuleResidencyCoordinator>()?.HasBackgroundWork(Id) == true)
            return ValueTask.FromResult<IReadOnlyList<ServerModuleOrphanedWork>>([new ServerModuleOrphanedWork(Id, "Compose execution or cleanup remains owned in this process.")]);
        try
        {
            var store = services.GetRequiredService<DockerStackOperationStore>();
            var entries = store.Supported ? store.Read() : [];
            orphaned.AddRange(entries.Where(entry => DockerStackOperationStore.Active(entry.Operation))
                .Select(entry => new ServerModuleOrphanedWork(Id,
                    $"compose stack operation {entry.Operation.OperationId} for project \"{entry.Operation.ProjectName}\" "
                    + $"is still {entry.Operation.State} ({entry.Operation.Kind}).")));
            if (context.StorageProvider == "sqlite")
            {
                var settings = context.Configuration.GetSection("Storage").Get<StorageOptions>() ?? new();
                if (!PurgeSafety.DockerSettled(Path.GetFullPath(settings.DatabasePath, context.ContentRootPath)))
                    orphaned.Add(new(Id, "Reviewed Docker operations still require receipt verification."));
            }
        }
        catch (Exception exception)
        {
            // Unknown is not "nothing to do": an unreadable ledger blocks deactivation exactly like an
            // unresolved operation does, and the exception type is the only clue the operator gets.
            return ValueTask.FromResult<IReadOnlyList<ServerModuleOrphanedWork>>(
            [
                new ServerModuleOrphanedWork(Id, $"a Docker operation ledger cannot be read ({exception.GetType().Name}); "
                                                 + "its state must be established before this module can stay disabled."),
            ]);
        }

        return ValueTask.FromResult<IReadOnlyList<ServerModuleOrphanedWork>>(orphaned);
    }

    public virtual void MapEndpoints(IEndpointRouteBuilder endpoints, ServerModuleContext context)
    {
        endpoints.MapDockerEndpoints();
        endpoints.MapDockerProxyEndpoints();
        var native = endpoints.MapGroup("").RequireHostFeature(ServerHostFeature.Docker).WithTags("Docker").AddEndpointFilter(async (request, next) =>
        {
            request.HttpContext.Response.Headers.CacheControl = "no-store";
            if (request.HttpContext.Request.Query.Count != 0) return Results.BadRequest();
            try { return await next(request); }
            catch (Exception e) when (e is DockerReadException or TimeoutException or IOException or System.Text.Json.JsonException)
            {
                request.HttpContext.RequestAborted.ThrowIfCancellationRequested();
                return DockerEndpoints.Problem("docker.inventory_unavailable", 503);
            }
        });
        Task<DockerReadGrant?> Authorize(Observations.ObservationScope scope, CancellationToken ct) =>
            LocalDockerInventoryReader.AuthorizeAsync(endpoints.ServiceProvider.GetRequiredService<IDockerEngineService>(),
                scope, endpoints.ServiceProvider.GetService<DockerApiHealth>(), ct);
        Task<DockerInventorySnapshot> Observe(DockerReadGrant grant, Func<CancellationToken, Task<bool>> current, CancellationToken ct) =>
            LocalDockerInventoryReader.ObserveAsync(grant, endpoints.ServiceProvider.GetService<DockerApiHealth>(), current, ct);
        native.MapDockerChanges(Authorize);
        native.MapDockerProxyChanges();
        native.MapDockerEngineChanges((scope, ct) => LocalDockerInventoryReader.AuthorizeServiceAsync(
            endpoints.ServiceProvider.GetRequiredService<IDockerEngineService>(), scope, ct));
        native.MapDockerImageExport(Authorize);
        native.MapDockerInventory(Authorize, Observe);
        native.MapDockerCatalog(Authorize, (grant, current, ct) => LocalDockerInventoryReader.CatalogAsync(grant,
            endpoints.ServiceProvider.GetService<DockerApiHealth>(), current, ct));
        native.MapDockerSourceReview(Authorize, Observe);
        native.MapReviewedCompose(Authorize, Observe);
    }
}

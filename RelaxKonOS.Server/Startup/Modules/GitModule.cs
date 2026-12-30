using System.Collections.Immutable;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Git;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.Server.Startup.Modules;

/// <summary>
/// Git repository editing and source builds. The module owns the git CLI service, the repository
/// service, the editor bridge, the build ledger and every Git route.
///
/// <para>
/// The module graph is releasable: the Host registers only lease-taking gates for
/// <see cref="IGitRepositoryService"/> and <see cref="IGitBuildService"/>, and the real objects are
/// created by <see cref="GitModuleRuntime"/> on the first business call. The stateless
/// <see cref="GitTextEditor"/> bridge stays in the root graph because it owns no resources; every call
/// it makes still goes through the gate.
/// </para>
///
/// <para>
/// The deployment-facing cross-domain contract is <see cref="IDeploymentImageBuildSource"/>: the
/// deployment domain asks "is this build deployable" without referencing Git types, and this module
/// replaces the Host's unavailable default with a gate that can wake Git when it is dormant.
/// </para>
/// </summary>
internal class GitModule : IServerModule, IServerModuleResidency, IServerModuleDeactivationGuard
{
    public string Id => ServerModules.GitId;
    public IReadOnlyList<string> Capabilities => [ServerCapabilities.Git];
    public IReadOnlyDictionary<string, string> CapabilityContractVersions { get; } =
        ImmutableDictionary<string, string>.Empty.Add(ServerCapabilities.Git, GitApiRoutes.CapabilityContractVersion);
    public virtual IReadOnlyList<string> Requires => [];

    public virtual IServerModuleRuntimeFactory RuntimeFactory { get; } = new GitModuleRuntimeFactory();
    public ValueTask<IReadOnlyList<ServerModuleOrphanedWork>> InspectOrphanedWorkAsync(
        IServiceProvider services, ServerModuleContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var active = services.GetService<ModuleResidencyCoordinator>()?.HasBackgroundWork(Id) == true;
        var facts = GitBuildLedger.InspectLedger(context.ContentRootPath,
            services.GetService<GitBuildOptions>() ?? context.Configuration.GetSection("GitBuilds").Get<GitBuildOptions>()
                ?? new GitBuildOptions(), active);
        IReadOnlyList<ServerModuleOrphanedWork> work = facts.Select(fact => new ServerModuleOrphanedWork(fact.ModuleId, fact.Description, fact.RecoveryRequired)).ToArray();
        if (active)
            work = [.. work, new ServerModuleOrphanedWork(Id, "Git background execution or cleanup is still active.")];
        return ValueTask.FromResult(work);
    }

    public virtual void ConfigureServices(WebApplicationBuilder builder, ServerModuleContext context)
    {
        // Storage startup and every execution generation must agree on the registered ledger location.
        builder.Services.AddSingleton(context.Configuration.GetSection("GitBuilds").Get<GitBuildOptions>() ?? new GitBuildOptions());
        builder.Services.AddSingleton(services => new GitWorktreeReferences(
            services.GetRequiredService<RelaxKonOS.Server.Identity.SessionValidityService>(), TimeProvider.System));
        builder.Services.AddSingleton(new GitWorktreeSearch(TimeProvider.System));
        builder.Services.AddScoped<GitWorktreeAuthorization>();
        builder.Services.AddScoped<GitWorktreeResolver>();
        builder.Services.AddSingleton<IGitFavoriteStore>(services =>
            ActivatorUtilities.CreateInstance<GitFavoriteStore>(services));
        // Deferred Host ports: build-only usage and residency metadata never open repository storage.
        builder.Services.AddSingleton<IGitCredentialStore>(services => ActivatorUtilities.CreateInstance<HostGitCredentialStore>(services));
        builder.Services.AddSingleton<IGitRepositoryHost>(services => ActivatorUtilities.CreateInstance<HostGitRepositoryAccess>(services));
        // Gates, not implementations: a lease loads the runtime, the call runs, the lease releases and
        // the idle sweep may then release the module.
        builder.Services.AddSingleton<IGitRepositoryService>(services =>
            ModuleServiceProxy<IGitRepositoryService>.Create(
                services.GetRequiredService<ModuleResidencyCoordinator>(), Id));
        builder.Services.AddSingleton<IGitBuildService>(services =>
            ModuleServiceProxy<IGitBuildService>.Create(
                services.GetRequiredService<ModuleResidencyCoordinator>(), Id));
        builder.Services.AddSingleton<IDeploymentImageBuildSource, ResidentDeploymentImageBuildSource>();
        // Stateless bridge over the two gates; it holds no module-owned resource itself.
        builder.Services.AddScoped<GitTextEditor>();
    }

    public virtual void MapEndpoints(IEndpointRouteBuilder endpoints, ServerModuleContext context)
    {
        endpoints.MapGitEndpoints();
        endpoints.MapGitBuildEndpoints();
    }
}

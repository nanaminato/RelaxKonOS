using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Server.WebServer;

namespace RelaxKonOS.Server.ApplicationDeployments;

internal interface IApplicationDeploymentProxyIntegration
{
    Task<NginxWebServerManager.DeploymentRoutes?> PrepareAsync(ApplicationRecord application, ApplicationRecord definition, CancellationToken ct);
    Task PublishAsync(ApplicationRecord application, NginxWebServerManager.DeploymentRoutes plan,
        Action<WebServerSiteDto?> commit, CancellationToken ct);

    Task<bool> MatchesPublishedAsync(ApplicationRecord application, CancellationToken ct);

    /// <summary>Detaches the application route when the application itself is deleted. It only ever
    /// removes the route that points at this application's own upstream.</summary>
    Task WithDetachedRouteAsync(ApplicationRecord application, Func<ApplicationRecord, Task> remove, CancellationToken ct);
}

/// <summary>
/// Resolves the associated Nginx site through the existing <see cref="IWebServerManager"/> boundary.
/// It never writes configuration itself and never accepts shell text.
/// </summary>
internal sealed class ApplicationDeploymentProxyIntegration(
    IWebServerManager manager,
    IEnumerable<NginxWebServerManager> nginx,
    ApplicationDeploymentCatalogStore catalog,
    ILogger<ApplicationDeploymentProxyIntegration> logger) : IApplicationDeploymentProxyIntegration
{
    private NginxWebServerManager Provider => nginx.SingleOrDefault()
        ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ProxyUnavailable);

    private bool Current(ApplicationRecord application, string instanceId, string? target) =>
        catalog.Find(application.Id) == application
        && !catalog.ReadApplications().Any(a => a.Id != application.Id && a.PublishedRoute is { } other
            && other.InstanceId == instanceId && (other.SiteId == target || other.SiteId == application.PublishedRoute?.SiteId));

    public async Task<NginxWebServerManager.DeploymentRoutes?> PrepareAsync(ApplicationRecord application,
        ApplicationRecord definition, CancellationToken ct)
    {
        var prior = application.PublishedRoute;
        if (prior is null && definition.SiteId is null) return null;
        var instance = prior?.InstanceId;
        if (definition.SiteId is not null)
        {
            var located = await LocateAsync(definition with { SiteInstanceId = instance }, ct)
                ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ProxyUnavailable);
            instance = located.InstanceId;
        }
        if (instance is null || !Current(application, instance, definition.SiteId))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
        return await Provider.PrepareDeploymentRoutesAsync(instance, prior, definition.SiteId, definition.HostPort, ct);
    }

    public Task PublishAsync(ApplicationRecord application, NginxWebServerManager.DeploymentRoutes plan,
        Action<WebServerSiteDto?> commit, CancellationToken ct) =>
        Provider.PublishDeploymentRoutesAsync(plan, () => Current(application, plan.InstanceId, plan.Target), commit, ct);

    public Task<bool> MatchesPublishedAsync(ApplicationRecord application, CancellationToken ct)
    {
        var binding = application.PublishedRoute ?? throw new InvalidOperationException();
        return Provider.WithDeploymentSiteAsync(binding.InstanceId, binding.SiteId,
            site => Current(application, binding.InstanceId, binding.SiteId) && binding.Matches(site),
            (_, _) => Task.CompletedTask, ct);
    }

    public async Task WithDetachedRouteAsync(ApplicationRecord application, Func<ApplicationRecord, Task> remove, CancellationToken ct)
    {
        var binding = application.PublishedRoute ?? throw new InvalidOperationException();
        var provider = nginx.SingleOrDefault() ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ProxyUnavailable);

        bool Current() => catalog.Find(application.Id) == application
            && !catalog.ReadApplications().Any(other => other.Id != application.Id && other.PublishedRoute is { } claimed
                && (claimed.Port == binding.Port || claimed.InstanceId == binding.InstanceId && claimed.SiteId == binding.SiteId));
        static ApplicationDeploymentException Drift() => new(ApplicationDeploymentProblemCodes.DriftUnownedResource);

        WebServerSiteDto? observed = null;
        string? revision = null;
        if (!Current() || !await provider.WithDeploymentSiteAsync(binding.InstanceId, binding.SiteId,
            site => binding.Matches(site) || binding.Released(site), (site, stamp) =>
            {
                observed = site;
                revision = stamp;
                return Task.CompletedTask;
            }, ct) || observed is null || revision is null) throw Drift();

        // A restart may find the exact post-detach configuration already in place.
        // Do not reload it again or treat an arbitrary missing site as proof.
        if (binding.Matches(observed))
        {
            var request = new UpsertWebServerSiteRequest(
                observed.Id, observed.Name, observed.Bindings, observed.RootPath, false, observed.SpaFallback,
                [.. observed.Routes.Where(route => route.Path != "/")], observed.CertificateId,
                observed.HttpsEnabled, observed.RedirectHttpToHttps, observed.Ipv6Enabled, observed.CertificatePath,
                observed.PrivateKeyPath, observed.UpdatedAt);
            var now = DateTimeOffset.UtcNow;
            var planned = binding with { DetachVersion = now > observed.UpdatedAt ? now : observed.UpdatedAt.AddTicks(1) };
            var fence = new NginxWebServerManager.PublicationFence(revision, _ => Task.FromResult(Current()), _ =>
            {
                // Persist the exact expected metadata version under the publication lock before any native write.
                application = catalog.Update(application.Id, current => current == application && Current()
                    ? current with { PublishedRoute = planned } : throw Drift());
                binding = planned;
                return Task.CompletedTask;
            });
            try
            {
                var saved = await provider.UpsertSiteAsync(binding.InstanceId, request, null, ct, fence: fence, detach: planned);
                if (saved is null || !binding.Released(saved)) throw Drift();
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException
                or NginxWebServerManager.WebServerSiteConflictException or NginxWebServerManager.WebServerSiteValidationException
                or NginxWebServerManager.WebServerSiteApplyException)
            {
                logger.LogWarning("Could not detach the original route for deployment {Id}.", application.Id);
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ActivationFailed);
            }
        }

        if (await manager.TestConfigurationAsync(binding.InstanceId, () => Task.FromResult(!ct.IsCancellationRequested), ct) is not { Valid: true })
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ProxyValidationFailed);
        // Hold the native publication lock across the final check and removal so a concurrent
        // site edit cannot restore the upstream between verification and stopping the worker.
        if (!await provider.WithDeploymentSiteAsync(binding.InstanceId, binding.SiteId, binding.Released, (_, _) =>
        {
            if (!Current()) throw Drift();
            return remove(application);
        }, ct)) throw Drift();
    }

    private async Task<(string InstanceId, WebServerSiteDto Site)?> LocateAsync(ApplicationRecord application, CancellationToken cancellationToken)
    {
        var instances = await manager.ListAsync(cancellationToken);
        (string InstanceId, WebServerSiteDto Site)? found = null;
        foreach (var instance in instances.Where(instance => !string.IsNullOrWhiteSpace(instance.Id)
                     && (application.SiteInstanceId is null || application.SiteInstanceId == instance.Id)))
        {
            var sites = await manager.ListSitesAsync(instance.Id, cancellationToken);
            var site = sites?.FirstOrDefault(site => string.Equals(site.Id, application.SiteId, StringComparison.Ordinal));
            if (site is null) continue;
            if (site.ServerId != instance.Id || found is not null) return null;
            found = (instance.Id, site);
        }
        return found;
    }
}

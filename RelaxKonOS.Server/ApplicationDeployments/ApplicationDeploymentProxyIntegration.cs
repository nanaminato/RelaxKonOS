using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Server.WebServer;

namespace RelaxKonOS.Server.ApplicationDeployments;

internal sealed record ApplicationDeploymentProxyResult(bool Success, string? ProblemCode, string? SiteInstanceId, string? SiteId, string? Domain, string? PreviousDefinition, WebServerSiteDto? SavedSite = null);

/// <summary>
/// Optional reverse-proxy integration. An application deploys without a web server, and only an
/// explicitly associated site is ever touched: the route is added to that site's existing
/// definition, validated before it is accepted, and restored when validation or reload fails.
/// </summary>
internal interface IApplicationDeploymentProxyIntegration
{
    Task<ApplicationDeploymentProxyResult> ApplyAsync(ApplicationRecord application, int hostPort, CancellationToken cancellationToken);
    Task<ApplicationDeploymentProxyResult> RevertAsync(ApplicationRecord application, ApplicationDeploymentProxyResult applied, CancellationToken cancellationToken);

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
    public async Task<ApplicationDeploymentProxyResult> ApplyAsync(ApplicationRecord application, int hostPort, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(application.SiteId)) return new ApplicationDeploymentProxyResult(true, null, null, null, null, null);

        var located = await LocateAsync(application, cancellationToken);
        if (located is null)
            return new ApplicationDeploymentProxyResult(false, Protocol.ApplicationDeployments.ApplicationDeploymentProblemCodes.ProxyUnavailable, null, null, null, null);

        var (instanceId, site) = located.Value;
        if (application.PublishedRoute is { } prior && !prior.Matches(site)
            || catalog.ReadApplications().Any(other => other.Id != application.Id && other.PublishedRoute is { } binding
                && binding.InstanceId == instanceId && binding.SiteId == site.Id))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftUnownedResource);
        var upstream = $"http://127.0.0.1:{hostPort}";
        var routes = site.Routes
            .Where(route => !string.Equals(route.Path, "/", StringComparison.Ordinal))
            .ToList();
        routes.Insert(0, new WebServerProxyRouteDto("/", upstream));

        var request = new UpsertWebServerSiteRequest(
            site.Id, site.Name, site.Bindings, site.RootPath, GrantNginxReadAccess: false, site.SpaFallback,
            routes, site.CertificateId, site.HttpsEnabled, site.RedirectHttpToHttps, site.Ipv6Enabled,
            site.CertificatePath, site.PrivateKeyPath, site.UpdatedAt);

        try
        {
            var saved = await manager.UpsertSiteAsync(instanceId, request, cancellationToken);
            if (saved is null)
                return new ApplicationDeploymentProxyResult(false, Protocol.ApplicationDeployments.ApplicationDeploymentProblemCodes.ActivationFailed, null, null, null, null);

            var validation = await manager.TestConfigurationAsync(instanceId, cancellationToken);
            if (validation is { Valid: false })
            {
                logger.LogWarning("Reverse-proxy validation rejected the application route. SiteId={SiteId}", site.Id);
                return new ApplicationDeploymentProxyResult(false, Protocol.ApplicationDeployments.ApplicationDeploymentProblemCodes.ProxyValidationFailed,
                    instanceId, site.Id, saved.DomainsDisplay, Describe(site, saved.UpdatedAt));
            }

            return new ApplicationDeploymentProxyResult(true, null, instanceId, site.Id, saved.DomainsDisplay, Describe(site, saved.UpdatedAt), saved);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or NginxWebServerManager.WebServerSiteConflictException or NginxWebServerManager.WebServerSiteValidationException or NginxWebServerManager.WebServerSiteApplyException)
        {
            logger.LogWarning(exception, "Reverse-proxy activation failed for site {SiteId}.", site.Id);
            return new ApplicationDeploymentProxyResult(false, Protocol.ApplicationDeployments.ApplicationDeploymentProblemCodes.ActivationFailed, null, null, null, null);
        }
    }

    /// <summary>Re-applies the site definition captured before the failed change.</summary>
    public async Task<ApplicationDeploymentProxyResult> RevertAsync(ApplicationRecord application, ApplicationDeploymentProxyResult applied, CancellationToken cancellationToken)
    {
        if (applied.PreviousDefinition is null || applied.SiteInstanceId is null || applied.SiteId is null) return new ApplicationDeploymentProxyResult(true, null, null, null, null, null);
        var previous = Deserialize(applied.PreviousDefinition);
        if (previous is null) return new ApplicationDeploymentProxyResult(false, Protocol.ApplicationDeployments.ApplicationDeploymentProblemCodes.RecoveryUnknown, null, null, null, null);
        try
        {
            var restored = await manager.UpsertSiteAsync(applied.SiteInstanceId, previous, cancellationToken);
            return restored is null
                ? new ApplicationDeploymentProxyResult(false, Protocol.ApplicationDeployments.ApplicationDeploymentProblemCodes.ProxyValidationFailed, null, null, null, null)
                : new ApplicationDeploymentProxyResult(true, Protocol.ApplicationDeployments.ApplicationDeploymentProblemCodes.PreviousInstanceRestored,
                    applied.SiteInstanceId, applied.SiteId, restored.DomainsDisplay, applied.PreviousDefinition);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or NginxWebServerManager.WebServerSiteConflictException or NginxWebServerManager.WebServerSiteValidationException or NginxWebServerManager.WebServerSiteApplyException)
        {
            logger.LogWarning(exception, "Reverse-proxy restore failed for site {SiteId}.", applied.SiteId);
            return new ApplicationDeploymentProxyResult(false, Protocol.ApplicationDeployments.ApplicationDeploymentProblemCodes.RecoveryFailed, null, null, null, null);
        }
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

        if (await manager.TestConfigurationAsync(binding.InstanceId, ct) is not { Valid: true })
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

    private static string Describe(WebServerSiteDto site, DateTimeOffset appliedUpdatedAt) => System.Text.Json.JsonSerializer.Serialize(new UpsertWebServerSiteRequest(
        site.Id, site.Name, site.Bindings, site.RootPath, GrantNginxReadAccess: false, site.SpaFallback,
        site.Routes, site.CertificateId, site.HttpsEnabled, site.RedirectHttpToHttps, site.Ipv6Enabled,
        site.CertificatePath, site.PrivateKeyPath, appliedUpdatedAt));

    private static UpsertWebServerSiteRequest? Deserialize(string value)
    {
        try { return System.Text.Json.JsonSerializer.Deserialize<UpsertWebServerSiteRequest>(value, RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default); }
        catch (System.Text.Json.JsonException) { return null; }
    }
}

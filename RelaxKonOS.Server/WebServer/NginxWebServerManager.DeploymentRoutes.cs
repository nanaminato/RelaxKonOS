using static RelaxKonOS.Server.WebServer.Native.NginxFieldValidation;
using System.Text.Json;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Certificate;

namespace RelaxKonOS.Server.WebServer;

internal sealed partial class NginxWebServerManager
{
    internal sealed record DeploymentRoutes(string InstanceId, string Revision, WebServerSiteDto[] Changed, string? Target);
    private sealed record RouteFile(string Path, string Before, string After)
    {
        public string Backup => Path + ".rollback";
    }

    private static ApplicationDeploymentException RouteConflict() => new(ApplicationDeploymentProblemCodes.DriftUnownedResource);
    private static ApplicationDeploymentException RouteFailure() => new(ApplicationDeploymentProblemCodes.ActivationFailed);

    internal static WebServerSiteDto[] ChangeDeploymentRoutes(IReadOnlyList<WebServerSiteDto> records,
        DeploymentSiteBinding? prior, string? target, int? port, DateTimeOffset now)
    {
        if (prior is null && target is null || target is not null && (port is null || !ApplicationDeploymentValidation.IsValidPort(port.Value)))
            throw RouteConflict();
        var changed = new List<WebServerSiteDto>();
        foreach (var id in new[] { prior?.SiteId, target }.OfType<string>().Distinct(StringComparer.Ordinal))
        {
            if (records.Where(s => s.Id == id).ToArray() is not [var site] || site.UpdatedAt == DateTimeOffset.MaxValue
                || site.Routes.Any(r => r is null) || site.Bindings.Any(b => b is null)
                || FindRoutingConflict(records, site) is not null) throw RouteConflict();
            if (prior is not null && (site.ServerId != prior.InstanceId || prior.DetachVersion is not null)) throw RouteConflict();
            if (id == prior?.SiteId)
            {
                if (!prior.Matches(site)) throw RouteConflict();
            }
            else if (site.RootPath is not null || site.Routes.Any(r => r.Path == "/")) throw RouteConflict();

            var routes = site.Routes.Where(r => r.Path != "/").ToList();
            if (id == target) routes.Insert(0, new WebServerProxyRouteDto("/", $"http://127.0.0.1:{port}"));
            changed.Add(site with { Routes = routes, UpdatedAt = now > site.UpdatedAt ? now : site.UpdatedAt.AddTicks(1) });
        }
        return changed.ToArray();
    }

    private async Task<WebServerDto> RouteInstanceAsync(string id, CancellationToken ct)
    {
        var instance = (await DiscoverAsync(ct)).SingleOrDefault(i => i.Id == id);
        if (instance?.ManagementMode is not (WebServerManagementMode.Managed or WebServerManagementMode.Integrated)
            || GetSitesDirectory(instance) is not { } directory || HasWebsiteBootstrap(directory))
            throw RouteConflict();
        return instance;
    }

    internal async Task<DeploymentRoutes> PrepareDeploymentRoutesAsync(string instanceId, DeploymentSiteBinding? prior,
        string? target, int? port, CancellationToken ct)
    {
        var instance = await RouteInstanceAsync(instanceId, ct);
        await IntegrationGate.WaitAsync(ct);
        try
        {
            var records = await ReadSiteMetadataAsync(instance, ct);
            if (records.Any(s => s.Bindings.Any(b => b is null) || s.Routes.Any(r => r is null))) throw RouteConflict();
            var changed = ChangeDeploymentRoutes(records, prior, target, port, DateTimeOffset.UtcNow);
            var revision = await PublicationRevisionAsync(instance, records, ct, observeOnly: true) ?? throw RouteConflict();
            foreach (var site in changed)
            {
                var request = new UpsertWebServerSiteRequest(site.Id, site.Name, site.Bindings, site.RootPath, false,
                    site.SpaFallback, site.Routes, site.CertificateId, site.HttpsEnabled, site.RedirectHttpToHttps,
                    site.Ipv6Enabled, site.CertificatePath, site.PrivateKeyPath, site.UpdatedAt);
                if (!TryNormalizeSite(instance, request, out var normalized, out _, allowEmpty: site.Id != target)
                    || JsonSerializer.Serialize(normalized with { UpdatedAt = site.UpdatedAt, AcmeHttp01 = site.AcmeHttp01 }, SiteJson)
                        != JsonSerializer.Serialize(site, SiteJson)) throw RouteConflict();
                if (site.HttpsEnabled && site.CertificateId is { } certificateId)
                {
                    var certificate = await certificates.GetAsync(certificateId, ct);
                    if (CertificateUsagePolicy.Problem(certificate, DateTimeOffset.UtcNow) is not null
                        || site.Bindings.Any(binding => !CertificateUsagePolicy.Covers(certificate!.Domains, binding.Domain)))
                        throw RouteConflict();
                }
            }
            if (await TestConfigurationAsync(instance, ct) is not null)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ProxyValidationFailed);
            return new(instanceId, revision, changed, target);
        }
        finally { IntegrationGate.Release(); }
    }

    // One checked graph and one reload for the old and new routes. Keep both original files
    // until the application binding is durable. An uncertain reload must never stop the candidate.
    internal async Task PublishDeploymentRoutesAsync(DeploymentRoutes plan, Func<bool> current, Action<WebServerSiteDto?> commit,
        CancellationToken ct)
    {
        var instance = await RouteInstanceAsync(plan.InstanceId, ct);
        var directory = GetSitesDirectory(instance)!;
        await IntegrationGate.WaitAsync(ct);
        try
        {
            var original = await ReadSiteMetadataAsync(instance, ct);
            if (!current() || plan.Revision != await PublicationRevisionAsync(instance, original, ct)) throw RouteConflict();
            var next = original.Select(s => plan.Changed.SingleOrDefault(c => c.Id == s.Id) ?? s).ToArray();
            var files = new List<RouteFile>();
            foreach (var site in plan.Changed)
            {
                var path = Path.Combine(directory, site.Id + ".conf");
                var paths = await ResolveSiteCertificatePathsAsync(site, ct);
                if (site.HttpsEnabled && paths is null) throw RouteConflict();
                var challenge = site.AcmeHttp01 || IsAcmeHttp01Enabled(directory) ? webRootChallenges.RootPath : null;
                files.Add(new(path, RenderSiteConfiguration(original.Single(s => s.Id == site.Id), paths, challenge),
                    RenderSiteConfiguration(site, paths, challenge)));
            }

            var backups = new Dictionary<string, string>(StringComparer.Ordinal);
            var metadataPath = Path.Combine(directory, "sites.json");
            var metadataBefore = await File.ReadAllTextAsync(metadataPath, ct);
            var metadataAfter = JsonSerializer.Serialize(next.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase), SiteJson);
            if (plan.Revision != await PublicationRevisionAsync(instance, await ReadSiteMetadataAsync(instance, ct), ct)
                || !current()) throw RouteConflict();
            ct.ThrowIfCancellationRequested();
            ct = CancellationToken.None;
            var reloadAttempted = false;
            var committed = false;
            try
            {
                foreach (var file in files)
                {
                    if (!await ExactAsync(file.Path, file.Before) || !IsAbsent(file.Backup)) throw RouteConflict();
                    if (!await MoveNginxFileAsync(file.Path, file.Backup, false, ct)) throw new UnverifiedCreationException();
                    backups.Add(file.Path, file.Before);
                    if (!await ExactAsync(file.Backup, file.Before) || !IsAbsent(file.Path)
                        || !await WriteNginxFileAsync(file.Path, file.After, ct)) throw RouteFailure();
                }
                if (!current() || !await ExactAsync(metadataPath, metadataBefore)
                    || await PublicationRevisionAsync(instance, next, ct, routeBackups: backups) is not { } staged) throw RouteConflict();
                reloadAttempted = true;
                var problem = await ReloadAfterTestAsync(instance, ct, preserveUnverifiedReload: true);
                if (problem == UnverifiedSiteReload) throw new UnverifiedCreationException();
                if (problem is not null) throw RouteFailure();
                if (!current() || !await ExactAsync(metadataPath, metadataBefore)
                    || await PublicationRevisionAsync(instance, next, ct, routeBackups: backups) != staged) throw RouteConflict();
                if (!await WriteSiteMetadataAsync(directory, next, ct)) throw RouteFailure();
                foreach (var site in plan.Changed.Where(s => s.HttpsEnabled))
                    await RecordCertificateBindingAsync(instance, site, directory, ct);
                if (!current() || !await ExactAsync(metadataPath, metadataAfter)
                    || await PublicationRevisionAsync(instance, next, ct, routeBackups: backups) != staged) throw RouteConflict();
                commit(plan.Changed.SingleOrDefault(s => s.Id == plan.Target));
                committed = true;
                foreach (var file in files)
                    if (!await ExactAsync(file.Backup, file.Before) || !await DeleteNginxFileAsync(file.Backup, ct))
                        throw new UnverifiedCreationException();
            }
            catch (UnverifiedCreationException) { throw; }
            catch (Exception error)
            {
                if (committed) throw new UnverifiedCreationException(error);
                try
                {
                    foreach (var file in files.Where(f => backups.ContainsKey(f.Path)).Reverse())
                    {
                        if (!await ExactAsync(file.Backup, file.Before)
                            || !IsAbsent(file.Path) && !await ExactAsync(file.Path, file.After)
                            || !await MoveNginxFileAsync(file.Backup, file.Path, true, ct)) throw RouteFailure();
                    }
                    if (!await ExactAsync(metadataPath, metadataBefore)
                        && (!await ExactAsync(metadataPath, metadataAfter)
                            || !await WriteNginxFileAsync(metadataPath, metadataBefore, ct))) throw RouteFailure();
                    if (await PublicationRevisionAsync(instance, original, ct) != plan.Revision) throw RouteConflict();
                    if (reloadAttempted && await ReloadAfterTestAsync(instance, ct, preserveUnverifiedReload: true) is not null)
                        throw RouteFailure();
                    foreach (var site in original.Where(s => s.HttpsEnabled && plan.Changed.Any(c => c.Id == s.Id)))
                        await RecordCertificateBindingAsync(instance, site, directory, ct);
                }
                catch (Exception recovery) { throw new UnverifiedCreationException(recovery); }
                throw error as ApplicationDeploymentException ?? RouteFailure();
            }
        }
        finally { IntegrationGate.Release(); }

        static Task<bool> ExactAsync(string path, string text) =>
            IsSymbolicLink(path) ? Task.FromResult(false) : MatchesSiteConfigAsync(path, text, CancellationToken.None);
    }
}

using System.Text.Json;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.Server.ApplicationDeployments;

// Draft fields can change after publication. Only the saved site, including its concurrency
// token, authorizes a write. The detached shape is used solely for a read-only recheck.
internal sealed record DeploymentSiteBinding(
    string InstanceId, string SiteId, int Port, string Published, string Detached, DateTimeOffset? DetachVersion = null)
{
    private static string Reference(WebServerSiteDto site) =>
        ApplicationDeploymentValidation.Reference(JsonSerializer.Serialize(site));

    internal static DeploymentSiteBinding Capture(string instance, WebServerSiteDto site, int port)
    {
        if (site.ServerId != instance || site.UpdatedAt == default || !ApplicationDeploymentValidation.IsValidPort(port)
            || site.Routes.Where(r => r.Path == "/").ToArray() is not [var root]
            || root.Upstream != $"http://127.0.0.1:{port}")
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftUnownedResource);
        var retained = site with { Routes = [.. site.Routes.Where(r => r.Path != "/")], UpdatedAt = default };
        return new(instance, site.Id, port, Reference(site), Reference(retained));
    }

    internal bool Valid() => InstanceId is { Length: > 0 and <= 128 } && InstanceId.All(char.IsAsciiLetterOrDigit)
        && SiteId is { Length: > 0 and <= 128 } && SiteId.All(char.IsAsciiLetterOrDigit)
        && ApplicationDeploymentValidation.IsValidPort(Port)
        && ApplicationDeploymentValidation.IsValidReference(Published, 64)
        && ApplicationDeploymentValidation.IsValidReference(Detached, 64) && DetachVersion != default(DateTimeOffset);

    internal bool Matches(WebServerSiteDto site) =>
        site.ServerId == InstanceId && site.Id == SiteId && Published == Reference(site)
        && site.Routes.Where(r => r.Path == "/").ToArray() is [var root] && root.Upstream == $"http://127.0.0.1:{Port}";

    internal bool MatchesRecovery(WebServerSiteDto site, string? domain) =>
        DetachVersion is null && Matches(site) && site.RootPath is null && (domain is null || domain == site.DomainsDisplay);

    internal bool Released(WebServerSiteDto site) =>
        DetachVersion == site.UpdatedAt && site.ServerId == InstanceId && site.Id == SiteId && !site.Routes.Any(r => r.Path == "/")
        && Detached == Reference(site with { UpdatedAt = default });
}

using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.AppSDK;

/// <summary>Session-bound native Nginx configuration and reviewed changes.</summary>
public interface INativeWebSites
{
    Task<Observation<WebServerInstanceItem>> ListInstancesAsync(CancellationToken ct);
    Task<WebServerSiteObservation> ListSitesAsync(string instanceRef, CancellationToken ct);
    Task<SiteDirectoryReference?> ChooseDirectoryAsync(string instanceRef, string title, CancellationToken ct);
    Task<SiteChangePreview> PreviewSiteChangeAsync(string instanceRef, SiteChangeIntent intent, CancellationToken ct);
    Task<SiteChangeResult> ApplySiteChangeAsync(string instanceRef, ApplySiteChangeRequest request, CancellationToken ct);
    Task<SiteChangeResult> DeleteSiteAsync(string instanceRef, string siteRef, ApplySiteChangeRequest request, CancellationToken ct);
    Task<SiteChangeResult> GetSiteChangeAsync(Guid operationId, CancellationToken ct);
}

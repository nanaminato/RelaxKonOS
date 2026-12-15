using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.AppSDK;

/// <summary>Native configuration contract for the isolated WebServers build.</summary>
public interface INativeWebSites
{
    Task<WebServerSiteObservation> ListSitesAsync(string instanceRef, CancellationToken ct);
    Task<SiteDirectoryReference?> ChooseDirectoryAsync(string instanceRef, string title, CancellationToken ct);
    Task<SiteChangePreview> PreviewSiteChangeAsync(string instanceRef, SiteChangeIntent intent, CancellationToken ct);
    Task<SiteChangeResult> ApplySiteChangeAsync(string instanceRef, ApplySiteChangeRequest request, CancellationToken ct);
    Task<SiteChangeResult> DeleteSiteAsync(string instanceRef, string siteRef, ApplySiteChangeRequest request, CancellationToken ct);
    Task<SiteChangeResult> GetSiteChangeAsync(Guid operationId, CancellationToken ct);
}

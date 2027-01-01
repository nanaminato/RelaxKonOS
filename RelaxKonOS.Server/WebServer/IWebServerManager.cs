using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.Server.WebServer;

/// <summary>Revalidate at queue admission only. Workers retain the owner ID, never the request callback.</summary>
public sealed record WebServerAdmission(string Owner, Func<Task<bool>> CurrentAsync);

public interface IWebServerManager
{
    Task<IReadOnlyList<WebServerDto>> DiscoverAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<WebServerDto>> ListAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<WebServerIntegrationCandidateDto>> ListIntegrationCandidatesAsync(CancellationToken cancellationToken);
    Task<WebServerStatusDto?> GetStatusAsync(string instanceId, CancellationToken cancellationToken);
    Task<WebServerConfigTestResultDto?> TestConfigurationAsync(string instanceId, Func<Task<bool>> current, CancellationToken cancellationToken);
    Task<WebServerOperationDto?> IntegrateCandidateAsync(string candidateId, string idempotencyKey, IntegrateWebServerRequest request, WebServerAdmission admission, CancellationToken cancellationToken);
    Task<WebServerOperationDto?> ApplyLifecycleAsync(string instanceId, WebServerLifecycleAction action, string idempotencyKey, WebServerAdmission admission, CancellationToken cancellationToken);
    Task<WebServerOperationDto?> ReloadAsync(string instanceId, string idempotencyKey, WebServerAdmission admission, CancellationToken cancellationToken);
    Task<IReadOnlyList<WebServerSiteDto>?> ListSitesAsync(string instanceId, CancellationToken cancellationToken);
    Task<WebServerSiteDto?> UpsertSiteAsync(string instanceId, UpsertWebServerSiteRequest request, CancellationToken cancellationToken);
    Task<bool?> DeleteSiteAsync(string instanceId, string siteId, DeleteWebServerSiteRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// A provider implements the operations for one concrete web-server product.  Providers never
/// expose HTTP endpoints themselves: <see cref="IWebServerManager"/> owns discovery aggregation
/// and instance-to-provider routing.
/// </summary>
public interface IWebServerProvider
{
    string ProviderId { get; }

    Task<IReadOnlyList<WebServerDto>> DiscoverAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<WebServerIntegrationCandidateDto>> ListIntegrationCandidatesAsync(CancellationToken cancellationToken);
    Task<WebServerStatusDto?> GetStatusAsync(string instanceId, CancellationToken cancellationToken);
    Task<WebServerConfigTestResultDto?> TestConfigurationAsync(string instanceId, Func<Task<bool>> current, CancellationToken cancellationToken);
    Task<WebServerOperationDto?> IntegrateCandidateAsync(string candidateId, string idempotencyKey, IntegrateWebServerRequest request, WebServerAdmission admission, CancellationToken cancellationToken);
    Task<WebServerOperationDto?> ApplyLifecycleAsync(string instanceId, WebServerLifecycleAction action, string idempotencyKey, WebServerAdmission admission, CancellationToken cancellationToken);
    Task<WebServerOperationDto?> ReloadAsync(string instanceId, string idempotencyKey, WebServerAdmission admission, CancellationToken cancellationToken);
    Task<IReadOnlyList<WebServerSiteDto>?> ListSitesAsync(string instanceId, CancellationToken cancellationToken);
    Task<WebServerSiteDto?> UpsertSiteAsync(string instanceId, UpsertWebServerSiteRequest request, CancellationToken cancellationToken);
    Task<bool?> DeleteSiteAsync(string instanceId, string siteId, DeleteWebServerSiteRequest request, CancellationToken cancellationToken);
}

using System.Net;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Protocol.Installations;

namespace RelaxKonOS.AppSDK;

/// <summary>A web server operation rejected with a stable problem code.</summary>
public sealed class WebServerApiException(string problemCode, HttpStatusCode statusCode)
    : HttpRequestException(problemCode, null, statusCode)
{
    public string ProblemCode { get; } = problemCode;
}

/// <summary>
/// Client-side facade for the host-global web server API. Discovery and read are stateless;
/// integrate/reload start long-running operations tracked by an operation id.
/// </summary>
public interface IServerWebServers
{
    Task<IReadOnlyList<NginxRetainedInventory>> ListRetainedNginxAsync(CancellationToken token = default);
    Task<NginxRetainedReview> ReviewRetainedNginxAsync(Guid id, CancellationToken token = default);
    Task<NginxRetainedAuthorization> AuthorizeRetainedNginxAsync(Guid id, AuthorizeNginxRetention request, CancellationToken token = default);
    Task<bool> RevokeRetainedNginxAsync(RevokeNginxRetention request, CancellationToken token = default);
    Task<NginxRetainedRemovalReceipt?> GetRetainedNginxReceiptAsync(string plan, CancellationToken token = default);
    Task<CurrentNginxDto> GetCurrentNginxAsync(CancellationToken cancellationToken = default);
    Task<CurrentNginxDto> SelectCurrentNginxAsync(CurrentNginxDto request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WebServerDto>> DiscoverAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WebServerDto>> ListAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WebServerIntegrationCandidateDto>> ListIntegrationCandidatesAsync(CancellationToken cancellationToken = default);
    Task<WebServerStatusDto?> GetStatusAsync(string id, CancellationToken cancellationToken = default);
    Task<WebServerConfigTestResultDto?> TestConfigurationAsync(string id, CancellationToken cancellationToken = default);
    Task<WebServerInstallCatalogDto?> GetManagedInstallCatalogAsync(CancellationToken cancellationToken = default);
    Task<WebServerInstallDownloadDto?> GetManagedInstallDownloadAsync(string version, CancellationToken cancellationToken = default);
    Task<WebServerOperationDto?> IntegrateCandidateAsync(string candidateId, IntegrateWebServerRequest request, CancellationToken cancellationToken = default);
    Task<WebServerOperationDto?> ApplyLifecycleAsync(string id, WebServerLifecycleAction action, CancellationToken cancellationToken = default);
    Task<WebServerOperationDto?> ReloadAsync(string id, CancellationToken cancellationToken = default);
    Task<WebServerOperationDto?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
    Task<WebServerOperationDto?> CancelOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
    Task<NginxPublicationRecords?> ListPublicationsAsync(string id, CancellationToken cancellationToken = default);
    Task<NginxPublicationReview?> PreviewPublicationAsync(string id, NginxPublicationIntent request, CancellationToken cancellationToken = default);
    Task<NginxPublicationReceipt?> GetPublicationReceiptAsync(string id, Guid operationId, CancellationToken cancellationToken = default);
    Task<NginxPublicationReceipt?> AcknowledgePublicationAsync(string id, Guid operationId, AcknowledgeNginxPublication request, CancellationToken cancellationToken = default);
    Task<NginxPublicationResult?> CommitPublicationAsync(string id, NginxPublicationCommit request, CancellationToken cancellationToken = default);
}

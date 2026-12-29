using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.WebServers;

/// <summary>Host-global Web Server API routes. Consumers must not duplicate these strings.</summary>
public static class WebServerApiRoutes
{
    private const string V1 = RelaxKonOsEndpoints.ApiVersionPrefix;
    public const string WebServers = $"/{V1}/webservers";
    public const string Retained = "/nginx/retained";
    public const string RetainedInventory = WebServers + Retained;
    public const string RetainedReview = Retained + "/{id:guid}/uninstall/review";
    public const string RetainedAuthorize = Retained + "/{id:guid}/uninstall/authorize";
    public const string RetainedRevoke = Retained + "/uninstall/revoke";
    public const string RetainedReceipt = Retained + "/uninstall/receipts/{plan}";
    public static bool IsRetainedAuthorization(string? id) =>
        id is { Length: 101 } && id.StartsWith("ngx-", StringComparison.Ordinal) && id[36] == '-' &&
        id[4..36].All(char.IsAsciiHexDigitLower) && id[37..].All(char.IsAsciiHexDigitLower);
    public const string Native = WebServers + "/native";
    public const string NativeDiscover = Native + DiscoverPattern;
    public const string NativeById = Native + ByIdPattern;
    public const string NativeSites = Native + SitesPattern;
    public const string NativeSiteById = Native + SiteByIdPattern;
    public const string NativeOperations = Native + "/operations/{operationId}";
    public const string CurrentNginx = $"{WebServers}/current-nginx";
    public const string CurrentNginxPattern = "/current-nginx";
    public const string CollectionPattern = "";
    public const string Discover = $"{WebServers}/discover";
    public const string DiscoverPattern = "/discover";
    public const string ManagedInstallCatalog = $"{WebServers}/managed/catalog";
    public const string ManagedInstallCatalogPattern = "/managed/catalog";
    public const string ManagedInstallDownload = $"{WebServers}/managed/download";
    public const string ManagedInstallDownloadPattern = "/managed/download";
    public const string ById = $"{WebServers}/{{id}}";
    public const string ByIdPattern = "/{id}";
    public const string Status = $"{WebServers}/{{id}}/status";
    public const string StatusPattern = "/{id}/status";
    public const string TestConfiguration = $"{WebServers}/{{id}}/config/test";
    public const string TestConfigurationPattern = "/{id}/config/test";
    public const string IntegrationCandidates = $"{WebServers}/integration-candidates";
    public const string IntegrationCandidatesPattern = "/integration-candidates";
    public const string IntegrateCandidate = $"{IntegrationCandidates}/{{candidateId}}/integrate";
    public const string IntegrateCandidatePattern = "/integration-candidates/{candidateId}/integrate";
    public const string Lifecycle = $"{WebServers}/{{id}}/lifecycle/{{action}}";
    public const string LifecyclePattern = "/{id}/lifecycle/{action}";
    public const string Reload = $"{WebServers}/{{id}}/reload";
    public const string ReloadPattern = "/{id}/reload";
    public const string Publications = $"{WebServers}/{{id}}/publication-records";
    public const string PublicationReview = Publications + "/preview";
    public const string PublicationCommit = Publications + "/commit";
    public const string PublicationReceipt = Publications + "/operations/{operationId}";
    public const string SiteDirectory = NativeSites + "/directory-reference";
    public const string SiteDirectoryPattern = SitesPattern + "/directory-reference";
    public const string SitePreview = NativeSites + "/preview";
    public const string SitePreviewPattern = SitesPattern + "/preview";
    public const string SitesPattern = "/{id}/sites";
    public const string SiteByIdPattern = "/{id}/sites/{siteId}";
    public const string Operations = $"{WebServers}/operations/{{operationId}}";
    public const string OperationsPattern = "/operations/{operationId:guid}";
    public const string CompensateIntegrationPattern = OperationsPattern + "/compensate-integration";
    public const string CompensateWebRootPattern = OperationsPattern + "/compensate-webroot";
    public const string CancelOperation = $"{WebServers}/operations/{{operationId}}/cancel";
    public const string CancelOperationPattern = "/operations/{operationId:guid}/cancel";
}

public sealed record NginxRetainedRecovery(string OriginalPlanId, string Digest, bool ReceiptCommitted);
public sealed record NginxRetainedInventory(Guid Id, string Revision, int Files, int Directories, long Bytes,
    NginxRetainedRecovery? Recovery);
public sealed record NginxRetainedReview(string PlanId, NginxRetainedInventory Target, long ExpiresUnixSeconds, string Proof);
public sealed record AuthorizeNginxRetention(NginxRetainedReview Review, bool Confirmed);
public sealed record NginxRetainedAuthorization(string PlanId, Guid Id, string AuthorizationId, DateTimeOffset ExpiresAt);
public sealed record RevokeNginxRetention(string AuthorizationId);
public sealed record NginxRetainedRemovalReceipt(string PlanId, Guid Id, string Revision);

using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.ApplicationDeployments;

/// <summary>
/// Application deployment routes. Absolute constants are what a client uses; the relative
/// <c>Pattern</c> constants are what the server maps inside <see cref="Root"/>.
/// </summary>
public static class ApplicationDeploymentApiRoutes
{
    private const string V1 = RelaxKonOsEndpoints.ApiVersionPrefix;

    public const string Root = "/" + V1 + "/application-deployments";

    public const string Templates = Root + "/templates";
    public const string TemplatesPattern = "/templates";

    /// <summary>Purpose-oriented, versioned application templates (distinct from runtime templates).</summary>
    public const string Catalog = Root + "/catalog";
    public const string CatalogInstall = Catalog + "/install";
    public const string CatalogPattern = "/catalog";
    public const string CatalogTemplatePattern = "/catalog/{templateId}/{templateVersion}";
    public const string CatalogTopologyPattern = "/catalog/{templateId}/{templateVersion}/topology";
    public const string CatalogInstallPattern = "/catalog/install";

    /// <summary>Recent selectable tags for a public image repository.</summary>
    public const string ImageTags = Root + "/image-tags";
    public const string ImageTagsPattern = "/image-tags";

    public const string Applications = Root + "/applications";
    /// <summary>Relative pattern for the same collection. A route group already carries <see cref="Root"/>,
    /// so the server must map this constant: mapping the absolute <see cref="Applications"/> inside the group
    /// yields a doubled prefix (see RelaxKonOS.Protocol.md §5).</summary>
    public const string ApplicationsPattern = "/applications";
    public const string ApplicationPattern = "/applications/{applicationId:guid}";
    /// <summary>Creates an application record. Deploying is a separate, idempotent operation.</summary>
    public const string CreateApplication = Applications;
    public const string RevisionsPattern = "/applications/{applicationId:guid}/revisions";
    public const string OperationsPattern = "/applications/{applicationId:guid}/operations";
    public const string LogsPattern = "/applications/{applicationId:guid}/logs";
    public const string DeployPattern = "/applications/{applicationId:guid}/deploy";
    public const string CatalogUpdatePattern = "/applications/{applicationId:guid}/catalog-update";
    public const string RollbackPattern = "/applications/{applicationId:guid}/rollback";
    public const string RetainedVolumesPattern = "/catalog-removal/volumes";
    public const string RetainedVolumes = Root + RetainedVolumesPattern;
    private const string RetainedVolumePattern = RetainedVolumesPattern + "/{applicationId:guid}/{key}";
    public const string RetainedVolumeReviewPattern = RetainedVolumePattern + "/review";
    public const string RetainedVolumeApplyPattern = RetainedVolumePattern + "/apply";
    public const string RetainedVolumeReceiptPattern = RetainedVolumePattern + "/receipts/{planId}";

    private static string RetainedVolume(Guid id, string key) => $"{RetainedVolumes}/{id:D}/{Uri.EscapeDataString(key)}";
    public static string RetainedVolumeReview(Guid id, string key) => RetainedVolume(id, key) + "/review";
    public static string RetainedVolumeApply(Guid id, string key) => RetainedVolume(id, key) + "/apply";
    public static string RetainedVolumeReceipt(Guid id, string key, string planId) =>
        RetainedVolume(id, key) + "/receipts/" + Uri.EscapeDataString(planId);

    public const string CatalogUninstallReviewPattern = "/applications/{applicationId:guid}/catalog-removal/uninstall/review";
    public const string CatalogUninstallAuthorizePattern = "/applications/{applicationId:guid}/catalog-removal/uninstall/authorize";
    public const string CatalogUninstallRevoke = Root + CatalogUninstallRevokePattern;
    public const string CatalogUninstallRevokePattern = "/catalog-removal/uninstall/revoke";
    public static bool IsCatalogUninstallAuthorization(string? id) => id is { Length: 101 } && id[36] == '-' &&
        id.StartsWith("dpl-", StringComparison.Ordinal) && id[4..36].All(char.IsAsciiHexDigitLower) &&
        id[37..].All(char.IsAsciiHexDigitLower);

    public const string CatalogRemovalReviewPattern = "/applications/{applicationId:guid}/catalog-removal/review";
    public const string CatalogRemovalApplyPattern = "/applications/{applicationId:guid}/catalog-removal/apply";
    public const string CatalogRemovalReceiptPattern = "/applications/{applicationId:guid}/catalog-removal/receipts/{planId}";
    public const string CatalogReinstallPattern = "/applications/{applicationId:guid}/catalog-reinstall";
    public const string StartPattern = "/applications/{applicationId:guid}/start";
    public const string StopPattern = "/applications/{applicationId:guid}/stop";
    public const string RestartPattern = "/applications/{applicationId:guid}/restart";
    public const string OperationPattern = "/operations/{operationId:guid}";
    public const string CancelOperationPattern = "/operations/{operationId:guid}/cancel";
    /// <summary>Bounded output of the step that produced an operation's outcome. It is a separate read
    /// from the operation itself so a listing never carries build output it does not need.</summary>
    public const string OperationLogsPattern = "/operations/{operationId:guid}/logs";
    public const string ActiveOperationPattern = "/operations/active";

    /// <summary>Bounded archive upload into the server-owned staging area.</summary>
    public const string Uploads = Root + "/uploads";
    /// <summary>Registers an already-present server file (for example one chosen in RemoteExplorer).</summary>
    public const string FileReferences = Root + "/file-references";

    public const string UploadPattern = "/uploads";
    public const string FileReferencePattern = "/file-references";

    public static string Application(Guid applicationId) => $"{Applications}/{applicationId:D}";
    public static string Revisions(Guid applicationId) => $"{Applications}/{applicationId:D}/revisions";
    public static string ApplicationOperations(Guid applicationId) => $"{Applications}/{applicationId:D}/operations";
    public static string Logs(Guid applicationId) => $"{Applications}/{applicationId:D}/logs";
    public static string Deploy(Guid applicationId) => $"{Applications}/{applicationId:D}/deploy";
    public static string CatalogUpdate(Guid applicationId) => $"{Applications}/{applicationId:D}/catalog-update";
    public static string CatalogTopology(string templateId, string templateVersion, int hostPort) =>
        $"{Catalog}/{Uri.EscapeDataString(templateId)}/{Uri.EscapeDataString(templateVersion)}/topology?hostPort={hostPort.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
    public static string Rollback(Guid applicationId) => $"{Applications}/{applicationId:D}/rollback";
    public static string CatalogUninstallReview(Guid id) => $"{Application(id)}/catalog-removal/uninstall/review";
    public static string CatalogUninstallAuthorize(Guid id) => $"{Application(id)}/catalog-removal/uninstall/authorize";
    public static string CatalogRemovalReview(Guid applicationId) => $"{Application(applicationId)}/catalog-removal/review";
    public static string CatalogRemovalApply(Guid applicationId) => $"{Application(applicationId)}/catalog-removal/apply";
    public static string CatalogRemovalReceipt(Guid applicationId, string planId) => $"{Application(applicationId)}/catalog-removal/receipts/{Uri.EscapeDataString(planId)}";
    public static string CatalogReinstall(Guid applicationId) => $"{Applications}/{applicationId:D}/catalog-reinstall";
    public static string Start(Guid applicationId) => $"{Applications}/{applicationId:D}/start";
    public static string Stop(Guid applicationId) => $"{Applications}/{applicationId:D}/stop";
    public static string Restart(Guid applicationId) => $"{Applications}/{applicationId:D}/restart";
    public static string Operation(Guid operationId) => $"{Root}/operations/{operationId:D}";
    public static string Cancel(Guid operationId) => Operation(operationId) + "/cancel";
    public static string OperationLogs(Guid operationId) => Operation(operationId) + "/logs";
    public static string ActiveOperation() => $"{Root}/operations/active";
}

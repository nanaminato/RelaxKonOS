using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.BackupRecovery;

public static class BackupRecoveryApiRoutes
{
    public const string Root = "/" + RelaxKonOsEndpoints.ApiVersionPrefix + "/backup-recovery";
    public const string ExportDeploymentPattern = "/applications/{applicationId:guid}/export-descriptor";
    public const string RestoreDeploymentPattern = "/applications/{applicationId:guid}/restore-descriptor";
    public static string ExportDeployment(Guid applicationId) => Root + $"/applications/{applicationId:D}/export-descriptor";
    public static string RestoreDeployment(Guid applicationId) => Root + $"/applications/{applicationId:D}/restore-descriptor";
    public const string AvailabilityPattern = "/availability";
    public const string CreateDefinitionPattern = "/applications/{applicationId:guid}/definition-backups";
    public const string DefinitionBackupRequestPattern = "/applications/{applicationId:guid}/definition-backup-request";
    public const string ApplicationBackupsPattern = "/applications/{applicationId:guid}/backups";
    public const string BackupPattern = "/backups/{backupId:guid}";
    public const string UninstallReviewPattern = BackupPattern + "/uninstall/review";
    public const string UninstallAuthorizePattern = BackupPattern + "/uninstall/authorize";
    public const string UninstallRevokePattern = "/uninstall/authorizations/{authorizationId}";
    public static string UninstallReview(Guid id) => Backup(id) + "/uninstall/review";
    public static string UninstallAuthorize(Guid id) => Backup(id) + "/uninstall/authorize";
    public static bool IsUninstallAuthorizationId(string? id) => id is { Length: 101 } && id[36] == '-' &&
        id.StartsWith("bdf-", StringComparison.Ordinal) && id[4..36].All(char.IsAsciiHexDigitLower)
        && id[37..].All(char.IsAsciiHexDigitLower);
    public static string UninstallRevoke(string id) => IsUninstallAuthorizationId(id)
        ? Root + "/uninstall/authorizations/" + id : throw new ArgumentException(null, nameof(id));
    public const string RemovalReviewPattern = BackupPattern + "/removal/review";
    public const string RemovalApplyPattern = BackupPattern + "/removal/apply";
    public const string RemovalReceiptPattern = BackupPattern + "/removal/receipts/{planId}";
    public static string RemovalReview(Guid id) => Backup(id) + "/removal/review";
    public static string RemovalApply(Guid id) => Backup(id) + "/removal/apply";
    public static string RemovalReceipt(Guid id, string planId) => Backup(id) + "/removal/receipts/" + Uri.EscapeDataString(planId);
    public const string PreflightPattern = "/backups/{backupId:guid}/restore-preflight";
    public const string RestoreDefinitionPattern = "/backups/{backupId:guid}/restore-definition";
    public static string DefinitionBackup(Guid applicationId) => Root + "/applications/" + applicationId.ToString("D") + "/definition-backups";
    public static string DefinitionBackupRequest(Guid applicationId) => Root + "/applications/" + applicationId.ToString("D") + "/definition-backup-request";
    public static string ApplicationBackups(Guid applicationId) => Root + $"/applications/{applicationId:D}/backups";
    public static string Backup(Guid backupId) => Root + "/backups/" + backupId.ToString("D");
    public static string RestorePreflight(Guid backupId) => Root + "/backups/" + backupId.ToString("D") + "/restore-preflight";
    public static string RestoreDefinition(Guid backupId) => Root + "/backups/" + backupId.ToString("D") + "/restore-definition";
}

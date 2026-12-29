using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Certificates;

public static class CertificateApiRoutes
{
    private const string V1 = RelaxKonOsEndpoints.ApiVersionPrefix;
    public const string Certificates = $"/{V1}/certificates";
    public const string RenewalRuns = $"{Certificates}/renewal-runs";
    public const string RenewalRunsPattern = "/renewal-runs";
    public const string RenewalHistory = $"{Certificates}/{{id}}/renewal-history";
    public const string RenewalHistoryPattern = "/{id:guid}/renewal-history";
    public const string CollectionPattern = "";
    public const string Preflight = $"{Certificates}/preflight";
    public const string PreflightPattern = "/preflight";
    public const string ById = $"{Certificates}/{{id}}";
    public const string ByIdPattern = "/{id:guid}";
    public const string Request = Certificates;
    public const string SelfSigned = $"{Certificates}/self-signed";
    public const string SelfSignedPattern = "/self-signed";
    public const string Renew = $"{Certificates}/{{id}}/renew";
    public const string RenewPattern = "/{id:guid}/renew";
    public const string Deploy = $"{Certificates}/{{id}}/deployments/kestrel";
    public const string DeployPattern = "/{id:guid}/deployments/kestrel";
    public const string Revoke = $"{Certificates}/{{id}}/revoke";
    public const string RevokePattern = "/{id:guid}/revoke";
    public const string UninstallReviewPattern = "/{id:guid}/uninstall/review";
    public const string UninstallAuthorizePattern = "/{id:guid}/uninstall/authorize";
    public const string UninstallRevokePattern = "/uninstall/revoke";
    public const string UninstallReceiptPattern = "/uninstall/receipts/{planId}";
    public static string UninstallReview(Guid id) => $"{Certificates}/{id:D}/uninstall/review";
    public static string UninstallAuthorize(Guid id) => $"{Certificates}/{id:D}/uninstall/authorize";
    public const string UninstallRevoke = Certificates + UninstallRevokePattern;
    public static string UninstallReceipt(string planId) => RelaxKonOS.Protocol.Browser.BrowserApiRoutes.IsRemovalPlanId(planId)
        ? $"{Certificates}/uninstall/receipts/{planId}" : throw new ArgumentException(nameof(planId));

    public static bool IsUninstallAuthorization(string? value) =>
        value is { Length: 101 } && value.StartsWith("crt-", StringComparison.Ordinal) && value[36] == '-' &&
        value[4..36].All(char.IsAsciiHexDigitLower) && value[37..].All(char.IsAsciiHexDigitLower);

    public const string DeletePattern = "/{id:guid}";
    public const string Operations = $"{Certificates}/operations/{{operationId}}";
    public const string OperationsPattern = "/operations/{operationId:guid}";
    public const string ObserveOrder = $"{Certificates}/operations/{{operationId}}/acme-order";
    public const string ObserveOrderPattern = "/operations/{operationId:guid}/acme-order";
    public const string VerifyOrderCertificatePattern = ObserveOrderPattern + "/certificate";
    public const string PlanKestrelRecoveryPattern = VerifyOrderCertificatePattern + "/kestrel-plan";
    public const string ApplyKestrelRecoveryPattern = VerifyOrderCertificatePattern + "/kestrel-recovery";
    public const string CancelOperation = $"{Certificates}/operations/{{operationId}}/cancel";
    public const string CancelOperationPattern = "/operations/{operationId:guid}/cancel";
}

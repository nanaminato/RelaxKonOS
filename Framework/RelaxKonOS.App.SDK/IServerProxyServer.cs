using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.ProxyServer;

namespace RelaxKonOS.AppSDK;

public interface IServerProxyServer
{
    Task<ProxyServerSnapshot> ReadAsync(CancellationToken cancellationToken);
    Task<ProxyServerStatus> StatusAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ProxyServerRuntimeRelease>> ReleasesAsync(CancellationToken cancellationToken);
    Task<ProxyServerValidation> ValidateAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ProxyServerExportFormatOption>> ExportFormatsAsync(Guid credentialId, CancellationToken cancellationToken);
    Task<ProxyServerExport> ExportAsync(Guid credentialId, string format, CancellationToken cancellationToken);
    Task<ProxyServerSubscriptionIssued> IssueSubscriptionAsync(IssueProxyServerSubscription request, CancellationToken cancellationToken);
    Task<ProxyOperationAcceptedDto> SaveConfigurationAsync(SaveProxyServerConfiguration request, string key, CancellationToken cancellationToken);
    Task<ProxyOperationAcceptedDto> SavePrincipalAsync(SaveProxyServerPrincipal request, string key, CancellationToken cancellationToken);
    Task<ProxyOperationAcceptedDto> DeletePrincipalAsync(Guid id, DeleteProxyServerRecord request, string key, CancellationToken cancellationToken);
    Task<ProxyOperationAcceptedDto> DeleteSubscriptionAsync(Guid id, DeleteProxyServerRecord request, string key, CancellationToken cancellationToken);
    Task<ProxyOperationAcceptedDto> SaveCredentialAsync(ProxyServerCredentialRequest request, string key, CancellationToken cancellationToken);
    Task<ProxyOperationAcceptedDto> RotateCredentialAsync(Guid id, ProxyServerCredentialRotation request, string key, CancellationToken cancellationToken);
    Task<InboundCredentialReview> ReviewCredentialUninstallAsync(Guid id, CancellationToken ct);
    Task<InboundCredentialAuthorization> AuthorizeCredentialUninstallAsync(AuthorizeInboundCredential request, CancellationToken ct);
    Task<bool> RevokeCredentialUninstallAsync(RevokeInboundCredential request, CancellationToken ct);
    Task<InboundPrincipalReview> ReviewPrincipalUninstallAsync(Guid id, CancellationToken ct);
    Task<InboundPrincipalAuthorization> AuthorizePrincipalUninstallAsync(AuthorizeInboundPrincipal request, CancellationToken ct);
    Task<bool> RevokePrincipalUninstallAsync(RevokeInboundPrincipal request, CancellationToken ct);

    Task<InboundSubscriptionReview> ReviewSubscriptionUninstallAsync(Guid id, CancellationToken ct);
    Task<InboundSubscriptionAuthorization> AuthorizeSubscriptionUninstallAsync(AuthorizeInboundSubscription request, CancellationToken ct);
    Task<bool> RevokeSubscriptionUninstallAsync(RevokeInboundSubscription request, CancellationToken ct);

    Task<InboundRetirementReview> ReviewRetirementUninstallAsync(CancellationToken ct);
    Task<InboundRetirementAuthorization> AuthorizeRetirementUninstallAsync(ConfirmInboundRetirement request, CancellationToken ct);
    Task<bool> RevokeRetirementUninstallAsync(RevokeInboundRetirement request, CancellationToken ct);
    Task<InboundRetirementReview> ReviewRetirementAsync(CancellationToken ct);
    Task<InboundRetirementReceipt> ConfirmRetirementAsync(ConfirmInboundRetirement request, CancellationToken ct);
    Task<InboundRetirementReceipt> ReadRetirementReceiptAsync(string planId, CancellationToken ct);
    Task<InboundDraftReview> ReviewDraftUninstallAsync(Guid id, CancellationToken ct);
    Task<InboundDraftAuthorization> AuthorizeDraftUninstallAsync(AuthorizeInboundDraft request, CancellationToken ct);
    Task<bool> RevokeDraftUninstallAsync(RevokeInboundDraft request, CancellationToken ct);
    Task<ProxyOperationAcceptedDto> DeleteCredentialAsync(Guid id, DeleteProxyServerRecord request, string key, CancellationToken cancellationToken);
    Task<ProxyOperationAcceptedDto> ApplyAsync(string key, CancellationToken cancellationToken);
    Task<ProxyOperationAcceptedDto> RollbackAsync(string key, CancellationToken cancellationToken);
    Task<ProxyOperationAcceptedDto> RunLifecycleAsync(ProxyServerAction action, string key, CancellationToken cancellationToken);
    Task<ProxyOperationAcceptedDto> RevokeSubscriptionAsync(Guid id, string key, CancellationToken cancellationToken);
    Task<ProxyOperationDto> OperationAsync(Guid id, CancellationToken cancellationToken);
}

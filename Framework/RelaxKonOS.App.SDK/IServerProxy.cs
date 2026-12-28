using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.ManagedRuntimes;

namespace RelaxKonOS.AppSDK;

public interface IServerProxy
{
    Task<ProxyOverviewDto> GetOverviewAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ProxyProfileDto>> ListProfilesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ProxySubscriptionDto>> ListSubscriptionsAsync(CancellationToken cancellationToken = default);
    Task<ProxySubscriptionDownloadOptionsDto> GetSubscriptionDownloadOptionsAsync(CancellationToken cancellationToken = default);
    Task<ProxySubscriptionDto> ImportSubscriptionAsync(ImportProxySubscriptionRequest request, CancellationToken cancellationToken = default);
    Task<ProxySubscriptionBackup> BackupSubscriptionAsync(Guid subscriptionId, CancellationToken cancellationToken = default);
    Task<ProxySubscriptionDto> RestoreSubscriptionAsync(RestoreProxySubscriptionRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<OrphanedProxySubscription>> ListOrphanedSubscriptionsAsync(CancellationToken cancellationToken = default);
    Task<ProfileRemovalReview> ReviewProfileUninstallAsync(Guid profileId, CancellationToken cancellationToken = default);
    Task<ProxyUninstallAuthorization> AuthorizeProfileUninstallAsync(Guid profileId, ProfileRemovalRequest request, CancellationToken cancellationToken = default);
    Task<SubscriptionRemovalReview> ReviewSubscriptionUninstallAsync(Guid subscriptionId, CancellationToken cancellationToken = default);
    Task<ProxyUninstallAuthorization> AuthorizeSubscriptionUninstallAsync(Guid subscriptionId, SubscriptionRemovalRequest request, CancellationToken cancellationToken = default);
    Task RevokeUninstallAuthorizationAsync(string authorizationId, CancellationToken cancellationToken = default);

    Task<SubscriptionRemovalReview> ReviewSubscriptionRemovalAsync(Guid subscriptionId, CancellationToken cancellationToken = default);
    Task<SubscriptionRemovalReceipt> RemoveSubscriptionAsync(Guid subscriptionId, SubscriptionRemovalRequest request, CancellationToken cancellationToken = default);
    Task<SubscriptionRemovalReceipt> GetSubscriptionRemovalReceiptAsync(string planId, CancellationToken cancellationToken = default);
    Task<ProxySubscriptionContentDto> GetSubscriptionContentAsync(Guid subscriptionId, CancellationToken cancellationToken = default);
    Task<ProxyOperationAcceptedDto> RefreshAllSubscriptionsAsync(CancellationToken cancellationToken = default);
    Task<ProxyOperationAcceptedDto> ActivateSubscriptionAsync(Guid subscriptionId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ProxyGroupDto>> ListGroupsAsync(CancellationToken cancellationToken = default);
    Task<ProxyControllerConfigurationDto> GetControllerConfigurationAsync(CancellationToken cancellationToken = default);
    Task SetRoutingModeAsync(ProxyRoutingMode mode, CancellationToken cancellationToken = default);
    Task<ProxyDelayDto> TestProxyDelayAsync(string groupName, string proxyName, TestProxyDelayRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ProxyConnectionDto>> ListConnectionsAsync(CancellationToken cancellationToken = default);
    Task<ProxyTrafficDto> GetTrafficAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ProxyLogEntryDto>> ListLogsAsync(int limit = 200, CancellationToken cancellationToken = default);
    Task<ProxySettingsDto> GetSettingsAsync(CancellationToken cancellationToken = default);
    Task UpdateSettingsAsync(UpdateProxySettingsRequest request, CancellationToken cancellationToken = default);
    Task<RuntimeResourceSnapshot> GetResourcesAsync(CancellationToken cancellationToken = default);
    Task<RuntimeResourceReport> PrepareResourcesAsync(CancellationToken cancellationToken = default);
    Task<ProxyRuntimeDto> GetRuntimeAsync(CancellationToken cancellationToken = default);
    Task<ProxyOperationDto?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
    Task<ProxyOperationAcceptedDto> LifecycleAsync(ProxyLifecycleAction action, CancellationToken cancellationToken = default);
    Task<ProxyOperationAcceptedDto> EnableTunAsync(Guid profileId, CancellationToken cancellationToken = default);
    Task<ProxyOperationAcceptedDto> DisableTunAsync(CancellationToken cancellationToken = default);
    Task<ProxyOperationAcceptedDto> EmergencyDisableTunAsync(CancellationToken cancellationToken = default);
    Task<ProxyProfileDto> CreateProfileAsync(string name, string engineId, CancellationToken cancellationToken = default);
    Task<ProfileRemovalReview> ReviewProfileRemovalAsync(Guid profileId, CancellationToken cancellationToken = default);
    Task<ProfileRemovalReceipt> RemoveProfileAsync(Guid profileId, ProfileRemovalRequest request, CancellationToken cancellationToken = default);
    Task<ProfileRemovalReceipt> GetProfileRemovalReceiptAsync(string planId, CancellationToken cancellationToken = default);
    Task<ProxyProfileDto> ActivateProfileAsync(Guid profileId, CancellationToken cancellationToken = default);
    Task SelectGroupAsync(string groupName, string proxy, CancellationToken cancellationToken = default);
    Task CloseConnectionAsync(string connectionId, CancellationToken cancellationToken = default);
}

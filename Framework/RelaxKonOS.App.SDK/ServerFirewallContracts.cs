using RelaxKonOS.Protocol.Firewall;

namespace RelaxKonOS.AppSDK;

/// <summary>The client stopped before sending the approved change.</summary>
public sealed class FirewallNotSubmittedException(Exception cause)
    : UnauthorizedAccessException("The firewall change was not submitted.", cause);

/// <summary>Scoped physical rules for the observation host. No numbered mutation interface.</summary>
public interface IServerFirewallObservation
{
    bool CanManage { get; }
    Task<FirewallPolicyObservation> ObservePolicyAsync(CancellationToken cancellationToken = default);
    Task<FirewallPolicyReviewResult> PreviewPolicyAsync(FirewallPolicyIntent intent, CancellationToken cancellationToken = default);
    Task<FirewallReceipt> ApplyPolicyAsync(Guid operationId, FirewallPolicyReviewResult preview, CancellationToken cancellationToken = default);
    Task<FirewallReceipt> GetPolicyOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
    Task<FirewallRuleSet> ObserveRulesAsync(CancellationToken cancellationToken = default);
    Task<FirewallRulePreview> PreviewRuleChangeAsync(FirewallRuleChange change, CancellationToken cancellationToken = default);
    Task<FirewallReceipt> ApplyRuleChangeAsync(Guid operationId, FirewallRulePreview preview, CancellationToken cancellationToken = default);
    Task<FirewallReceipt> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
}

public interface IServerFirewall
{
    Task<FirewallStatusDto> GetStatusAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FirewallRuleDto>> ListRulesAsync(CancellationToken cancellationToken = default);
    Task<FirewallOperationResult> SetEnabledAsync(UpdateFirewallEnabledRequest request, CancellationToken cancellationToken = default);
    Task<FirewallOperationResult> SetDefaultsAsync(UpdateFirewallDefaultsRequest request, CancellationToken cancellationToken = default);
    Task<FirewallOperationResult> CreateRuleAsync(CreateFirewallRuleRequest request, CancellationToken cancellationToken = default);
    Task<FirewallOperationResult> UpdateRuleAsync(int number, UpdateFirewallRuleRequest request, CancellationToken cancellationToken = default);
    Task<FirewallOperationResult> DeleteRuleAsync(int number, CancellationToken cancellationToken = default);
}

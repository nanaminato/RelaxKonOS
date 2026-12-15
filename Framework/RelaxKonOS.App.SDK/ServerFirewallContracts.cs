using RelaxKonOS.Protocol.Firewall;

namespace RelaxKonOS.AppSDK;

/// <summary>Scoped physical rules for the observation host. No numbered mutation interface.</summary>
public interface IServerFirewallObservation
{
    Task<FirewallRuleSet> ObserveRulesAsync(CancellationToken cancellationToken = default);
    Task<FirewallRulePreview> PreviewRuleChangeAsync(FirewallRuleChange change, CancellationToken cancellationToken = default);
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

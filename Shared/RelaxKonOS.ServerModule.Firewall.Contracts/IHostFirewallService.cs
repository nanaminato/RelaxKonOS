using RelaxKonOS.Protocol.Firewall;

namespace RelaxKonOS.ServerModule.Firewall.Contracts;

/// <summary>
/// Narrow host firewall boundary. Implementations accept only validated, structured firewall options;
/// callers can never provide a shell command or arbitrary command arguments.
/// </summary>
public interface IHostFirewallService
{
    Task<FirewallStatusDto> GetStatusAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<FirewallRuleDto>> ListRulesAsync(CancellationToken cancellationToken);
    Task<FirewallOperationResult> SetEnabledAsync(bool enabled, CancellationToken cancellationToken);
    Task<FirewallOperationResult> SetDefaultsAsync(string incomingPolicy, string outgoingPolicy, CancellationToken cancellationToken);
    Task<FirewallOperationResult> CreateRuleAsync(CreateFirewallRuleRequest request, CancellationToken cancellationToken);
    Task<FirewallOperationResult> UpdateRuleAsync(int number, UpdateFirewallRuleRequest request, CancellationToken cancellationToken);
    Task<FirewallOperationResult> DeleteRuleAsync(int number, CancellationToken cancellationToken);
}

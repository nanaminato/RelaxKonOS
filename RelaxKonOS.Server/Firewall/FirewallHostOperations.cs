using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.ServerModule.Firewall.Contracts;

namespace RelaxKonOS.Server.Firewall;

/// <summary>Only the Core can map a closed Firewall request to its privileged transport.</summary>
internal sealed class FirewallHostOperations(IPrivilegedOperationTransport transport) : IFirewallHostOperations
{
    public async Task<FirewallHostResult> ExecuteAsync(FirewallHostRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var operation = request.Operation switch
        {
            FirewallHostOperation.UfwStatus => PrivilegedOperationKind.FirewallUfwStatus,
            FirewallHostOperation.WindowsObserveRules => PrivilegedOperationKind.FirewallObserveWindowsRules,
            _ => throw new InvalidOperationException("Unsupported Firewall Host operation."),
        };
        if (operation != PrivilegedOperationKind.FirewallUfwStatus && request.FirewallNumberedStatus != null)
            return new FirewallHostResult(false, ProblemCode: PrivilegedProblemCode.InvalidRequest);
        var result = await transport.ExecuteAsync(new PrivilegedOperationRequest(operation,
            FirewallNumberedStatus: request.FirewallNumberedStatus), cancellationToken);
        return new FirewallHostResult(result.Success, result.OutputBase64, result.ProblemCode);
    }
}

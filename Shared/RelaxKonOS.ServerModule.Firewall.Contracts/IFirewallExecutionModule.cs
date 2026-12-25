using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.ServerModule.Firewall.Contracts;

/// <summary>Closed Firewall-only Host port. It cannot name file, service, package or arbitrary execution operations.</summary>
public interface IFirewallHostOperations
{
    Task<FirewallHostResult> ExecuteAsync(FirewallHostRequest request, CancellationToken cancellationToken);
}

public enum FirewallHostOperation
{
    UfwStatus, WindowsObserveRules,
}

public sealed record FirewallHostRequest(FirewallHostOperation Operation, bool? FirewallNumberedStatus = null);
public sealed record FirewallHostResult(bool Success, string? OutputBase64 = null, PrivilegedProblemCode ProblemCode = PrivilegedProblemCode.None);

public sealed record FirewallExecutionContext(HostPlatformKind Platform, IFirewallHostOperations Host);

public interface IWindowsFirewallObservation
{
    Task<RelaxKonOS.Protocol.Firewall.WindowsFirewallSnapshot> ObserveWindowsAsync(CancellationToken cancellationToken);
}

public interface IFirewallExecutionModule : IAsyncDisposable, IUfwObservation, IWindowsFirewallObservation { }

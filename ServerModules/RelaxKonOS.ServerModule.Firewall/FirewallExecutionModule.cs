using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.ServerModule.Firewall.Contracts;

namespace RelaxKonOS.ServerModule.Firewall;

/// <summary>Owns one request-only Firewall facade. Borrowed Host ports and external OS rules are never disposed here.</summary>
public sealed class FirewallExecutionModule : IFirewallExecutionModule
{
    private readonly LinuxUfwFirewallService? _linux;
    private readonly WindowsFirewallService? _windows;
    private bool _disposed;

    public FirewallExecutionModule(FirewallExecutionContext context)
    {
        if (context.Platform == HostPlatformKind.Linux) _linux = new(context.Host);
        if (context.Platform == HostPlatformKind.Windows) _windows = new(context.Host);
    }

    public Task<UfwSnapshot> ObserveUfwAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return (_linux ?? throw new PlatformNotSupportedException()).ObserveUfwAsync(ct);
    }

    public Task<WindowsFirewallSnapshot> ObserveWindowsAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return (_windows ?? throw new PlatformNotSupportedException()).ObserveWindowsAsync(ct);
    }

    public ValueTask DisposeAsync() { _disposed = true; return ValueTask.CompletedTask; }
}

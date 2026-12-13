using Avalonia.Threading;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Core.Applications;

namespace RelaxKonOS.Client.Apps.PortForwarding;

/// <summary>Windows share a process registry only for the lifetime of their original desktop identity.</summary>
internal sealed class PortForwardingHost : IDisposable
{
    private readonly record struct Owner(AuthSessionState State, string? Service, Guid? User, Guid? Workspace,
        Guid? Device, Guid? Login, long SshGeneration);

    private readonly object _gate = new();
    private readonly IAuthSession _session;
    private readonly SshDesktopSession _ssh;
    private readonly PortForwardingSettingsStore _settings;
    private readonly IAppPermissionManager _permissions;
    private readonly System.Threading.Timer _expiry;
    private int _checkPending;
    private PortForwardingService? _active;
    private Owner _owner;
    private bool _disposed;

    public PortForwardingHost(IAuthSession session, SshDesktopSession ssh, PortForwardingSettingsStore settings,
        IAppPermissionManager permissions)
    {
        (_session, _ssh, _settings, _permissions) = (session, ssh, settings, permissions);
        session.StateChanged += OnIdentityChanged;
        ssh.Connected += OnIdentityChanged;
        ssh.Disconnected += OnIdentityChanged;
        _expiry = new System.Threading.Timer(_ =>
        {
            if (Volatile.Read(ref _active)?.HasActivity == true && Interlocked.Exchange(ref _checkPending, 1) == 0)
                Dispatcher.UIThread.Post(CheckPermission);
        }, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    private Owner Capture() => new(_session.State, _session.ServiceId, _session.CurrentUser?.Id,
        _session.CurrentWorkspace?.Id, _session.CurrentDevice?.Id, _session.CurrentSession?.Id,
        _ssh.CaptureFileSource().Generation);

    public PortForwardingService Bind()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var owner = Capture();
            if (_active != null && _owner == owner) return _active;
            Retire();
            _owner = owner;
            return _active = new PortForwardingService(_session, _settings);
        }
    }

    private void OnIdentityChanged(object? sender, EventArgs args)
    {
        lock (_gate)
            if (_active != null && Capture() != _owner) Retire();
    }

    private void CheckPermission()
    {
        Interlocked.Exchange(ref _checkPending, 0);
        lock (_gate)
        {
            if (_active == null) return;
            if (_owner != Capture() || _active.HasActivity && !_permissions.IsGranted(
                new AppId("relaxkonos.port-forwarding"), AppPermissions.DesktopPortForwardingManage))
                Retire();
        }
    }

    private void Retire()
    {
        var old = _active;
        _active = null;
        old?.Dispose();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _session.StateChanged -= OnIdentityChanged;
            _ssh.Connected -= OnIdentityChanged;
            _ssh.Disconnected -= OnIdentityChanged;
            _expiry.Dispose();
            Retire();
        }
    }
}

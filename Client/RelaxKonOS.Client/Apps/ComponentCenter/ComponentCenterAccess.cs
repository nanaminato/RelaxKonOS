using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Client.Apps.ProxyServer;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Workspace;

namespace RelaxKonOS.Client.Apps.ComponentCenter;

/// <summary>Re-read local grants without prompting. A window and its typed clients belong to one transport/login.</summary>
public sealed class ComponentCenterAccess(IAuthSession session, IAppPermissionScope permissions,
    Func<string, long> revision, ProxyServerRuntimeViewModel runtime, Func<bool> supported, Action<bool> connection,
    IReadOnlyList<ProxyServerRuntimeViewModel>? additionalRuntimes = null)
{
    private readonly object? _login = session.CurrentSession;
    private readonly Guid? _actor = session.CurrentUser?.Id;
    private readonly Guid? _workspace = session.CurrentWorkspace?.Id;
    private readonly Guid? _device = session.CurrentDevice?.Id;
    private long? _readRevision, _manageRevision;
    private readonly string? _server = session.ServiceId;
    private readonly string? _address = session.EffectiveBaseUrl;
    /// <summary>Every component runtime shares the same host grants; none may keep a stale enablement.</summary>
    private readonly IReadOnlyList<ProxyServerRuntimeViewModel> _runtimes = additionalRuntimes is null
        ? [runtime] : [runtime, .. additionalRuntimes.Where(item => !ReferenceEquals(item, runtime))];

    public void Synchronize()
    {
        if (runtime.IsInvalidated) return;
        if (_login is null || _actor is null || !ReferenceEquals(_login, session.CurrentSession)
            || session.State != AuthSessionState.Authenticated || session.CurrentUser?.Id != _actor
            || session.CurrentWorkspace?.Id != _workspace || session.CurrentDevice?.Id != _device
            || session.ServiceId != _server || session.EffectiveBaseUrl != _address)
        {
            connection(false);
            foreach (var item in _runtimes) item.InvalidateSession();
            return;
        }
        var read = revision(AppPermissions.ServerComponentsRead);
        var manage = revision(AppPermissions.ServerComponentsManage);
        var readChanged = _readRevision.HasValue && read != _readRevision;
        var manageChanged = _manageRevision.HasValue && manage != _manageRevision;
        _readRevision = read;
        _manageRevision = manage;
        var canRead = read >= 0 && supported() && permissions.GetStatus(AppPermissions.ServerComponentsRead) == AppPermissionStatus.Granted;
        var canManage = canRead && manage >= 0 && session.AssignedRole == DeviceRole.Controller
            && permissions.GetStatus(AppPermissions.ServerComponentsManage) == AppPermissionStatus.Granted;
        foreach (var item in _runtimes)
        {
            // Revoke old observations and approvals even on regrant between samples.
            if (readChanged) item.CanRead = false;
            if (manageChanged) item.CanManage = false;
            item.CanRead = canRead;
            item.CanManage = canManage;
        }
    }
}

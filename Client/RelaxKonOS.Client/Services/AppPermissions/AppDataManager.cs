using RelaxKonOS.Client.Services.AppSettings;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Core.Applications;

namespace RelaxKonOS.Client.Services.AppPermissions;

/// <summary>User-selected parts of an application's data reset. Local app data is always reset.</summary>
public sealed record AppDataClearOptions(bool ClearPermissionDecisions, bool ClearServerData);

/// <summary>Outcome reported to Settings after an application-data reset.</summary>
public sealed record AppDataClearResult(bool PermissionDecisionsCleared, bool ServerDataCleared);

/// <summary>Host-owned lifecycle service for data that belongs to one application id.</summary>
public interface IAppDataManager
{
    AppDataClearRequest PrepareClear(AppId appId, Func<bool> selectionIsCurrent, bool serverAvailable);
}

/// <summary>A confirmation belongs to the selection and login that opened it. Failed attempts need a new confirmation.</summary>
public sealed class AppDataClearRequest
{
    private Func<AppDataClearOptions, CancellationToken, Task<AppDataClearResult>>? _execute;

    public bool CanClearServerData { get; }

    internal AppDataClearRequest(bool canClearServerData, Func<AppDataClearOptions, CancellationToken, Task<AppDataClearResult>> execute)
    {
        CanClearServerData = canClearServerData;
        _execute = execute;
    }

    public Task<AppDataClearResult> ExecuteAsync(AppDataClearOptions options, CancellationToken cancellationToken = default)
    {
        var execute = Interlocked.Exchange(ref _execute, null)
            ?? throw new InvalidOperationException(LocalizedText.Get("common.app_settings_session_changed"));
        return execute(options, cancellationToken);
    }
}

/// <summary>
/// Clears the standard per-app local-data directory and, when selected, the app's local permission
/// decisions and all of its server-private settings for the current user. Package binaries are not
/// application data and are therefore left to the separate uninstall workflow.
/// </summary>
public sealed class AppDataManager : IAppDataManager
{
    private readonly IAppPermissionManager _permissions;
    private readonly IAppSettingsClient _settings;
    private readonly string _localDataRoot;

    private readonly IAuthSession _session;

    public AppDataManager(IAppPermissionManager permissions, IAppSettingsClient settings, IAuthSession session)
        : this(permissions, settings, session, Path.Combine(ClientDataPaths.Root, "app-data")) { }

    internal AppDataManager(IAppPermissionManager permissions, IAppSettingsClient settings, IAuthSession session, string localDataRoot)
    {
        _permissions = permissions;
        _settings = settings;
        _session = session;
        _localDataRoot = Path.GetFullPath(localDataRoot);
    }

    public AppDataClearRequest PrepareClear(AppId appId, Func<bool> selectionIsCurrent, bool serverAvailable)
    {
        if (string.IsNullOrWhiteSpace(appId.Value) || appId.Value is "." or ".." ||
            appId.Value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Path.GetFileName(appId.Value) != appId.Value)
            throw new InvalidOperationException("Invalid application data path.");
        var path = Path.GetFullPath(Path.Combine(_localDataRoot, appId.Value));
        if (!string.Equals(Path.GetDirectoryName(path), _localDataRoot, StringComparison.Ordinal))
            throw new InvalidOperationException("Invalid application data path.");

        var login = _session.CurrentSession;
        var service = _session.ServiceId;
        var origin = _session.EffectiveBaseUrl;
        var state = _session.State;
        var user = _session.CurrentUser?.Id;
        var workspace = _session.CurrentWorkspace?.Id;
        var device = _session.CurrentDevice?.Id;

        var canClearServer = serverAvailable && login is not null && state == AuthSessionState.Authenticated &&
            _session.AssignedRole == DeviceRole.Controller && user == login.UserId && device == login.DeviceId &&
            workspace == login.WorkspaceId && !string.IsNullOrWhiteSpace(service) && !string.IsNullOrWhiteSpace(origin);
        return new AppDataClearRequest(canClearServer, async (options, cancellationToken) =>
        {
            void Check()
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!selectionIsCurrent() || !ReferenceEquals(login, _session.CurrentSession) || state != _session.State ||
                    service != _session.ServiceId || origin != _session.EffectiveBaseUrl || user != _session.CurrentUser?.Id ||
                    workspace != _session.CurrentWorkspace?.Id || device != _session.CurrentDevice?.Id)
                    throw new WorkspaceSessionException(LocalizedText.Get("common.app_settings_session_changed"));
                if (options.ClearServerData && (!canClearServer ||
                    _session.AssignedRole != DeviceRole.Controller))
                    throw new WorkspaceSessionException(LocalizedText.Get("common.app_settings_control_required"));
            }

            Check();
            if (options.ClearServerData)
            {
                await _settings.ClearAsync(appId.Value, cancellationToken);
                Check();
            }
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            if (options.ClearPermissionDecisions)
            {
                Check();
                _permissions.Clear(appId);
            }
            return new AppDataClearResult(options.ClearPermissionDecisions, options.ClearServerData);
        });
    }
}

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;

namespace RelaxKonOS.Client.Apps.ComponentCenter;

/// <summary>
/// One component of the application's own dependency. It reports the host's measured state and
/// navigates to Component Center; it carries no install, update, repair, rollback or removal command,
/// because those belong to the component center's single lifecycle channel.
/// </summary>
public sealed partial class ComponentDependencyItem : ObservableObject
{
    public ComponentDependencyItem(string componentId, Action<string> manage)
    {
        ComponentId = componentId;
        ManageCommand = new RelayCommand(() => manage(componentId));
    }
    public string ComponentId { get; }
    /// <summary>The catalog's product name, never a locally invented label.</summary>
    public LocalizedStatus Name => LocalizedStatus.Literal(ComponentCatalog.Find(ComponentId)?.DisplayName ?? ComponentId);
    public IRelayCommand ManageCommand { get; }
    [ObservableProperty] private ComponentAvailabilityKind _state = ComponentAvailabilityKind.Unknown;
    public LocalizedStatus Status => LocalizedStatus.Key("component_center.dependency." + State);
    partial void OnStateChanged(ComponentAvailabilityKind value) => OnPropertyChanged(nameof(Status));
}

/// <summary>
/// The shared "component dependencies" area applications show in their settings. It reads the host
/// through the same generic state route the launch gate uses, so the settings page and the launch
/// prompt can never report different states for the same component.
/// </summary>
public sealed partial class ComponentDependencySettingsViewModel : ObservableObject, IDisposable
{
    private readonly IAuthSession? _session;
    private readonly IComponentLifecycleClient? _lifecycle;
    private readonly IAppPermissionScope _permissions;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Func<bool> _current;
    private CancellationTokenSource? _reading;
    private readonly Func<long> _permissionRevision;
    private long _observedRevision;
    private bool _hasObservation;
    private bool _loading;
    private bool _disposed;

    public ComponentDependencySettingsViewModel(string applicationId, IAuthSession? session,
        IComponentLifecycleClient? lifecycle, IAppPermissionScope permissions, Func<long> permissionRevision, Action<string> navigate)
    {
        ApplicationId = applicationId;
        this._session = session;
        this._lifecycle = lifecycle;
        this._permissions = permissions;
        _permissionRevision = permissionRevision;
        var login = session?.CurrentSession;
        var host = session?.ServiceId;
        var user = session?.CurrentUser?.Id;
        var workspace = session?.CurrentWorkspace?.Id;
        var device = session?.CurrentDevice?.Id;
        _current = () => !_disposed && login is not null && host is not null && user is not null
            && session?.State == AuthSessionState.Authenticated && ReferenceEquals(login, session.CurrentSession)
            && session.ServiceId == host && session.CurrentUser?.Id == user && session.CurrentWorkspace?.Id == workspace
            && session.CurrentDevice?.Id == device;
        Components = (ComponentCatalog.LaunchGate(applicationId)?.ComponentIds ?? [])
            .Select(componentId => new ComponentDependencyItem(componentId, navigate)).ToArray();
        if (_session is not null) _session.StateChanged += SessionChanged;
    }

    public string ApplicationId { get; }
    public IReadOnlyList<ComponentDependencyItem> Components { get; }
    public bool HasComponents => Components.Count != 0;
    public LocalizedStatus Title => LocalizedStatus.Key("component_center.dependency.title");
    public LocalizedStatus Hint => LocalizedStatus.Key("component_center.dependency.hint");
    [ObservableProperty] private LocalizedStatus _notice = LocalizedStatus.Literal("");
    [ObservableProperty] private bool _isRefreshing;

    private void ClearRows(bool denied = false)
    {
        _hasObservation = false;
        Notice = LocalizedStatus.Key(denied ? "component_center.dependency.no_permission" : "component_center.dependency.unavailable");
        foreach (var item in Components)
            item.State = denied ? ComponentAvailabilityKind.NoPermission : ComponentAvailabilityKind.Unknown;
    }

    private void SessionChanged(object? sender, AuthSessionStateChangedEventArgs args)
    {
        if (_current() || _disposed) return;
        try { _lifetime.Cancel(); }
        catch (ObjectDisposedException) { return; }
        var dispatcher = Avalonia.Threading.Dispatcher.UIThread;
        if (dispatcher.CheckAccess()) ClearRows();
        else dispatcher.Post(() => { if (!_disposed) ClearRows(); });
    }

    // A passive check never requests a grant or reads the server. Regrant requires a fresh observation.
    public void CheckVisibleAccess()
    {
        if (_disposed || !_hasObservation) return;
        try
        {
            if (CanPublish()) return;
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException
            or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
        {
            ClearRows();
        }
        _reading?.Cancel();
    }

    private bool CanPublish()
    {
        if (_disposed) return false;
        if (!_current() || _lifetime.IsCancellationRequested) { ClearRows(); return false; }
        if (_permissions.GetStatus(AppPermissions.ServerComponentsRead) == AppPermissionStatus.Granted)
        {
            if (_permissionRevision() == _observedRevision) return true;
            ClearRows();
            return false;
        }
        ClearRows(denied: true);
        return false;
    }

    /// <summary>Reads every declared component once; the area is observation only.</summary>
    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (_loading || _disposed || Components.Count == 0) return;
        _loading = true; IsRefreshing = true;
        try
        {
            ClearRows();
            if (!_current() || _lifetime.IsCancellationRequested || _lifecycle is null) return;
            var permission = _permissions.GetStatus(AppPermissions.ServerComponentsRead);
            if (permission == AppPermissionStatus.Undecided)
                permission = await _permissions.RequestAsync(AppPermissions.ServerComponentsRead, _lifetime.Token);
            _observedRevision = _permissionRevision();
            if (!CanPublish()) return;
            if (permission != AppPermissionStatus.Granted) { ClearRows(denied: true); return; }
            using var readingScope = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _reading = readingScope;
            _hasObservation = true;
            Notice = LocalizedStatus.Literal("");
            foreach (var item in Components)
            {
                if (readingScope.IsCancellationRequested || !CanPublish()) return;
                var reading = await ComponentAvailabilityProbe.ReadAsync(_lifecycle, item.ComponentId, readingScope.Token);
                if (readingScope.IsCancellationRequested || !CanPublish()) return;
                item.State = reading.State;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or InvalidDataException
            or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException
            or FormatException or System.Text.Json.JsonException)
        {
            if (_disposed) return;
            ClearRows();
            if (_current()) Notice = LocalizedStatus.Key("component_center.dependency.read_failed");
        }
        finally { _reading = null; _loading = false; IsRefreshing = false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_session is not null) _session.StateChanged -= SessionChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}

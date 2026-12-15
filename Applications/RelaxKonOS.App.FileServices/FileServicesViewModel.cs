using RelaxKonOS.Protocol.Common;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.FileServices;

namespace RelaxKonOS.App.FileServices;

/// <summary>Window-local SMB control-plane state. It never retains Samba passwords or Helper output.</summary>
public sealed partial class FileServicesViewModel(IServerFileServices client, IAppPermissionScope permissions, Func<bool> isWindowSessionCurrent, Func<string, string> localize) : ObservableObject
{
    public ObservableCollection<FileShareDto> Shares { get; } = [];
    public ObservableCollection<FileServiceUserDto> Users { get; } = [];
    private Func<string> _status = () => ResolveText(localize, "file_services.status.loading", "Loading SMB status…");

    public string StatusText => _status();
    public bool ShowingRuntimeStatus { get; private set; }
    public Func<string, string> Labels => localize;

    private Func<string> Status
    {
        set
        {
            ShowingRuntimeStatus = false;
            OnPropertyChanged(nameof(ShowingRuntimeStatus));
            _status = value;
            OnPropertyChanged(nameof(StatusText));
        }
    }

    public void RefreshLocalization() => OnPropertyChanged(string.Empty);
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SelectedAddress))] private FileServiceConnectionInfoDto? _connection;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SelectedAddress))] private int _addressFormat;

    public string SelectedAddress => SelectedShare is not { } share ? string.Empty : AddressFormat switch
    {
        1 => Connection is null ? string.Empty : Connection.WindowsUncPrefix + share.Name,
        2 => Connection is null ? string.Empty : Connection.SmbUriPrefix + Uri.EscapeDataString(share.Name),
        _ => share.Path,
    };

    public string NavigationText => T("navigation");
    public string RuntimeText => FactsAvailable && RuntimeState is { } state ? T("state." + state) : "—";
    private bool CanList => FactsAvailable && Capabilities?.Supported == true &&
        RuntimeState is FileServiceRuntimeState.Running or FileServiceRuntimeState.Stopped;
    private Observation<FileShareItem>? _shareObservation;
    public bool ShareCoverageIncomplete => FactsAvailable && _shareObservation is not null &&
        _shareObservation.Summary.Outcome != ObservationOutcome.Complete;
    public bool ShowShareWarning => ShareCoverageIncomplete && Shares.Count > 0;
    public string SharesNotice => !FactsAvailable ? string.Empty :
        ShareCoverageIncomplete ? T(_shareObservation!.Summary.Outcome == ObservationOutcome.Partial
            ? "shares_partial" : "shares_unavailable") :
        T(CanList && _shareObservation is not null ? "shares_empty" : "shares_unavailable");
    private bool _usersUnavailable;
    public string UsersNotice => !FactsAvailable ? string.Empty :
        T(CanList && !_usersUnavailable && SupportsSambaCredentials ? "users_empty" : "users_unavailable");
    private SharePermissionDetails? _permissionDetails;
    private bool _permissionReadFailed;
    private long _permissionVersion;
    public string PermissionText
    {
        get
        {
            if (_permissionReadFailed) return T("refresh_failed");
            if (_permissionDetails is not { } details) return string.Empty;
            string Acl(ShareAclSummary? acl) => acl == null ? T("acl.unknown") :
                string.Join(" · ", new[] { T("acl." + acl.Kind),
                    acl.HasDeny ? T("acl.deny") : null, acl.HasInherited ? T("acl.inherited") : null }
                    .Where(text => text != null));
            var directory = details.UnixDirectory is { } unix
                ? string.Join(" · ", new[] { Convert.ToString(unix.Mode, 8).PadLeft(4, '0'),
                    unix.HasAccessAcl ? T("acl.access") : null, unix.HasDefaultAcl ? T("acl.default") : null }
                    .Where(text => text != null))
                : Acl(details.DirectoryAcl);
            return T("share_permissions") + " — " + Acl(details.ShareAcl) + "    " +
                T("acl.directory") + " — " + directory;
        }
    }

    private void ClearPermissionDetails()
    {
        _permissionVersion++;
        _permissionDetails = null;
        _permissionReadFailed = false;
        OnPropertyChanged(nameof(PermissionText));
        InspectPermissionsCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedShareChanged(FileShareDto? value)
    {
        ClearPermissionDetails();
        ResetPatch();
    }

    private FileShareItem? PermissionTarget() => SelectedShare is { } selected
        ? _shareObservation?.Items.FirstOrDefault(x => x.Resource.Value.Id == selected.Id) : null;

    private bool CanInspectPermissions() => FactsAvailable && !IsBusy && !IsAwaitingInput && isWindowSessionCurrent()
        && Capabilities?.SharePermissionReadSupported == true && PermissionTarget() != null;

    [RelayCommand(CanExecute = nameof(CanInspectPermissions))]
    private async Task InspectPermissionsAsync()
    {
        if (!CanInspectPermissions() || PermissionTarget() is not { } item) return;
        ClearPermissionDetails();
        var version = _permissionVersion;
        var key = item.Resource.ResourceKey;
        bool Current() => isWindowSessionCurrent() && version == _permissionVersion && FactsAvailable
            && PermissionTarget()?.Resource.ResourceKey == key;
        try
        {
            var details = await client.GetSharePermissionsAsync(key);
            if (!Current()) return;
            if (details.ShareRef == key) _permissionDetails = details;
            else _permissionReadFailed = true;
        }
        catch (Exception)
        {
            if (Current()) _permissionReadFailed = true;
        }
        finally
        {
            if (!isWindowSessionCurrent()) InvalidateWindowSession();
            else OnPropertyChanged(nameof(PermissionText));
        }
    }

    public bool UnmanagedSelection => SelectedShare is { Managed: false };
    public string ShareOriginText
    {
        get
        {
            if (!FactsAvailable || PermissionTarget() is not { } item) return "";
            var parts = new List<string>();
            if (item.Resource.ProviderId == "samba.disk") parts.Add(T("origin.source_samba"));
            if (item.Resource.ProviderId == "windows.netshare") parts.Add(T("origin.source_windows"));
            parts.Add(T(item.Ownership switch
            {
                ShareOwnershipEvidence.NoRecord => "origin.external",
                ShareOwnershipEvidence.DedicatedFile => "origin.dedicated",
                ShareOwnershipEvidence.Pending => "origin.ownership_pending",
                ShareOwnershipEvidence.Recorded => "origin.recorded",
                _ => "origin.ownership_unknown"
            }));
            if (item.Resource.Value.Drifted) parts.Add(T("origin.source_drift"));
            if (!item.SharePermissionsReadable) parts.Add(T("origin.acl_unverified"));
            return string.Join(" · ", parts);
        }
    }
    public bool IneligibleSelection => SelectedUser is { Eligible: false };
    public bool ShowStart => RuntimeState == FileServiceRuntimeState.Stopped;
    public bool ShowRunningActions => RuntimeState == FileServiceRuntimeState.Running;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(NewShareCommand), nameof(RefreshCommand), nameof(StartServiceCommand), nameof(StopCommand), nameof(RestartCommand), nameof(EditShareCommand), nameof(DeleteShareCommand), nameof(ToggleUserCommand), nameof(SetSambaPasswordCommand))] private bool _isBusy;
    // A modal confirmation or elevation prompt is local UI, not a submitted host operation.
    // Keep commands serialized while it is open without showing the operation progress bar.
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(NewShareCommand), nameof(RefreshCommand), nameof(StartServiceCommand), nameof(StopCommand), nameof(RestartCommand), nameof(EditShareCommand), nameof(DeleteShareCommand), nameof(ToggleUserCommand), nameof(SetSambaPasswordCommand))] private bool _isAwaitingInput;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SupportsSambaCredentials))] private FileServiceCapabilitiesDto? _capabilities;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(UnmanagedSelection), nameof(ShareOriginText), nameof(SelectedAddress))] [NotifyCanExecuteChangedFor(nameof(EditShareCommand), nameof(DeleteShareCommand))] private FileShareDto? _selectedShare;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(UserToggleText), nameof(IneligibleSelection))] [NotifyCanExecuteChangedFor(nameof(ToggleUserCommand), nameof(SetSambaPasswordCommand))] private FileServiceUserDto? _selectedUser;
    [ObservableProperty] private string _shareName = string.Empty;
    [ObservableProperty] private string _sharePath = string.Empty;
    [ObservableProperty] private string _shareDescription = string.Empty;
    [ObservableProperty] private bool _shareReadOnly;
    [ObservableProperty] private bool _shareEnabled = true;
    [ObservableProperty] private bool _shareGuestAllowed;
    public bool CanCloseShareDraft => !IsBusy && !IsAwaitingInput;
    public bool CanEditShareDraft => isWindowSessionCurrent() && CanCloseShareDraft;
    partial void OnIsBusyChanged(bool value) { OnPropertyChanged(nameof(CanEditShareDraft)); OnPropertyChanged(nameof(CanCloseShareDraft)); OnPropertyChanged(nameof(CanManage)); }
    partial void OnIsAwaitingInputChanged(bool value) { OnPropertyChanged(nameof(CanEditShareDraft)); OnPropertyChanged(nameof(CanCloseShareDraft)); OnPropertyChanged(nameof(CanManage)); }
    public ObservableCollection<FileSharePermissionEditor> SharePermissions { get; } = [];
    public bool FactsAvailable { get; private set; }
    private void EnsureWindowSession()
    {
        if (isWindowSessionCurrent()) return;
        InvalidateWindowSession();
        throw new InvalidOperationException(localize("file_services.session_changed"));
    }
    public void InvalidateWindowSession()
    {
        FactsAvailable = false;
        Capabilities = null; RuntimeState = null; VersionText = "—"; Connection = null; AddressFormat = 0;
        _shareObservation = null;
        _detached = null;
        _pendingPatch = null;
        SetRecovered([]);
        _lastPatchId = null;
        _patchResult = null;
        ResetPatch();
        ClearPermissionDetails();
        Shares.Clear(); Users.Clear(); SelectedShare = null; SelectedUser = null;
        ShareName = SharePath = ShareDescription = string.Empty;
        ShareReadOnly = ShareGuestAllowed = false; ShareEnabled = true;
        SharePermissions.Clear();
        _shareEditorVersion++;
        Status = Ref("session_changed");
        OnPropertyChanged(nameof(CanEditShareDraft));
        NotifyActions();
    }
    public bool CanManage => !HasPendingPatch && isWindowSessionCurrent() && FactsAvailable && !_usersUnavailable && permissions.IsGranted(AppPermissions.ServerFileServicesManage) && !IsBusy && !IsAwaitingInput && Capabilities is { Supported: true } && RuntimeState is FileServiceRuntimeState.Running or FileServiceRuntimeState.Stopped;
    public FileServiceRuntimeState? RuntimeState { get; private set; }
    public string PlatformText => !isWindowSessionCurrent() ? T("session_ended") : Capabilities switch
    {
        null => IsBusy ? T("status.loading") : "SMB",
        { Supported: false } => T("state.Unsupported"),
        { WindowsShareSecuritySupported: true } => T("platform.windows"),
        { SambaCredentialsSupported: true } => T("platform.linux"),
        _ => "SMB"
    };
    public string PlatformHelp => !isWindowSessionCurrent() ? T("session_changed") : Capabilities switch
    {
        { WindowsShareSecuritySupported: true } => T("windows_help"),
        { SambaCredentialsSupported: true } => T("linux_help"),
        _ => string.Empty
    };
    // InstallSupported is the authoritative operation capability. Do not suppress the action
    // merely because an older or temporarily unhealthy server reports Supported as false.
    public bool SupportsInstall => Capabilities?.InstallSupported == true;
    public string VersionText { get; private set; } = "—";
    public Func<string, Task<bool>>? ConfirmSharePathAsync { get; set; }
    public static bool RequiresSharePathWarning(string path, bool windows)
    {
        var normalized = windows ? path.Replace('/', '\\').TrimEnd('\\') : path.TrimEnd('/');
        var separator = windows ? '\\' : '/';
        var root = windows ? @"D:\RelaxKonOSShares" : "/srv/relaxkonos-shares";
        var comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return normalized.Split(separator).Contains("..") || !(normalized.Equals(root, comparison) || normalized.StartsWith(root + separator, comparison));
    }
    public Func<string, Task<bool>>? ConfirmDeleteAsync { get; set; }
    private bool CanStart() => CanManage && Capabilities?.ServiceControlSupported == true && RuntimeState == FileServiceRuntimeState.Stopped;
    private bool CanStop() => CanManage && Capabilities?.ServiceControlSupported == true && RuntimeState == FileServiceRuntimeState.Running;
    private string T(string key) => localize("file_services." + key);
    private Func<string> Ref(string key) => Message("file_services." + key);
    private Func<string> Problem(string code) => Message("file_services.problem." + code, code);
    private Func<string> Message(string key, string? fallback = null, params object?[] arguments) => () =>
    {
        var text = ResolveText(localize, key, fallback);
        return arguments.Length == 0 ? text : string.Format(System.Globalization.CultureInfo.CurrentCulture, text, arguments);
    };

    private static string ResolveText(Func<string, string> resolve, string key, string? fallback)
    {
        var text = resolve(key);
        return fallback is not null && text == key ? fallback : text;
    }

    private Func<string> FailedRefresh(string? problemCode)
    {
        var operation = problemCode is null ? Ref("operation_failed") : Problem(problemCode);
        var refresh = Ref("refresh_failed");
        return () => operation() + " " + refresh();
    }

    private void NotifyActions()
    {
        NotifyConflict();
        NotifySubmission();
        PreviewPatchCommand.NotifyCanExecuteChanged();
        foreach (var command in new IRelayCommand[] { RefreshCommand, StartServiceCommand, StopCommand, RestartCommand, NewShareCommand, EditShareCommand, DeleteShareCommand, ToggleUserCommand, SetSambaPasswordCommand }) command.NotifyCanExecuteChanged();
        InspectPermissionsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShareCoverageIncomplete));
        OnPropertyChanged(nameof(ShareOriginText));
        OnPropertyChanged(nameof(ShowShareWarning));
        OnPropertyChanged(nameof(SharesNotice));
        OnPropertyChanged(nameof(UsersNotice));
        OnPropertyChanged(nameof(RuntimeText));
        OnPropertyChanged(nameof(ShowStart));
        OnPropertyChanged(nameof(ShowRunningActions));
        OnPropertyChanged(nameof(PlatformText)); OnPropertyChanged(nameof(PlatformHelp)); OnPropertyChanged(nameof(SupportsInstall)); OnPropertyChanged(nameof(VersionText));
        OnPropertyChanged(nameof(FactsAvailable)); OnPropertyChanged(nameof(CanManage));
    }
    public bool CanChangeShareLocation => !IsWindowsServer || _editingShareId is null;
    public bool IsWindowsServer => Capabilities?.WindowsShareSecuritySupported == true;
    public void AddSharePermission(string principal = "", FileShareAccess access = FileShareAccess.Read) => SharePermissions.Add(new FileSharePermissionEditor(localize, principal, access, IsWindowsServer,
        SupportsSambaCredentials ? Users.Where(user => user.Eligible).Select(user => user.Username) : []));
    public bool SupportsSambaCredentials => Capabilities?.SambaCredentialsSupported == true;
    public string UserToggleText => localize(SelectedUser?.Enabled == true ? "file_services.user_disable" : "file_services.user_enable");
    /// <summary>Requests one-time host administrator credentials. The optional argument explains why a previous entry was rejected.</summary>
    public Func<string?, Task<HostAdministratorCredentials?>>? RequestHostAdministratorCredentialsAsync { get; set; }
    public Func<bool, Task>? ShowShareEditorAsync { get; set; }
    public Func<Task<string?>>? ShowSharePathPickerAsync { get; set; }
    public Func<Task<string?>>? RequestSambaPasswordAsync { get; set; }
    private bool _shareEditorOpen;
    private string? _editingShareId;
    private FileShareDto? _editingShareBaseline;
    private long _shareEditorVersion;
    private bool _pickingSharePath;
    public async Task StartAsync() => await RefreshAsync();
    [RelayCommand(CanExecute = nameof(CanRead))] private async Task RefreshAsync()
    {
        if (!CanRead()) { Status = Message("file_services.status.read_required", "File Services read permission is required."); return; }
        IsBusy = true;
        try
        {
            await LoadAsync();
        }
        catch (Exception ex) { if (!isWindowSessionCurrent()) InvalidateWindowSession(); else Status = Message("file_services.refresh_failed", "Could not refresh SMB status. {0}", ex.Message); }
        finally { IsBusy = false; NotifyActions(); }
    }
    private async Task LoadAsync()
    {
        EnsureWindowSession();
        ClearPermissionDetails();
        FactsAvailable = false;
        NotifyActions();
        InvalidatePatch();
        var capabilities = await client.GetCapabilitiesAsync();
        EnsureWindowSession();
        var status = await client.GetStatusAsync();
        EnsureWindowSession();
        Observation<FileShareItem>? shares = null;
        IReadOnlyList<FileServiceUserDto> users = [];
        var usersUnavailable = false;
        if (capabilities.Supported && status.State is FileServiceRuntimeState.Running or FileServiceRuntimeState.Stopped)
        {
            if (capabilities.NativeSharesSupported) shares = await client.ObserveSharesAsync();
            EnsureWindowSession();
            if (capabilities.SambaCredentialsSupported)
            {
                try { users = await client.ListUsersAsync(); }
                catch (Exception ex) when (ex is HttpRequestException { StatusCode: null or >= System.Net.HttpStatusCode.InternalServerError }
                    or TimeoutException or OperationCanceledException { InnerException: TimeoutException }
                    or System.Text.Json.JsonException)
                {
                    usersUnavailable = true;
                }
            }
            EnsureWindowSession();
        }
        var connection = await client.GetConnectionAsync();
        EnsureWindowSession();
        // A missing account list still permits inspection of fresh shares, never a mutation.
        _usersUnavailable = usersUnavailable;
        var selectedShareId = SelectedShare?.Id;
        var selectedUsername = SelectedUser?.Username;
        Capabilities = capabilities;
        RuntimeState = status.State; VersionText = status.Version ?? "—";
        Shares.Clear(); Users.Clear();
        _shareObservation = shares;
        if (shares is not null)
            foreach (var item in shares.Items) Shares.Add(item.Resource.Value);
        foreach (var user in users) Users.Add(user);
        _patchRefreshRequired = false;
        SelectedShare = Shares.FirstOrDefault(share => share.Id == selectedShareId);
        ResetPatch();
        SelectedUser = Users.FirstOrDefault(user => user.Username == selectedUsername);
        Connection = connection;
        Status = status.HealthProblemCode is { } code ? Problem(code) :
            () => string.Format(System.Globalization.CultureInfo.CurrentCulture, T("status.ready"), T("state." + status.State));
        ShowingRuntimeStatus = status.HealthProblemCode is null;
        OnPropertyChanged(nameof(ShowingRuntimeStatus));
        FactsAvailable = true;
        NotifyActions();
    }
    [RelayCommand(CanExecute = nameof(CanStart))] private Task StartServiceAsync() => CanStart() ? Apply(() => client.LifecycleAsync(SmbLifecycleAction.Start),
        targetCurrent: () => FactsAvailable && RuntimeState == FileServiceRuntimeState.Stopped, targetFailure: "operation_failed") : Task.CompletedTask;
    [RelayCommand(CanExecute = nameof(CanStop))] private Task StopAsync() => CanStop() ? Apply(() => client.LifecycleAsync(SmbLifecycleAction.Stop),
        targetCurrent: () => FactsAvailable && RuntimeState == FileServiceRuntimeState.Running, targetFailure: "operation_failed") : Task.CompletedTask;
    [RelayCommand(CanExecute = nameof(CanStop))] private Task RestartAsync() => CanStop() ? Apply(() => client.LifecycleAsync(SmbLifecycleAction.Restart),
        targetCurrent: () => FactsAvailable && RuntimeState == FileServiceRuntimeState.Running, targetFailure: "operation_failed") : Task.CompletedTask;
    private bool CanChangeShares() => CanManage && Capabilities?.NativeSharesSupported == true && _shareObservation?.Summary.Outcome == ObservationOutcome.Complete;
    private bool AllowsShareAction(string id, string action) =>
        _shareObservation?.Summary.Outcome == ObservationOutcome.Complete &&
        _shareObservation.Items.Any(item => item.Resource.Value.Id == id &&
            item.Resource.Value is { Managed: true, Drifted: false } &&
            item.Resource.Actions.Any(a => a.Action == action &&
                a.Availability is ActionAvailability.Allowed or ActionAvailability.RequiresConfirmation));

    private bool CanCreateShare() => CanChangeShares() && Capabilities?.ShareCreationSupported == true;
    [RelayCommand(CanExecute = nameof(CanCreateShare))] private async Task NewShareAsync()
    {
        if (!CanCreateShare() || _shareEditorOpen) return;
        ClearEditor();
        await OpenShareEditorAsync(false);
    }
    [RelayCommand(CanExecute = nameof(CanEditShare))] private async Task EditShareAsync()
    {
        if (!CanManage || _shareEditorOpen) return;
        if (SelectedShare is null || !CanEditShare()) { Status = Message("file_services.status.managed_only", "Only RelaxKonOS-managed shares can be edited."); return; }
        ShareName = SelectedShare.Name; SharePath = SelectedShare.Path; ShareDescription = SelectedShare.Description ?? string.Empty; ShareReadOnly = SelectedShare.ReadOnly; ShareEnabled = SelectedShare.Enabled; ShareGuestAllowed = SelectedShare.GuestAllowed;
        SharePermissions.Clear();
        foreach (var permission in SelectedShare.Permissions.Where(permission => !IsGeneratedWindowsGuestPermission(permission)))
            AddSharePermission(permission.Principal, permission.Access);
        if (SharePermissions.Count == 0) AddSharePermission();
        await OpenShareEditorAsync(true);
    }
    private async Task OpenShareEditorAsync(bool editing)
    {
        if (ShowShareEditorAsync is null) return;
        _shareEditorOpen = true;
        _shareEditorVersion++;
        _editingShareId = editing ? SelectedShare?.Id : null;
        _editingShareBaseline = editing && SelectedShare is { } original
            ? original with { Permissions = original.Permissions.ToArray() } : null;
        OnPropertyChanged(nameof(CanChangeShareLocation));
        try { await ShowShareEditorAsync(editing); }
        finally
        {
            _shareEditorOpen = false;
            _editingShareId = null;
            _editingShareBaseline = null;
            _shareEditorVersion++;
            OnPropertyChanged(nameof(CanChangeShareLocation));
        }
    }
    public async Task<bool> SaveShareAsync(bool editing)
    {
        if (_shareEditorOpen && editing != (_editingShareId is not null))
        { Status = Ref("share_target_changed"); return false; }
        if (!(editing ? CanChangeShares() && Capabilities?.SharePermissionChangeSupported == true : CanCreateShare()) || !TryShareRequest(out var request)) return false;
        var id = _shareEditorOpen ? _editingShareId : SelectedShare?.Id;
        bool TargetCurrent() => FactsAvailable && _shareObservation?.Summary.Outcome == ObservationOutcome.Complete && (!editing || (id is not null && AllowsShareAction(id, "edit")
            && Shares.Any(share => share.Id == id && share.Managed
                && (!IsWindowsServer || share.Name == request.Name && share.Path == request.Path &&
                    (share.Description ?? "") == (request.Description ?? ""))
                && (_editingShareBaseline is null || SameShare(share, _editingShareBaseline)))));
        if (editing && (id is null || !TargetCurrent())) { Status = Ref("share_target_changed"); return false; }
        return await Apply(() => editing ? client.UpdateShareAsync(id!, request) : client.CreateShareAsync(request),
            request.Enabled && RequiresSharePathWarning(request.Path, IsWindowsServer)
                ? () => ConfirmSharePathAsync?.Invoke(request.Path) ?? Task.FromResult(false) : null, TargetCurrent);
    }
    private static bool SameShare(FileShareDto current, FileShareDto original) =>
        current.Id == original.Id && current.Name == original.Name && current.Path == original.Path
        && current.Description == original.Description && current.ReadOnly == original.ReadOnly
        && current.Enabled == original.Enabled && current.GuestAllowed == original.GuestAllowed
        && current.Managed == original.Managed && current.Drifted == original.Drifted
        && current.Permissions.SequenceEqual(original.Permissions);
    [RelayCommand(CanExecute = nameof(CanDeleteShare))] private async Task DeleteShareAsync()
    {
        if (!CanDeleteShare() || SelectedShare is not { Managed: true } share || ConfirmDeleteAsync is null) return;
        var baseline = share with { Permissions = share.Permissions.ToArray() };
        await Apply(() => client.DeleteShareAsync(share.Id), () => ConfirmDeleteAsync(share.Name),
            () => FactsAvailable && AllowsShareAction(share.Id, "remove") && Shares.Any(current => current.Id == share.Id && current.Managed && SameShare(current, baseline)));
    }
    [RelayCommand(CanExecute = nameof(CanUser))] private Task ToggleUserAsync() => CanUser() && SelectedUser is { } user
        ? Apply(() => client.SetUserEnabledAsync(user.Username, !user.Enabled), targetCurrent: () => UserCurrent(user), targetFailure: "user_target_changed") : Task.CompletedTask;
    private bool UserCurrent(FileServiceUserDto user) => FactsAvailable && SupportsSambaCredentials
        && Users.Any(current => current.Username == user.Username && current.Eligible && current.Enabled == user.Enabled);
    public static bool ValidSambaPassword(string password) =>
        password.Length is >= 12 and <= 1024 && !password.Any(char.IsControl);

    [RelayCommand(CanExecute = nameof(CanUser))] private async Task SetSambaPasswordAsync()
    {
        if (!CanUser() || SelectedUser is not { } user || RequestSambaPasswordAsync is null) return;
        IsAwaitingInput = true;
        string? password;
        try { password = await RequestSambaPasswordAsync(); }
        finally { IsAwaitingInput = false; }
        if (password is null || !ValidSambaPassword(password)) return;
        try
        {
            if (!isWindowSessionCurrent()) { InvalidateWindowSession(); return; }
            if (!UserCurrent(user)) { Status = Ref("user_target_changed"); return; }
            await Apply(() => client.SetSambaPasswordAsync(user.Username, new SetSambaPasswordRequest(password)),
                targetCurrent: () => UserCurrent(user), targetFailure: "user_target_changed");
        }
        finally { password = null!; }
    }
    private bool CanRead() => isWindowSessionCurrent() && permissions.IsGranted(AppPermissions.ServerFileServicesRead) && !IsBusy && !IsAwaitingInput;
    private bool CanEditShare() => CanChangeShares() && Capabilities?.SharePermissionChangeSupported == true && SelectedShare is { Managed: true, Drifted: false } share && AllowsShareAction(share.Id, "edit");
    private bool CanDeleteShare() => CanChangeShares() && Capabilities?.ShareRemovalSupported == true && SelectedShare is { Managed: true, Drifted: false } share && AllowsShareAction(share.Id, "remove");
    private bool CanUser() => CanManage && Capabilities?.SambaCredentialsSupported == true && SelectedUser is { Eligible: true };
    public async Task PickSharePathAsync()
    {
        if (ShowSharePathPickerAsync is null || !CanChangeShareLocation || !CanEditShareDraft || _pickingSharePath) return;
        var version = _shareEditorVersion;
        var originalPath = SharePath;
        _pickingSharePath = true;
        try
        {
            var path = await ShowSharePathPickerAsync();
            if (version == _shareEditorVersion && CanChangeShareLocation && CanEditShareDraft && SharePath == originalPath
                && !string.IsNullOrWhiteSpace(path)) SharePath = path;
        }
        finally { _pickingSharePath = false; }
    }
    private void ClearEditor()
    {
        ShareName = SharePath = ShareDescription = string.Empty;
        SharePermissions.Clear();
        AddSharePermission();
        ShareReadOnly = ShareGuestAllowed = false;
        ShareEnabled = true;
    }
    private bool IsGeneratedWindowsGuestPermission(FileSharePermissionDto permission) =>
        IsWindowsServer && ShareGuestAllowed && (permission.Principal is "S-1-5-7" or "S-1-5-32-546");
    private bool TryShareRequest(out UpsertFileShareRequest request)
    {
        request = default!;
        if (string.IsNullOrWhiteSpace(ShareName) || string.IsNullOrWhiteSpace(SharePath))
        { Status = Ref("validation"); return false; }
        var rules = new List<FileSharePermissionDto>();
        foreach (var item in SharePermissions)
        {
            if (string.IsNullOrWhiteSpace(item.Principal)) { Status = Message("file_services.share_permission_invalid", "Each permission requires a principal."); return false; }
            if (!item.HasValidPrincipal) { Status = Ref("windows_sid_required"); return false; }
            rules.Add(new FileSharePermissionDto(item.Principal.Trim(), item.SelectedAccess.Value));
        }
        request = new UpsertFileShareRequest(ShareName.Trim(), SharePath.Trim(), string.IsNullOrWhiteSpace(ShareDescription) ? null : ShareDescription.Trim(), ShareReadOnly, ShareEnabled, ShareGuestAllowed, rules); return true;
    }
    private async Task<bool> Apply(Func<Task<FileServiceOperationResultDto>> action, Func<Task<bool>>? confirm = null, Func<bool>? targetCurrent = null, string targetFailure = "share_target_changed")
    {
        if (!CanManage) return false;
        var awaitingReceipt = false;
        IsAwaitingInput = true;
        try
        {
            EnsureWindowSession();
            if (confirm is not null)
            {
                var confirmed = await confirm();
                EnsureWindowSession();
                if (!confirmed) { Status = Ref("share_cancelled"); return false; }
            }
            EnsureWindowSession();
            var elevated = await EnsureElevatedAsync();
            EnsureWindowSession();
            if (!elevated)
            { Status = Ref("status.manage_required"); return false; }
            EnsureWindowSession();
            if (!permissions.IsGranted(AppPermissions.ServerFileServicesManage)) { Status = Ref("status.manage_required"); return false; }
            if (targetCurrent is not null && !targetCurrent()) { Status = Ref(targetFailure); return false; }
            IsBusy = true;
            IsAwaitingInput = false;
            FactsAvailable = false;
            NotifyActions();
            awaitingReceipt = true;
            var result = await action();
            awaitingReceipt = false;
            EnsureWindowSession();
            try { await LoadAsync(); }
            catch (Exception)
            {
                if (!isWindowSessionCurrent()) { InvalidateWindowSession(); return false; }
                Status = result.Succeeded ? Ref("success_refresh_failed") : FailedRefresh(result.ProblemCode);
                return result.Succeeded;
            }
            Status = result.Succeeded
                ? result.ConfigurationOnly ? Ref("patch_configuration") : Message("file_services.status.operation_completed", "SMB operation completed.")
                : result.ProblemCode is { } code ? Problem(code) : Ref("operation_failed");
            return result.Succeeded;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is not null && ex.Message.StartsWith("file-services.", StringComparison.Ordinal))
        { if (!isWindowSessionCurrent()) InvalidateWindowSession(); else Status = Problem(ex.Message); return false; }
        catch (HttpRequestException ex) when (ex.StatusCode is { } status && (int)status is 400 or 401 or 403 or 404 or 405 or 409 or 412 or 422 or 429)
        { if (!isWindowSessionCurrent()) InvalidateWindowSession(); else Status = Message("file_services.request_rejected", null, (int)ex.StatusCode!.Value); return false; }
        catch (Exception ex)
        {
            if (!isWindowSessionCurrent()) { InvalidateWindowSession(); return false; }
            Status = awaitingReceipt ? Ref("operation_unknown") : () => ex.Message;
            return false;
        }
        finally { IsAwaitingInput = false; IsBusy = false; NotifyActions(); }
    }
    private async Task<bool> EnsureElevatedAsync()
    {
        string? error = null;
        while (true)
        {
            EnsureWindowSession();
            var credentials = await (RequestHostAdministratorCredentialsAsync?.Invoke(error) ?? Task.FromResult<HostAdministratorCredentials?>(null));
            if (credentials is null || string.IsNullOrEmpty(credentials.Password)) return false;
            EnsureWindowSession();
            try { return await client.ElevateAsync(credentials); }
            catch (HttpRequestException ex) when (ex.Message == "elevation-password-invalid")
            {
                error = localize("file_services.host_password_invalid");
            }
            catch (HttpRequestException ex) when (ex.Message == "elevation-account-not-administrator")
            {
                error = localize("file_services.host_account_not_administrator");
            }
        }
    }
}

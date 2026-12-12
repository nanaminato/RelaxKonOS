using RelaxKonOS.AppSDK;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Tunnels;

namespace RelaxKonOS.App.Tunnels;

public sealed partial class TunnelProfileEditorViewModel : TunnelObservableObject
{
    private readonly IServerTunnels _client;
    private readonly TunnelServerProfileDto? _original;
    public IReadOnlyList<TunnelAuthKind> AuthKinds { get; } = Enum.GetValues<TunnelAuthKind>();
    public IReadOnlyList<TunnelTlsMode> TlsModes { get; } = Enum.GetValues<TunnelTlsMode>();
    public IReadOnlyList<TunnelRuntimeMode> RuntimeModes { get; } = Enum.GetValues<TunnelRuntimeMode>();

    [ObservableProperty] private string _name;
    [ObservableProperty] private string _host;
    [ObservableProperty] private int _port;
    [ObservableProperty] private TunnelAuthKind _authKind;
    [ObservableProperty] private TunnelTlsMode _tlsMode;
    [ObservableProperty] private TunnelRuntimeMode _runtimeMode;
    [ObservableProperty] private string _externalPath;
    [ObservableProperty] private string _token = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private TunnelMessage _statusText;

    public Func<Task>? CloseAsync { get; set; }
    public Func<Task>? SavedAsync { get; set; }
    public Func<Task<bool>>? RequestDeletionConfirmationAsync { get; set; }
    public bool IsEditing => _original is not null;
    public bool IsManagedRuntime => RuntimeMode == TunnelRuntimeMode.Managed;
    public bool IsTokenAuth => AuthKind == TunnelAuthKind.Token;
    public bool CanDelete => IsEditing && !IsBusy;

    public TunnelProfileEditorViewModel(IServerTunnels client, TunnelServerProfileDto? original, Func<string, string> localize, string? token = null) : base(localize)
    {
        _client = client; _original = original;
        _name = original?.Name ?? string.Empty; _host = original?.Host ?? string.Empty; _port = original?.Port ?? 7000;
        _authKind = original?.AuthKind ?? TunnelAuthKind.Token; _tlsMode = original?.TlsMode ?? TunnelTlsMode.Default;
        _runtimeMode = original?.RuntimeMode ?? TunnelRuntimeMode.Managed; _externalPath = original?.ExternalExecutablePath ?? string.Empty;
        _token = token ?? original?.Token ?? string.Empty;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var request = new UpsertTunnelServerProfileRequest(Name, Host, Port, AuthKind, TlsMode, RuntimeMode,
                RuntimeMode == TunnelRuntimeMode.External ? ExternalPath : null, _original?.Revision);
            var saved = _original is null ? await _client.CreateProfileAsync(request) : await _client.UpdateProfileAsync(_original.Id, request);
            if (AuthKind == TunnelAuthKind.Token && !string.IsNullOrWhiteSpace(Token)) await _client.SetProfileTokenAsync(saved.Id, Token);
            StatusText = Message("tunnels.status.profile_saved");
            if (SavedAsync is not null) await SavedAsync();
            if (CloseAsync is not null) await CloseAsync();
        }
        catch (Exception ex) { StatusText = Problem(ex); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (!CanDelete || _original is null || RequestDeletionConfirmationAsync is null || !await RequestDeletionConfirmationAsync()) return;
        IsBusy = true;
        try
        {
            await _client.DeleteProfileAsync(_original.Id); StatusText = Message("tunnels.status.profile_deleted");
            if (SavedAsync is not null) await SavedAsync();
            if (CloseAsync is not null) await CloseAsync();
        }
        catch (Exception ex) { StatusText = Problem(ex); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task ProbeExternalRuntimeAsync()
    {
        if (IsBusy || string.IsNullOrWhiteSpace(ExternalPath)) return;
        IsBusy = true;
        try
        {
            var probe = await _client.DetectExternalRuntimeAsync(ExternalPath);
            StatusText = probe.State == TunnelRuntimeState.Available ? Message("tunnels.status.external_available", probe.Version ?? "—") : Problem(probe.ProblemCode);
        }
        catch (Exception ex) { StatusText = Problem(ex); }
        finally { IsBusy = false; }
    }

    [RelayCommand] private Task Close() => CloseAsync?.Invoke() ?? Task.CompletedTask;
    partial void OnRuntimeModeChanged(TunnelRuntimeMode value) => OnPropertyChanged(nameof(IsManagedRuntime));
    partial void OnAuthKindChanged(TunnelAuthKind value) => OnPropertyChanged(nameof(IsTokenAuth));
    partial void OnIsBusyChanged(bool value) => DeleteCommand.NotifyCanExecuteChanged();
}

public sealed partial class TunnelDefinitionEditorViewModel : TunnelObservableObject
{
    private readonly IServerTunnels _client;
    private readonly TunnelDefinitionDto? _original;
    public ObservableCollection<TunnelServerProfileDto> Profiles { get; }
    public IReadOnlyList<TunnelProtocol> Protocols { get; } = Enum.GetValues<TunnelProtocol>();

    [ObservableProperty] private string _name;
    [ObservableProperty] private TunnelServerProfileDto? _profile;
    [ObservableProperty] private TunnelProtocol _protocol;
    [ObservableProperty] private string _localHost;
    [ObservableProperty] private string _localPort;
    [ObservableProperty] private string _remotePort;
    [ObservableProperty] private string _domain;
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private bool _encryption;
    [ObservableProperty] private bool _compression;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private TunnelMessage _statusText;

    public Action? RequestClose { get; set; }
    public Func<Task>? SavedAsync { get; set; }
    private readonly UpsertTunnelDefinitionRequest _baseline;
    private readonly string _initialLocalPort;
    private readonly string _initialRemotePort;
    [ObservableProperty] private bool _confirmDelete;
    [ObservableProperty] private bool _confirmDiscard;
    public bool IsConfirming => ConfirmDelete || ConfirmDiscard;
    public bool CanEdit => !IsBusy && !IsConfirming;
    public bool HasChanges => Draft != _baseline || LocalPort != _initialLocalPort
        || UsesRemotePort && RemotePort != _initialRemotePort;
    public string ConfirmationText => ConfirmDelete
        ? Format("tunnels.tunnel.delete_confirmation", _original?.Name) : Localize("tunnels.tunnel.discard_prompt");
    public string ConfirmLabel => Localize(ConfirmDelete ? "common.delete" : "tunnels.tunnel.discard");
    private static int Port(string text) => int.TryParse(text, System.Globalization.NumberStyles.None,
        System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : 0;
    private UpsertTunnelDefinitionRequest Draft => new(Profile?.Id ?? Guid.Empty, Name, Protocol, LocalHost, Port(LocalPort),
        UsesRemotePort ? Port(RemotePort) : null, UsesDomain ? Domain : null,
        Enabled, Encryption, Compression, _original?.Revision);
    public bool InvalidLocalPort => Port(LocalPort) is < 1 or > 65535;
    public bool InvalidRemotePort => UsesRemotePort && Port(RemotePort) is < 1 or > 65535;
    public bool MissingProfile => Profile is null;
    public bool CanSave => CanEdit && HasChanges && !MissingProfile && !InvalidLocalPort && !InvalidRemotePort
        && !string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(LocalHost)
        && (!UsesDomain || !string.IsNullOrWhiteSpace(Domain));
    public bool IsEditing => _original is not null;
    public bool CanDelete => IsEditing && CanEdit;
    public bool UsesRemotePort => Protocol is TunnelProtocol.Tcp or TunnelProtocol.Udp;
    public bool UsesDomain => Protocol is TunnelProtocol.Http or TunnelProtocol.Https;

    public TunnelDefinitionEditorViewModel(IServerTunnels client, IEnumerable<TunnelServerProfileDto> profiles, TunnelDefinitionDto? original, Func<string, string> localize) : base(localize)
    {
        _client = client; _original = original; Profiles = new ObservableCollection<TunnelServerProfileDto>(profiles);
        _name = original?.Name ?? string.Empty; _profile = original is null ? Profiles.FirstOrDefault() : Profiles.FirstOrDefault(x => x.Id == original.ServerProfileId);
        _protocol = original?.Protocol ?? TunnelProtocol.Tcp; _localHost = original?.LocalHost ?? "127.0.0.1"; _initialLocalPort = _localPort = (original?.LocalPort ?? 8080).ToString(System.Globalization.CultureInfo.InvariantCulture);
        _initialRemotePort = _remotePort = (original?.RemotePort ?? 8080).ToString(System.Globalization.CultureInfo.InvariantCulture); _domain = original?.Domain ?? string.Empty; _enabled = original?.Enabled ?? true;
        _encryption = original?.Encryption ?? false; _compression = original?.Compression ?? false;
        _baseline = Draft;
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(Name) or nameof(Profile) or nameof(Protocol) or nameof(LocalHost)
                or nameof(LocalPort) or nameof(RemotePort) or nameof(Domain) or nameof(Enabled) or nameof(Encryption)
                or nameof(Compression) or nameof(IsBusy) or nameof(ConfirmDelete) or nameof(ConfirmDiscard))
                UpdateActions();
        };
    }

    private void UpdateActions()
    {
        OnPropertyChanged(nameof(UsesRemotePort));
        OnPropertyChanged(nameof(UsesDomain));
        OnPropertyChanged(nameof(InvalidLocalPort));
        OnPropertyChanged(nameof(InvalidRemotePort));
        OnPropertyChanged(nameof(MissingProfile));
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(IsConfirming));
        OnPropertyChanged(nameof(ConfirmationText));
        OnPropertyChanged(nameof(ConfirmLabel));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanDelete));
        SaveCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        CloseCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (!CanSave) return;
        var request = Draft;
        IsBusy = true;
        try
        {
            _ = _original is null ? await _client.CreateTunnelAsync(request) : await _client.UpdateTunnelAsync(_original.Id, request);
            await FinishAsync();
        }
        catch (Exception ex) { StatusText = Problem(ex); }
        finally { IsBusy = false; }
    }

    private async Task FinishAsync()
    {
        RequestClose?.Invoke();
        if (SavedAsync is not null) await SavedAsync();
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void Delete()
    {
        if (CanDelete) ConfirmDelete = true;
    }

    [RelayCommand]
    private async Task ConfirmAsync()
    {
        if (IsBusy || !IsConfirming) return;
        if (ConfirmDiscard)
        {
            RequestClose?.Invoke();
            return;
        }
        if (_original is null) return;
        IsBusy = true;
        ConfirmDelete = false;
        try
        {
            await _client.DeleteTunnelAsync(_original.Id);
            await FinishAsync();
        }
        catch (Exception ex) { StatusText = Problem(ex); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void KeepEditing() => ConfirmDelete = ConfirmDiscard = false;

    public bool CanCancel()
    {
        if (IsBusy) return false;
        if (IsConfirming) { KeepEditing(); return false; }
        if (!HasChanges) return true;
        ConfirmDiscard = true;
        return false;
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void Close()
    {
        if (CanCancel()) RequestClose?.Invoke();
    }
}

public sealed partial class TunnelLogViewModel(IServerTunnels client, TunnelServerProfileDto profile, Func<string, string> localize) : TunnelObservableObject(localize), IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    [ObservableProperty] private string _logsText = string.Empty;
    [ObservableProperty] private TunnelMessage _statusText = new(() => localize("tunnels.status.loading"));
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    private bool _isBusy;
    [ObservableProperty] private bool _autoRefresh = true;
    public bool IsActive => !_lifetime.IsCancellationRequested;
    public string ProfileName => profile.Name;
    private bool CanRefresh => IsActive && !IsBusy;

    public async Task StartAsync()
    {
        await RefreshAsync();
        while (IsActive)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(2), _lifetime.Token); }
            catch (OperationCanceledException) { return; }
            if (AutoRefresh) await LoadAsync(automatic: true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAsync() => LoadAsync(automatic: false);

    private async Task LoadAsync(bool automatic)
    {
        if (!CanRefresh) return;
        IsBusy = true;
        try
        {
            var entries = await client.GetLogsAsync(profile.Id, _lifetime.Token);
            if (!IsActive || (automatic && !AutoRefresh)) return;
            LogsText = string.Join(Environment.NewLine, entries.Select(log => $"{log.Timestamp:HH:mm:ss} {log.Level}: {log.Message}"));
            StatusText = entries.Count == 0 ? Message("tunnels.logs_empty") : Message("tunnels.logs_updated", DateTime.Now);
        }
        catch (Exception ex)
        {
            if (!IsActive || (automatic && !AutoRefresh)) return;
            var problem = Problem(ex);
            StatusText = LogsText.Length == 0 ? problem : Message("tunnels.logs_stale", problem);
        }
        finally { IsBusy = false; }
    }

    public void Dispose()
    {
        if (!IsActive) return;
        _lifetime.Cancel();
        LogsText = string.Empty;
        StatusText = Message("tunnels.logs_disconnected");
        OnPropertyChanged(nameof(IsActive));
        RefreshCommand.NotifyCanExecuteChanged();
    }
}

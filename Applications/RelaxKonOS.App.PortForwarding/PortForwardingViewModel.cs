using RelaxKonOS.AppSDK;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace RelaxKonOS.App.PortForwarding;

/// <summary>UI state for the device-local SSH forward manager.</summary>
public sealed partial class PortForwardingViewModel : ObservableObject, IDisposable
{
    private readonly IPortForwardingService _service;
    private readonly Func<string, string> _localize;
    private PortForwardingSettings _savedConnection;
    private bool _applyingConnection;
    private bool _editorOpen;
    private bool _disposed;
    private readonly CancellationTokenSource _windowLifetime = new();
    private Guid? _editorForwardId;
    private PortForwardInfo? _editorForwardBaseline;

    public PortForwardingViewModel(IPortForwardingService service, Func<string, string> localize)
    {
        _service = service;
        _localize = localize;
        _savedConnection = service.GetSettings().Normalize();
        ApplySavedConnection();
        Forwards = new ObservableCollection<PortForwardInfo>();
        RefreshForwards();
        _service.ForwardsChanged += OnForwardsChanged;
    }

    public ObservableCollection<PortForwardInfo> Forwards { get; }
    public Func<string, string> Labels => key => _localize(key);

    [ObservableProperty] private string _targetAddress = "http://localhost:7000";
    [ObservableProperty] private string _preferredLocalPortText = "7000";
    [ObservableProperty] private string _sshHost = string.Empty;
    [ObservableProperty] private string _sshUser = string.Empty;
    [ObservableProperty] private string _sshPortText = "22";
    // Deliberately not part of PortForwardingSettings: passwords are never written to disk.
    [ObservableProperty] private string _sshPassword = string.Empty;
    [ObservableProperty] private PortForwardInfo? _selectedForward;
    private Func<string>? _status;
    public string StatusText => _status?.Invoke() ?? _localize("port_forwarding.status.ready");

    public void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs args) =>
        OnPropertyChanged(string.Empty);

    public bool HasStatus => _status is not null;

    private void SetStatus(Func<string>? status)
    {
        _status = status;
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasStatus));
    }

    private Func<string> Message(string key, params object?[] arguments) => () =>
        arguments.Length == 0 ? _localize(key) : string.Format(System.Globalization.CultureInfo.CurrentCulture, _localize(key), arguments);
    [ObservableProperty] private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyList))]
    private bool _accessDenied;
    public bool ShowEmptyList => !AccessDenied && Forwards.Count == 0;
    public bool HasSelectedForward => SelectedForward is not null;
    [ObservableProperty] private string? _filter;
    [ObservableProperty] private IReadOnlyList<PortForwardInfo> _visibleForwards = [];
    private Guid? _filteredSelection;
    public bool NoMatches => !AccessDenied && Forwards.Count > 0 && VisibleForwards.Count == 0;
    public bool HasFilter => !string.IsNullOrEmpty(Filter);

    partial void OnFilterChanged(string? value)
    {
        OnPropertyChanged(nameof(HasFilter));
        FilterRows();
    }

    private void FilterRows()
    {
        var id = SelectedForward?.Id ?? _filteredSelection;
        var terms = (Filter ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        VisibleForwards = Forwards.Where(row => terms.All(term =>
            row.Target.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            row.LocalUri.AbsoluteUri.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            row.PathAndQuery.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
        SelectedForward = VisibleForwards.FirstOrDefault(row => row.Id == id);
        _filteredSelection = SelectedForward is null && Forwards.Any(row => row.Id == id) ? id : null;
        OnPropertyChanged(nameof(NoMatches));
    }
    public Func<PortForwardInfo?, Task>? ShowForwardEditorAsync { get; set; }
    public Func<Task>? CloseForwardEditorAsync { get; set; }

    [RelayCommand]
    private async Task OpenCreateForwardAsync()
    {
        if (_disposed || IsBusy || _editorOpen) return;
        TargetAddress = "http://localhost:7000";
        PreferredLocalPortText = "7000";
        _editorOpen = true;
        _editorForwardId = null;
        try { await (ShowForwardEditorAsync?.Invoke(null) ?? Task.CompletedTask); }
        finally { EndEditor(); }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedForward))]
    private async Task OpenEditForwardAsync(PortForwardInfo? forward)
    {
        if (_disposed || IsBusy || _editorOpen) return;
        forward ??= SelectedForward;
        if (forward is null) return;
        SelectedForward = forward;
        TargetAddress = $"{forward.Scheme}://{forward.RemoteHost}:{forward.RemotePort}{forward.PathAndQuery}";
        PreferredLocalPortText = forward.LocalPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _editorOpen = true;
        _editorForwardId = forward.Id;
        _editorForwardBaseline = forward;
        try { await (ShowForwardEditorAsync?.Invoke(forward) ?? Task.CompletedTask); }
        finally { EndEditor(); }
    }

    internal void BeginEditorFeedback() => SetStatus(null);

    private void EndEditor()
    {
        _editorOpen = false;
        _editorForwardId = null;
        _editorForwardBaseline = null;
        EditorTargetChanged = false;
        SshPassword = string.Empty;
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpdateSelectedCommand))]
    private bool _editorTargetChanged;

    private bool CanUpdate => HasSelectedForward && !EditorTargetChanged;

    private static bool MatchesOriginal(PortForwardInfo current, PortForwardInfo original) =>
        current.Id == original.Id && current.StartedAt == original.StartedAt &&
        (current.RemoteHost, current.RemotePort, current.LocalPort, current.Scheme, current.PathAndQuery) ==
        (original.RemoteHost, original.RemotePort, original.LocalPort, original.Scheme, original.PathAndQuery);

    partial void OnTargetAddressChanged(string value) => ClearEditorFeedback();
    partial void OnPreferredLocalPortTextChanged(string value) => ClearEditorFeedback();

    private void ClearEditorFeedback()
    {
        if (_editorOpen && !IsBusy && !EditorTargetChanged) SetStatus(null);
    }

    public bool HasInvalidSshPort => !int.TryParse(SshPortText, out var port) || port is < 1 or > 65535;
    public bool HasConnectionChanges =>
        SshHost != (_savedConnection.SshHost ?? string.Empty) ||
        SshUser != (_savedConnection.SshUser ?? string.Empty) ||
        SshPortText != _savedConnection.SshPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
    private bool CanSaveConnection => !_disposed && !AccessDenied && !IsBusy && HasConnectionChanges && !HasInvalidSshPort;
    private bool CanResetConnection => !_disposed && !IsBusy && HasConnectionChanges;

    partial void OnSshHostChanged(string value) => ConnectionEdited();
    partial void OnSshUserChanged(string value) => ConnectionEdited();
    partial void OnSshPortTextChanged(string value) => ConnectionEdited();
    partial void OnAccessDeniedChanged(bool value) => UpdateConnectionCommands();
    partial void OnIsBusyChanged(bool value) => UpdateConnectionCommands();

    private void ConnectionEdited()
    {
        if (_applyingConnection) return;
        // A one-use password belongs to the destination for which it was entered.
        SshPassword = string.Empty;
        SetStatus(null);
        UpdateConnectionCommands();
    }

    private void UpdateConnectionCommands()
    {
        OnPropertyChanged(nameof(HasConnectionChanges));
        OnPropertyChanged(nameof(HasInvalidSshPort));
        SaveConnectionSettingsCommand.NotifyCanExecuteChanged();
        ResetConnectionCommand.NotifyCanExecuteChanged();
    }

    private void ApplySavedConnection()
    {
        _applyingConnection = true;
        try
        {
            SshHost = _savedConnection.SshHost ?? string.Empty;
            SshUser = _savedConnection.SshUser ?? string.Empty;
            SshPortText = _savedConnection.SshPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        finally { _applyingConnection = false; }
        UpdateConnectionCommands();
    }

    [RelayCommand(CanExecute = nameof(CanResetConnection))]
    private void ResetConnection()
    {
        if (!CanResetConnection) return;
        SshPassword = string.Empty;
        ApplySavedConnection();
        SetStatus(null);
    }

    [RelayCommand(CanExecute = nameof(CanSaveConnection))]
    private void SaveConnectionSettings()
    {
        if (!CanSaveConnection) return;
        SaveConnectionSettingsCore(reportSuccess: true);
    }

    private bool SaveConnectionSettingsCore(bool reportSuccess)
    {
        if (!int.TryParse(SshPortText, out var sshPort) || sshPort is < 1 or > 65535)
        {
            SetStatus(Message("port_forwarding.error.ssh_port_invalid"));
            return false;
        }
        var settings = new PortForwardingSettings(SshHost, SshUser, sshPort).Normalize();
        try { _service.SaveSettings(settings); }
        catch (Exception ex) { SetStatus(() => ex.Message); return false; }
        _savedConnection = settings;
        ApplySavedConnection();
        if (reportSuccess)
            SetStatus(Message("port_forwarding.status.settings_saved"));
        return true;
    }

    [RelayCommand]
    private async Task StartAsync()
    {
        if (_disposed || IsBusy) return;
        if (_editorOpen && _editorForwardId is not null)
        { SetStatus(Message("port_forwarding.error.target_changed")); return; }
        PortForwardRequest request;
        try { request = ParseRequest(); }
        catch (ArgumentException ex) { SetStatus(() => ex.Message); return; }
        if (!SaveConnectionSettingsCore(reportSuccess: false)) return;
        var succeeded = await RunAsync(async () =>
        {
            var forward = await _service.StartAsync(request, SshPassword);
            if (_disposed) return;
            Filter = null;
            SelectedForward = forward;
            SetStatus(Message("port_forwarding.status.started", forward.LocalUri));
        });
        if (succeeded)
        {
            SshPassword = string.Empty;
            if (CloseForwardEditorAsync is not null)
                await CloseForwardEditorAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task UpdateSelectedAsync()
    {
        if (_disposed || IsBusy) return;
        var selectedId = _editorOpen ? _editorForwardId : SelectedForward?.Id;
        if (EditorTargetChanged || selectedId is null || !TryReadForwards(out var current) ||
            !current.Any(row => row.Id == selectedId && (_editorForwardBaseline is null || MatchesOriginal(row, _editorForwardBaseline))))
        {
            EditorTargetChanged = _editorOpen;
            SetStatus(Message(AccessDenied ? "port_forwarding.permission.required" : "port_forwarding.error.target_changed"));
            return;
        }
        PortForwardRequest request;
        try { request = ParseRequest(); }
        catch (ArgumentException ex) { SetStatus(() => ex.Message); return; }
        if (!SaveConnectionSettingsCore(reportSuccess: false)) return;
        var succeeded = await RunAsync(async () =>
        {
            var forward = await _service.UpdateAsync(selectedId.Value, request, SshPassword);
            if (_disposed) return;
            if (_editorOpen) _editorForwardBaseline = forward;
            Filter = null;
            SelectedForward = forward;
            SetStatus(Message("port_forwarding.status.updated", forward.LocalUri));
        });
        if (succeeded)
        {
            SshPassword = string.Empty;
            if (CloseForwardEditorAsync is not null)
                await CloseForwardEditorAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedForward))]
    private async Task RemoveSelectedAsync()
    {
        if (SelectedForward is null) return;
        var selected = SelectedForward;
        await RunAsync(async () =>
        {
            await _service.RemoveAsync(selected.Id);
            if (_disposed) return;
            SelectedForward = null;
            SetStatus(Message("port_forwarding.status.stopped"));
        });
    }

    [RelayCommand(CanExecute = nameof(HasSelectedForward))]
    private async Task TestSelectedAsync()
    {
        var forward = SelectedForward;
        if (forward is null) return;
        await RunAsync(async () =>
        {
            using var handler = new HttpClientHandler
            {
                // The probe only reaches the fixed localhost URI emitted by PortForwardInfo.
                // It checks tunnel reachability; it does not change the browser's certificate policy.
                ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
                AllowAutoRedirect = false,
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, forward.LocalUri);
                using var response = await client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, _windowLifetime.Token);
                if (_disposed) return;
                SetStatus(Message("port_forwarding.status.test_succeeded", (int)response.StatusCode, response.ReasonPhrase ?? string.Empty));
            }
            catch (TaskCanceledException)
            {
                throw new InvalidOperationException(_localize("port_forwarding.error.target_timeout"));
            }
            catch (HttpRequestException)
            {
                throw new InvalidOperationException(_localize("port_forwarding.error.target_unreachable"));
            }
        });
    }

    [RelayCommand]
    private void Refresh() => RefreshForwards();

    partial void OnSelectedForwardChanged(PortForwardInfo? value)
    {
        OnPropertyChanged(nameof(HasSelectedForward));
        OpenEditForwardCommand.NotifyCanExecuteChanged();
        UpdateSelectedCommand.NotifyCanExecuteChanged();
        RemoveSelectedCommand.NotifyCanExecuteChanged();
        TestSelectedCommand.NotifyCanExecuteChanged();
        if (value is null || _editorOpen) return;
        TargetAddress = $"{value.Scheme}://{value.RemoteHost}:{value.RemotePort}{value.PathAndQuery}";
        PreferredLocalPortText = value.LocalPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private async Task<bool> RunAsync(Func<Task> operation)
    {
        if (_disposed || IsBusy) return false;
        IsBusy = true;
        try
        {
            await operation();
            return !_disposed;
        }
        catch (Exception ex)
        {
            if (!_disposed) SetStatus(() => ex.Message);
            return false;
        }
        finally
        {
            IsBusy = false;
            RefreshForwards();
        }
    }

    private PortForwardRequest ParseRequest()
    {
        var raw = TargetAddress.Trim();
        Uri.TryCreate(raw.Contains("://", StringComparison.Ordinal) ? raw : "http://" + raw, UriKind.Absolute, out var uri);
        if (uri is null || uri.Port is < 1 or > 65535 || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException(_localize("port_forwarding.error.target_invalid"));
        int? preferred = null;
        if (!string.IsNullOrWhiteSpace(PreferredLocalPortText))
        {
            if (!int.TryParse(PreferredLocalPortText, out var parsed) || parsed is < 1 or > 65535)
                throw new ArgumentException(_localize("port_forwarding.error.local_port_invalid"));
            preferred = parsed;
        }
        var request = new PortForwardRequest(uri.Host, uri.Port, uri.Scheme, preferred, uri.PathAndQuery);
        PortForwardRequest.Validate(request, _localize);
        return request;
    }

    private void OnForwardsChanged(object? sender, EventArgs args)
        => Dispatcher.UIThread.Post(RefreshForwards);

    private bool TryReadForwards(out IReadOnlyList<PortForwardInfo> current)
    {
        try
        {
            current = _service.List();
            AccessDenied = false;
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or OperationCanceledException)
        {
            current = [];
            AccessDenied = true;
            SetStatus(_editorOpen ? Message("port_forwarding.permission.required") : null);
            SshPassword = string.Empty;
            SelectedForward = null;
            Forwards.Clear();
            if (Filter is null) FilterRows();
            else Filter = null;
            OnPropertyChanged(nameof(ShowEmptyList));
            return false;
        }
    }

    private void RefreshForwards()
    {
        if (_disposed || !TryReadForwards(out var current)) return;
        if (_editorForwardBaseline is { } original && !IsBusy && !current.Any(row => MatchesOriginal(row, original)))
        {
            EditorTargetChanged = true;
            SetStatus(Message("port_forwarding.error.target_changed"));
        }
        Forwards.Clear();
        foreach (var forward in current) Forwards.Add(forward);
        FilterRows();
        OnPropertyChanged(nameof(ShowEmptyList));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _windowLifetime.Cancel();
        _service.ForwardsChanged -= OnForwardsChanged;
        SshPassword = string.Empty;
    }
}

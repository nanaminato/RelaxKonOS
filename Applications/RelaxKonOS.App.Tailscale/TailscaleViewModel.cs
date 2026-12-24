using RelaxKonOS.Protocol.Common;
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Tailscale;

namespace RelaxKonOS.App.Tailscale;

/// <summary>Read-only device list. Mutations and recovery are owned by TailscaleObservationViewModel.</summary>
public sealed partial class TailscaleViewModel : ObservableObject
{
    public Func<string, string> Labels => key => _localize(key, key);

    private static readonly TimeSpan AutoRefreshInterval = TimeSpan.FromSeconds(15);
    private readonly IExternalTailscale _client;
    private readonly ISystemLanguage _language;
    private readonly Func<string, string, string> _localize;
    private CancellationTokenSource? _lifetime;
    private HostSettingsConnection? _connection;
    private DispatcherTimer? _timer;
    private int _generation;
    private int _autoRefreshGate;
    private TailscaleObservationViewModel? review;
    private Observation<TailscaleNodeItem>? displayed;
    public System.Windows.Input.ICommand PageRefresh => review?.RefreshCommand ?? RefreshCommand;

    internal void SelectReview(TailscaleObservationViewModel? next)
    {
        if (review == next) return;
        if (review != null) review.PropertyChanged -= ReviewChanged;
        review = next;
        ++_statusRequest;
        if (next != null)
        {
            next.PropertyChanged += ReviewChanged;
            Display(next.CurrentStatus);
        }
        else
        {
            displayed = null;
            if (_lifetime != null) _ = RefreshAsync();
        }
        OnPropertyChanged(nameof(PageRefresh));
    }

    private void ReviewChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (review == sender && review != null && displayed != review.CurrentStatus)
            Display(review.CurrentStatus);
    }

    private void Display(Observation<TailscaleNodeItem>? current)
    {
        displayed = current;
        if (current == null)
        {
            _status = null;
            _statusReadAt = null;
            _statusKey = "tailscale.never_updated";
            Peers.Clear();
            FilteredPeers.Clear();
            SelectedPeer = null;
        }
        else
        {
            ApplyStatus(current);
            _statusKey = "tailscale.state." + _stateKey;
        }
        Notify();
    }

    private string _statusKey = "tailscale.loading";
    private TailscaleNodeItem? _status;
    private string _stateKey = "unavailable";

    private static string? Backend(TailscaleNodeItem? node) => node?.State switch
    {
        TailscaleNodeState.Connected => "Running",
        TailscaleNodeState.Offline => "Stopped",
        TailscaleNodeState.NeedsLogin => "NeedsLogin",
        TailscaleNodeState.NeedsMachineAuth => "NeedsMachineAuth",
        TailscaleNodeState.Starting => "Starting",
        _ => null
    };
    private DateTimeOffset? _statusReadAt;
    private long _statusRequest;
    private string _peerFilter = "";
    public TailscaleViewModel(IExternalTailscale client,
        ISystemLanguage language, Func<string, string, string> localize)
    { _client = client; _language = language; _localize = localize; }
    public Func<TailscalePreferences, IReadOnlyList<TailscaleExitNodeItem>, string?, bool, Task<TailscalePreferences?>>? EditPreferencesDialogAsync { get; set; }
    public Func<Task>? OpenAdminConsoleHandler { get; set; }
    public Func<Task>? ShowAboutHandler { get; set; }
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private TailscalePeerItem? _selectedPeer;
    public ObservableCollection<TailscalePeerItem> Peers { get; } = [];
    public ObservableCollection<TailscalePeerItem> FilteredPeers { get; } = [];
    public string Target => _connection?.ServiceId ?? "";
    public string StatusText => Text(_statusKey);
    public string LastUpdatedText => _statusReadAt is { } at
        ? string.Format(CultureInfo.CurrentCulture, Text("tailscale.auto_updated"), at.ToLocalTime().ToString("T", CultureInfo.CurrentCulture))
        : Text("tailscale.never_updated");
    public bool HasStatus => _status is not null;
    public bool PeersRestricted => _status?.IdentitiesRestricted == true;
    public string PeerSummary => _status?.Peers != null
        ? string.Format(CultureInfo.CurrentCulture, Text("tailscale.peer_summary"), Peers.Count, Peers.Count(peer => peer.Online))
        : _status?.Self != null ? Text("tailscale.peers_incomplete") : "";
    public bool NoPeers => !PeersRestricted && Peers.Count == 0 && _status?.Peers is { Count: 0 };
    public bool NoMatchingPeers => Peers.Count > 0 && FilteredPeers.Count == 0;
    public string PeerFilter
    {
        get => _peerFilter;
        set { if (_peerFilter == value) return; _peerFilter = value; OnPropertyChanged(); ApplyFilter(); Notify(); }
    }
    public TailscaleAccountDto? Account => _status?.Account;
    public bool AccountRestricted => _status?.IdentitiesRestricted == true || SignedIn && _status?.Account == null;
    public string AccountName => Account is { } account
        ? account.DisplayName is { Length: > 0 } name ? name : account.LoginName : Text("tailscale.account_unknown");
    public string AccountLogin => Account?.LoginName ?? "";
    public string AccountLine => Account is { } account
        ? account.DisplayName is { Length: > 0 } name ? name + " · " + account.LoginName : account.LoginName : "";
    public string AccountInitials
    {
        get
        {
            var text = Account?.DisplayName is { Length: > 0 } name ? name : Account?.LoginName;
            return string.IsNullOrEmpty(text) ? "?" : text[..1].ToUpper(CultureInfo.CurrentCulture);
        }
    }
    public string AccountHeader => Account is { } account
        ? account.DisplayName is { Length: > 0 } name ? name + " · " + account.LoginName : account.LoginName
        : Text("tailscale.account_unknown");
    public string TailnetDisplay => _status?.Network ?? "";
    public string SelfLine => _status?.Self is { } self
        ? string.Format(CultureInfo.CurrentCulture, Text("tailscale.this_device_line"), self.HostName, self.Addresses.FirstOrDefault() ?? "")
        : "";
    public string HostVersion => _status?.Version ?? "";
    public string DeviceName => _status?.Self?.HostName ?? "";
    public string BackendStateText => Backend(_status) is { Length: > 0 } backend ? BackendText(backend) : "";
    public bool SelectedPeerVisible => SelectedPeer is not null;
    public string ConnectionBadge => ConnectionStateText;
    public bool IsLoginRequired => _status?.State == TailscaleNodeState.NeedsLogin;
    private bool SignedIn => _status?.State is TailscaleNodeState.Connected or TailscaleNodeState.Offline;
    public bool IsConnected => SignedIn && _status!.State == TailscaleNodeState.Connected;
    public bool IsDisconnected => SignedIn && !IsConnected;
    public bool IsAttention => _statusReadAt.HasValue && !SignedIn;
    public string ConnectionStateText => !_statusReadAt.HasValue ? Text("tailscale.backend_unknown")
        : _status?.State == TailscaleNodeState.Expired ? Text("tailscale.key_expired")
        : _stateKey != "observed" ? StateText(_stateKey)
        : BackendText(Backend(_status));
    public string ConnectionDetailText
    {
        get
        {
            var parts = new List<string>();
            if (_status?.Version is { Length: > 0 } version)
                parts.Add(string.Format(CultureInfo.CurrentCulture, Text("tailscale.version_format"), version));
            if (_status?.Self is { } self)
            {
                if (self.HostName.Length > 0)
                    parts.Add(string.Format(CultureInfo.CurrentCulture, Text("tailscale.self_format"), self.HostName));
                if (self.Addresses.Count > 0) parts.Add(string.Join(", ", self.Addresses));
            }
            if (parts.Count == 0 && _statusReadAt.HasValue && _stateKey != "observed") parts.Add(StateText(_stateKey));
            return string.Join(" · ", parts);
        }
    }
    public bool CanRefresh => !IsBusy && _lifetime is not null;
    public bool CanAuthorizePeers => review == null && CanRefresh && PeersRestricted && CurrentConnection;
    private bool CurrentConnection => _connection is { } connection && _client.IsCurrent(connection);
    public async Task ActivateAsync()
    {
        if (_lifetime is not null) return;
        _lifetime = new CancellationTokenSource();
        _client.SessionChanged += SessionChanged;
        _language.LanguageChanged += LanguageChanged;
        StartAutoRefresh();
        await RefreshAsync();
    }
    public void Deactivate()
    {
        _client.SessionChanged -= SessionChanged;
        _language.LanguageChanged -= LanguageChanged;
        StopAutoRefresh();
        _generation++;
        _lifetime?.Cancel(); _lifetime?.Dispose(); _lifetime = null;
        Clear(); IsBusy = false;
    }

    private void StartAutoRefresh()
    {
        StopAutoRefresh();
        _timer = new DispatcherTimer { Interval = AutoRefreshInterval };
        _timer.Tick += async (_, _) => await AutoRefreshAsync();
        _timer.Start();
    }
    private void StopAutoRefresh()
    {
        _timer?.Stop();
        _timer = null;
    }
    private void SessionChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_lifetime is null || CurrentConnection) return;
        var active = _lifetime is not null;
        Deactivate();
        _statusKey = "tailscale.session_changed";
        if (active)
        {
            _lifetime = new CancellationTokenSource();
            _client.SessionChanged += SessionChanged;
            _language.LanguageChanged += LanguageChanged;
            StartAutoRefresh();
            _ = RefreshAsync();
        }
        Notify();
    });
    private void LanguageChanged(object? sender, SystemLanguageChangedEventArgs e)
    {
        OnPropertyChanged(nameof(Labels));
        foreach (var peer in Peers) peer.RefreshLanguage();
        Notify();
    }
    private string Text(string key) => _localize(key, key);
    private string StateText(string state)
    {
        var key = "tailscale.state." + state;
        return _localize(key, "").Length > 0 ? Text(key) : Text("tailscale.error");
    }
    private string BackendText(string? state) => state is { Length: > 0 } && _localize("tailscale.backend." + state, "").Length > 0
        ? Text("tailscale.backend." + state) : Text("tailscale.backend_unknown");
    private string ProblemText(string key) => _localize(key, "").Length > 0 ? Text(key) : Text("tailscale.error");
    private string ProblemOrGeneric(string? code) => code is not null && _localize(code, "").Length > 0 ? code : "tailscale.error";
    private void Clear()
    {

        ++_statusRequest;
        _connection = null;
        _status = null;
        _statusReadAt = null;
        Peers.Clear();
        FilteredPeers.Clear();
        SelectedPeer = null;
        Notify();
    }
    private bool Current(int generation, HostSettingsConnection connection, CancellationToken ct)
        => generation == _generation && !ct.IsCancellationRequested && _lifetime is not null && _client.IsCurrent(connection);
    partial void OnIsBusyChanged(bool value) => Notify();
    partial void OnSelectedPeerChanged(TailscalePeerItem? value) => OnPropertyChanged(nameof(SelectedPeerVisible));

    private void Notify()
    {
        OnPropertyChanged(string.Empty);
        RefreshCommand.NotifyCanExecuteChanged();
        AuthorizePeersCommand.NotifyCanExecuteChanged();
        OpenAdminConsoleCommand.NotifyCanExecuteChanged();
    }

    private void ApplyStatus(Observation<TailscaleNodeItem> observation)
    {
        var status = observation.Items.SingleOrDefault();
        var sameNode = _status != null && status != null && _status.Self?.Id == status.Self?.Id &&
            _status.Network == status.Network && _status.Account?.LoginName == status.Account?.LoginName &&
            _status.IdentitiesRestricted == status.IdentitiesRestricted && _status.ScopeRef == status.ScopeRef;
        _stateKey = status?.State switch
        {
            TailscaleNodeState.NotInstalled => "not-installed",
            TailscaleNodeState.TimedOut => "timeout",
            TailscaleNodeState.InvalidResponse => "invalid-response",
            _ when observation.Summary.Outcome == ObservationOutcome.Unsupported => "unsupported",
            _ when Backend(status) != null => "observed",
            _ => "unavailable"
        };
        _status = status;
        _statusReadAt = observation.Summary.ObservedAtUtc;
        var selected = sameNode ? SelectedPeer?.Id : null;
        Peers.Clear();
        if (status?.Self is { } self) Peers.Add(new TailscalePeerItem(self, _localize, true));
        foreach (var peer in status?.Peers ?? []) Peers.Add(new TailscalePeerItem(peer, _localize, false));
        SelectedPeer = selected is null ? null : Peers.FirstOrDefault(peer => peer.Id == selected);
        ApplyFilter();
        Notify();
    }
    private void ApplyFilter()
    {
        var filter = _peerFilter.Trim();
        FilteredPeers.Clear();
        foreach (var peer in Peers)
            if (filter.Length == 0 || peer.Matches(filter)) FilteredPeers.Add(peer);
        OnPropertyChanged(nameof(NoMatchingPeers));
        OnPropertyChanged(nameof(NoPeers));
    }
    private static bool Handled(Exception exception) => exception is HttpRequestException or TailscaleRequestException or InvalidOperationException
        or System.Text.Json.JsonException or IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException;
    private void Failure(Exception exception)
    {
        var problem = ProblemCode(exception);
        var code = problem == "tailscale.elevation_required" ? "tailscale.authorization_required" : ProblemOrGeneric(problem);
        _statusKey = code;
        Notify();
    }
    private static string? ProblemCode(Exception exception) => exception switch
    {
        TailscaleRequestException auth when auth.Code.StartsWith("tailscale.", StringComparison.Ordinal) => auth.Code,
        HttpRequestException error when error.Message.StartsWith("tailscale.", StringComparison.Ordinal) => error.Message,
        InvalidOperationException error when error.Message.StartsWith("tailscale.", StringComparison.Ordinal) => error.Message,
        InvalidDataException error when error.Message.StartsWith("tailscale.", StringComparison.Ordinal) => error.Message,
        System.Text.Json.JsonException or IOException or UnauthorizedAccessException or OperationCanceledException => "tailscale.error",
        _ => null,
    };
    private async Task RunAsync(Func<int, HostSettingsConnection, CancellationToken, Task> action)
    {
        if (!CanRefresh) return;
        var generation = _generation;
        var ct = _lifetime!.Token;
        IsBusy = true;
        try
        {
            var connection = _client.CaptureConnection();
            if (_connection != connection) { Clear(); _connection = connection; }
            await action(generation, connection, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (Handled(ex))
        { if (generation == _generation && !ct.IsCancellationRequested) Failure(ex); }
        finally { if (generation == _generation) { IsBusy = false; Notify(); } }
    }

    private async Task<bool> ReadStatusCoreAsync(int generation, HostSettingsConnection connection, CancellationToken ct, bool updateMessage)
    {
        var request = ++_statusRequest;
        Observation<TailscaleNodeItem> status;
        try { status = await _client.GetStatusAsync(connection, ct); }
        catch (Exception ex) when (Handled(ex))
        {
            if (request != _statusRequest || !Current(generation, connection, ct)) return false;
            _status = null; _statusReadAt = null;
            Peers.Clear(); FilteredPeers.Clear(); SelectedPeer = null;
            throw;
        }
        if (request != _statusRequest || !Current(generation, connection, ct)) return false;
        ApplyStatus(status);
        if (updateMessage) _statusKey = "tailscale.state." + _stateKey;
        return true;
    }
    private async Task AutoRefreshAsync()
    {
        if (_lifetime is null || IsBusy || review != null) return;
        if (Interlocked.CompareExchange(ref _autoRefreshGate, 1, 0) != 0) return;
        var generation = _generation; var token = _lifetime.Token;
        HostSettingsConnection? connection = null;
        try
        {
            connection = _client.CaptureConnection();
            if (_connection != connection) return;
            if (!await ReadStatusCoreAsync(generation, connection, token, updateMessage: false)) return;
            if (!Current(generation, connection, token)) return;
            if (_statusKey == "tailscale.auto_refresh_failed") _statusKey = "tailscale.state." + _stateKey;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (Handled(ex))
        {
            if (connection is not null && Current(generation, connection, token)) { _statusKey = "tailscale.auto_refresh_failed"; Notify(); }
        }
        finally { Interlocked.Exchange(ref _autoRefreshGate, 0); }
    }

    /// <summary>One background refresh cycle; the workspace timer drives this while the window is open.</summary>
    public Task AutoRefreshOnceAsync() => AutoRefreshAsync();

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    public Task RefreshAsync() => RunAsync(async (generation, connection, ct) =>
    {
        if (!await ReadStatusCoreAsync(generation, connection, ct, updateMessage: true)) return;
        Notify();
    });

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    public Task OpenAdminConsoleAsync() => OpenAdminConsoleHandler is { } open ? open() : Task.CompletedTask;
    [RelayCommand]
    public Task ShowAboutAsync() => ShowAboutHandler is { } show ? show() : Task.CompletedTask;
    [RelayCommand(CanExecute = nameof(CanAuthorizePeers))]
    public Task AuthorizePeersAsync() => RunAsync(async (generation, connection, ct) =>
    {
        var granted = await _client.RequestPeerAccessAsync(connection, ct);
        if (!granted) { if (Current(generation, connection, ct)) { _statusKey = "tailscale.authorization_required"; Notify(); } return; }
        if (!Current(generation, connection, ct)) return;
        if (!await ReadStatusCoreAsync(generation, connection, ct, updateMessage: false)) return;
        _statusKey = PeersRestricted ? "tailscale.authorization_required" : "tailscale.authorization_granted";
        Notify();
    });

}

public sealed class TailscalePeerItem(TailscalePeerDto peer, Func<string, string, string> localize, bool self) : ObservableObject
{
    public string Id => peer.Id;
    public string HostName => peer.HostName;
    public string DnsName => peer.DnsName;
    public string Addresses => string.Join(", ", peer.Addresses);
    public string IpAddress => peer.Addresses.FirstOrDefault() ?? "";
    public string Owner => peer.Owner ?? "";
    public string Os => peer.Os ?? "";
    public string OsLabel => peer.Os switch
    {
        "windows" => "Windows", "linux" => "Linux", "macOS" => "macOS", "iOS" => "iOS", "android" => "Android",
        "tvOS" => "tvOS", "freebsd" => "FreeBSD", "openbsd" => "OpenBSD", "illumos" => "illumos", "solaris" => "Solaris",
        { Length: > 0 } os => os, _ => "",
    };
    public string Tags => string.Join("  ", (peer.Tags ?? []).Select(tag => "#" + tag));
    public string Status => peer.Expired ? localize("tailscale.key_expired", "") : localize(peer.Online ? "tailscale.online" : "tailscale.offline", "");
    public string Role => localize(self ? "tailscale.role_self" : peer.ExitNode ? "tailscale.role_exit_node"
        : peer.ExitNodeOption ? "tailscale.role_exit_node_option" : "tailscale.role_peer", "");
    public string LastSeenText => peer.Online ? localize("tailscale.last_seen_now", "")
        : peer.LastSeen is { } seen ? string.Format(System.Globalization.CultureInfo.CurrentCulture,
            localize("tailscale.last_seen_format", ""), seen.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture)) : "";
    public string KeyExpiryText => peer.KeyExpiry is { } expiry
        ? expiry.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture) : "";
    public bool Online => peer.Online;
    public bool CanBeExitNode => peer.ExitNodeOption;
    public bool IsExitNode => peer.ExitNode;
    internal bool IsSelf => self;
    internal bool Matches(string filter) => peer.HostName.Contains(filter, StringComparison.OrdinalIgnoreCase)
        || peer.DnsName.Contains(filter, StringComparison.OrdinalIgnoreCase)
        || (peer.Owner ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase)
        || (peer.Os ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase)
        || peer.Addresses.Any(address => address.Contains(filter, StringComparison.OrdinalIgnoreCase));
    internal void RefreshLanguage()
    {
        OnPropertyChanged(nameof(Status)); OnPropertyChanged(nameof(Role)); OnPropertyChanged(nameof(LastSeenText));
    }
}

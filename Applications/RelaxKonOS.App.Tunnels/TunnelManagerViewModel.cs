using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Installations;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Tunnels;

namespace RelaxKonOS.App.Tunnels;

/// <summary>Shared state for the tunnel list, runtime page, and independent child windows.</summary>
public sealed partial class TunnelManagerViewModel(IServerTunnels client, bool canManage, Func<string, string> localize) : TunnelObservableObject(localize), IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    public ObservableCollection<TunnelServerProfileDto> Profiles { get; } = [];
    public ObservableCollection<TunnelDefinitionDto> Tunnels { get; } = [];

    [ObservableProperty] private TunnelServerProfileDto? _selectedProfile;
    [ObservableProperty] private TunnelDefinitionDto? _selectedTunnel;
    [ObservableProperty] private TunnelRuntimeDto? _runtime;
    public string RuntimeText => !RuntimeFailed && Runtime is { } runtime ? FormatRuntime(runtime) : "—";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RuntimeText))] private bool _runtimeFailed;
    [ObservableProperty] private bool _profilesFailed;
    public string ProfileSummary => _profilesCurrent ? Profiles.Count.ToString() : "—";
    public string TunnelSummary => !_definitionsLoaded || DefinitionsStale ? "—" :
        Format("tunnels.summary", Tunnels.Count, ConnectedTunnelCount, SavedTunnelCount);
    public bool OverviewIncomplete => ProfilesFailed || RuntimeFailed || DefinitionsStale;
    [ObservableProperty] private TunnelMessage _statusText = new(() => localize("tunnels.status.loading"));
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isOperationLogExpanded;
    [ObservableProperty] private string _operationLog = string.Empty;
    partial void OnStatusTextChanged(TunnelMessage value)
    {
        var text = value.Resolve();
        if (!IsBusy || string.IsNullOrWhiteSpace(text) || text == _lastOperationMessage) return;
        _lastOperationMessage = text;
        OperationLog = string.Join(Environment.NewLine,
            OperationLog.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
                .Append($"[{DateTime.Now:HH:mm:ss}] {text}").TakeLast(200));
    }
    private string _lastOperationMessage = string.Empty;
    [ObservableProperty] private string _frpsBindAddress = "0.0.0.0";
    [ObservableProperty] private int _frpsBindPort = 7000;
    [ObservableProperty] private string _frpsAllowPorts = string.Empty;
    [ObservableProperty] private bool _isFrpsLoaded;
    [ObservableProperty] private bool _frpsLoadFailed;
    [ObservableProperty] private ManagedFrpsState _frpsState = ManagedFrpsState.NotConfigured;
    [ObservableProperty] private DateTimeOffset? _frpsStartedAt;
    [ObservableProperty] private TunnelMessage _frpsStateText;
    [ObservableProperty] private bool _hasFrpsProblem;

    public Func<TunnelServerProfileDto?, Task>? OpenProfileEditorAsync { get; set; }
    public Func<TunnelDefinitionDto?, Task>? OpenTunnelEditorAsync { get; set; }
    public Func<TunnelServerProfileDto, Task>? OpenLogsWindowAsync { get; set; }
    public Func<ManagedFrpsEditor, Task>? ShowManagedFrpsConfigurationAsync { get; set; }
    public Func<ManagedFrpsDiagnostics, Task>? ShowManagedFrpsDiagnosticsAsync { get; set; }
    public Func<string, string, Task<bool>>? RequestConfirmationAsync { get; set; }

    [ObservableProperty] private long _frpsRevision;
    [ObservableProperty] private long? _frpsAppliedRevision;
    public bool CanManage => canManage;
    internal CancellationToken Lifetime => _lifetime.Token;
    public bool IsConnected => !_lifetime.IsCancellationRequested;
    public bool HasSelectedProfile => SelectedProfile is not null;
    private long _definitionGeneration;
    private bool _profilesCurrent;
    private bool _definitionsLoaded;
    [ObservableProperty] private bool _definitionsStale;
    public bool HasSelectedTunnel => SelectedTunnel is not null;
    public bool ShowEmptyDefinitions => _definitionsLoaded && !DefinitionsStale && Tunnels.Count == 0 && !IsBusy;
    public bool NeedsServer => _profilesCurrent && Profiles.Count == 0 && !IsBusy && CanManage;
    private bool CanNewTunnel => CanManage && _profilesCurrent && Profiles.Count != 0 && !IsBusy && !_lifetime.IsCancellationRequested;
    private bool CanEditTunnel => CanNewTunnel && !DefinitionsStale && SelectedTunnel is { } selected
        && Tunnels.Contains(selected);
    private int ConnectedTunnelCount => Tunnels.Count(x => x.State == TunnelConnectionState.Connected);
    private int SavedTunnelCount => Tunnels.Count(x => x.State == TunnelConnectionState.SavedNotApplied);
    public Func<string, bool>? OpenComponent { get; init; }
    public bool HasComponentCenter => OpenComponent is not null;
    [ObservableProperty] private bool _componentOpenFailed;
    [ObservableProperty] private TunnelMessage _runtimeError;
    public string ClientRuntimeStatus => RuntimeFailed ? RuntimeError.Resolve() :
        Runtime is null ? Localize("tunnels.status.loading") : RuntimeText;
    public string ServerRuntimeStatus => FrpsLoadFailed ? FrpsError.Resolve() :
        IsFrpsLoaded ? FrpsStateLabel : Localize("tunnels.status.loading");

    [RelayCommand]
    private void ManageComponent(string id)
    {
        if (!IsConnected || id is not ("frpc" or "frps") || OpenComponent is null) return;
        ComponentOpenFailed = !OpenComponent(id);
    }

    [RelayCommand(CanExecute = nameof(CanRefreshFrps))]
    private async Task RefreshRuntimeAsync()
    {
        if (!CanRefreshFrps) return;
        IsBusy = true;
        try
        {
            await Task.WhenAll(LoadRuntimeAsync(), LoadFrpsAsync());
            if (IsConnected) StatusText = RuntimeFailed ? RuntimeError :
                FrpsLoadFailed ? FrpsError : Message("tunnels.status.ready");
        }
        catch (Exception ex) { if (IsConnected) StatusText = Problem(ex); }
        finally { IsBusy = false; }
    }

    public string FrpsRevisionText => string.Format(Localize("tunnels.frps.revision"), FrpsRevision);
    public string FrpsApplicationText => FrpsState == ManagedFrpsState.Unknown ? Localize("tunnels.problem.tunnel.frps_process_unverified")
        : FrpsState is not (ManagedFrpsState.Starting or ManagedFrpsState.Running) ? Localize("tunnels.frps.saved_stopped")
        : FrpsAppliedRevision is null ? Localize("tunnels.frps.applied_unknown")
        : FrpsAppliedRevision == FrpsRevision ? Localize("tunnels.frps.applied_current") : Localize("tunnels.problem.tunnel.frps_restart_required");
    partial void OnFrpsRevisionChanged(long value) { OnPropertyChanged(nameof(FrpsRevisionText)); OnPropertyChanged(nameof(FrpsApplicationText)); }
    partial void OnFrpsAppliedRevisionChanged(long? value) => OnPropertyChanged(nameof(FrpsApplicationText));
    public bool FrpsIsRunning => FrpsState == ManagedFrpsState.Running;
    public string FrpsStateLabel => Localize($"tunnels.frps.state.{FrpsState}");
    public string FrpsActionText => Localize(FrpsIsRunning ? "tunnels.frps.stop" : "tunnels.frps.start");
    public bool HasFrpsConfiguration => FrpsState != ManagedFrpsState.NotConfigured;
    public bool ShowFrpsAction => CanManage && FrpsState is ManagedFrpsState.Running or ManagedFrpsState.Stopped or ManagedFrpsState.Failed;
    public bool ShowFrpsDetails => IsFrpsLoaded && !FrpsLoadFailed;
    [ObservableProperty] private TunnelMessage _frpsError;
    public string FrpsEndpoint => FrpsBindAddress.Contains(':')
        ? $"[{FrpsBindAddress}]:{FrpsBindPort}" : $"{FrpsBindAddress}:{FrpsBindPort}";
    public string FrpsAllowedPortsSummary => string.IsNullOrWhiteSpace(FrpsAllowPorts) ? Localize("tunnels.frps.allow_ports_unset") : FrpsAllowPorts;
    public string FrpsStartedAtText => FrpsStartedAt is { } startedAt ? startedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : Localize("tunnels.frps.not_started");
    public bool IsFrpsLoading => !IsFrpsLoaded && !FrpsLoadFailed;

    public async Task StartAsync()
    {
        await RefreshAsync();
        _ = RefreshTunnelStatesPeriodicallyAsync();
    }
    public Task RefreshAfterChildAsync() => RefreshAsync();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy || !IsConnected) return;
        IsBusy = true;
        if (!IsFrpsLoaded) FrpsLoadFailed = false;
        try { await RefreshCoreAsync(); StatusText = FrpsLoadFailed ? FrpsError : Message("tunnels.status.ready"); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { StatusText = Problem(ex); }
        finally { IsBusy = false; }
    }

    private bool CanCreateProfile => CanManage && IsConnected && !IsBusy;
    public bool ShowEmptyProfiles => _profilesCurrent && Profiles.Count == 0 && !IsBusy;
    private bool HasCurrentProfile => IsConnected && _profilesCurrent && !IsBusy &&
        SelectedProfile is { } profile && Profiles.Contains(profile);

    [RelayCommand(CanExecute = nameof(CanCreateProfile))]
    private Task NewProfileAsync() => CanCreateProfile && OpenProfileEditorAsync is { } open ? open(null) : Task.CompletedTask;

    private bool CanEditProfile => CanManage && HasCurrentProfile;

    [RelayCommand(CanExecute = nameof(CanEditProfile))]
    private async Task EditProfileAsync()
    {
        if (!CanEditProfile || SelectedProfile is not { } profile || OpenProfileEditorAsync is null) return;
        TunnelServerProfileDto? current;
        IsBusy = true;
        try
        {
            current = await client.GetProfileAsync(profile.Id, Lifetime);
            if (!IsConnected) return;
            if (SelectedProfile?.Id != profile.Id) { StatusText = Message("tunnels.status.ready"); return; }
            if (current?.Id != profile.Id) { StatusText = Problem("tunnel.profile_not_found"); return; }
            StatusText = Message("tunnels.status.ready");
        }
        catch (Exception ex) { if (IsConnected) StatusText = Problem(ex); return; }
        finally { IsBusy = false; }
        await OpenProfileEditorAsync(current);
    }

    [RelayCommand(CanExecute = nameof(CanNewTunnel))]
    private Task NewTunnelAsync() => CanNewTunnel && OpenTunnelEditorAsync is { } open ? open(null) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanEditTunnel))]
    private Task EditTunnelAsync() => CanEditTunnel && SelectedTunnel is { } tunnel
        ? OpenTunnelEditorAsync?.Invoke(tunnel) ?? Task.CompletedTask
        : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(HasCurrentProfile))]
    private Task OpenLogsAsync() => HasCurrentProfile && SelectedProfile is { } profile && OpenLogsWindowAsync is { } open
        ? open(profile) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanEditProfile))]
    private Task ApplySelectedAsync() => RunProfileOperationAsync(stop: false);

    [RelayCommand(CanExecute = nameof(CanEditProfile))]
    private Task StopSelectedAsync() => RunProfileOperationAsync(stop: true);

    [RelayCommand(CanExecute = nameof(CanManageFrps))]
    private async Task ToggleManagedFrpsAsync()
    {
        if (!CanManageFrps) return;
        var stop = FrpsIsRunning;
        var previousStatus = StatusText;
        IsBusy = true;
        try
        {
            if (stop && (RequestConfirmationAsync is null ||
                !await RequestConfirmationAsync(FrpsActionText, Localize("tunnels.frps.stop_confirmation"))))
            {
                StatusText = previousStatus;
                return;
            }
            if (_lifetime.IsCancellationRequested || !ShowFrpsDetails || stop != FrpsIsRunning) return;
            try
            {
                var result = stop ? await client.StopManagedFrpsAsync(_lifetime.Token)
                    : await client.StartManagedFrpsAsync(_lifetime.Token);
                if (!_lifetime.IsCancellationRequested)
                    StatusText = result.Succeeded ? Message("tunnels.status.frps_updated") : Problem(result.ProblemCode);
            }
            catch (Exception ex) { if (!_lifetime.IsCancellationRequested) StatusText = Problem(ex); }
            if (!_lifetime.IsCancellationRequested) await LoadFrpsAsync();
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanConfigureFrps))]
    private async Task OpenManagedFrpsConfigurationAsync()
    {
        if (!CanConfigureFrps || ShowManagedFrpsConfigurationAsync is null) return;
        var editor = new ManagedFrpsEditor(client, Localize, _lifetime.Token, ApplyFrps,
            (title, message) => RequestConfirmationAsync?.Invoke(title, message) ?? Task.FromResult(false));
        var loading = editor.ReloadCommand.ExecuteAsync(null);
        try { await ShowManagedFrpsConfigurationAsync(editor); }
        finally { editor.Dispose(); await loading; }
    }
    [RelayCommand]
    private async Task OpenManagedFrpsDiagnosticsAsync()
    {
        if (_lifetime.IsCancellationRequested || ShowManagedFrpsDiagnosticsAsync is null) return;
        using var diagnostics = new ManagedFrpsDiagnostics(client, Localize, _lifetime.Token);
        _ = diagnostics.RefreshCommand.ExecuteAsync(null);
        await ShowManagedFrpsDiagnosticsAsync(diagnostics);
    }
    [RelayCommand(CanExecute = nameof(CanRefreshFrps))]
    private async Task RefreshManagedFrpsAsync()
    {
        if (!CanRefreshFrps) return;
        IsBusy = true;
        try
        {
            await LoadFrpsAsync();
            if (!_lifetime.IsCancellationRequested)
                StatusText = FrpsLoadFailed ? FrpsError : Message("tunnels.status.ready");
        }
        finally { IsBusy = false; }
    }

    private async Task LoadFrpsAsync()
    {
        try { ApplyFrps(await client.GetManagedFrpsAsync(_lifetime.Token)); }
        catch (Exception ex)
        {
            if (_lifetime.IsCancellationRequested) return;
            FrpsError = Problem(ex);
            OnPropertyChanged(nameof(ServerRuntimeStatus));
            FrpsLoadFailed = true;
        }
    }

    private bool CanRefreshFrps => !IsBusy && !_lifetime.IsCancellationRequested;
    private bool CanConfigureFrps => CanManage && CanRefreshFrps;
    private bool CanManageFrps => CanRefreshFrps && ShowFrpsDetails && ShowFrpsAction;
    partial void OnSelectedProfileChanged(TunnelServerProfileDto? value) => NotifyProfileCommands();
    partial void OnSelectedTunnelChanged(TunnelDefinitionDto? value)
    {
        OnPropertyChanged(nameof(HasSelectedTunnel));
        EditTunnelCommand.NotifyCanExecuteChanged();
    }

    private void NotifyDefinitionActions()
    {
        OnPropertyChanged(nameof(ProfileSummary));
        OnPropertyChanged(nameof(TunnelSummary));
        OnPropertyChanged(nameof(OverviewIncomplete));
        OnPropertyChanged(nameof(ShowEmptyDefinitions));
        OnPropertyChanged(nameof(NeedsServer));
        PrepareUninstallCommand.NotifyCanExecuteChanged();
        NewTunnelCommand.NotifyCanExecuteChanged();
        EditTunnelCommand.NotifyCanExecuteChanged();
    }
    partial void OnRuntimeChanged(TunnelRuntimeDto? value)
    {
        OnPropertyChanged(nameof(RuntimeText));
        OnPropertyChanged(nameof(ClientRuntimeStatus));
    }

    partial void OnIsBusyChanged(bool value)
    {
        if (value) StatusText = Message("common.operation_running");
        NotifyProfileCommands(); NotifyDefinitionActions();
        NotifyFrpsActions();
    }
    private void NotifyFrpsActions()
    {
        ToggleManagedFrpsCommand.NotifyCanExecuteChanged();
        RefreshManagedFrpsCommand.NotifyCanExecuteChanged();
        RefreshRuntimeCommand.NotifyCanExecuteChanged();
        OpenManagedFrpsConfigurationCommand.NotifyCanExecuteChanged();
    }
    partial void OnFrpsStateChanged(ManagedFrpsState value)
    {
        OnPropertyChanged(nameof(FrpsApplicationText));
        OnPropertyChanged(nameof(FrpsIsRunning));
        OnPropertyChanged(nameof(HasFrpsConfiguration));
        OnPropertyChanged(nameof(ShowFrpsAction));
        OnPropertyChanged(nameof(FrpsStateLabel));
        OnPropertyChanged(nameof(ServerRuntimeStatus));
        OnPropertyChanged(nameof(FrpsActionText));
        ToggleManagedFrpsCommand.NotifyCanExecuteChanged();
    }
    partial void OnFrpsBindAddressChanged(string value) => OnPropertyChanged(nameof(FrpsEndpoint));
    partial void OnFrpsBindPortChanged(int value) => OnPropertyChanged(nameof(FrpsEndpoint));
    partial void OnFrpsAllowPortsChanged(string value) => OnPropertyChanged(nameof(FrpsAllowedPortsSummary));
    partial void OnFrpsStartedAtChanged(DateTimeOffset? value) => OnPropertyChanged(nameof(FrpsStartedAtText));
    partial void OnIsFrpsLoadedChanged(bool value) => NotifyFrpsAvailability();
    partial void OnFrpsLoadFailedChanged(bool value) => NotifyFrpsAvailability();
    private void NotifyFrpsAvailability()
    {
        OnPropertyChanged(nameof(IsFrpsLoading));
        OnPropertyChanged(nameof(ServerRuntimeStatus));
        OnPropertyChanged(nameof(ShowFrpsDetails));
        NotifyFrpsActions();
    }
    private void NotifyProfileCommands()
    {
        OnPropertyChanged(nameof(ShowEmptyProfiles));
        NewProfileCommand.NotifyCanExecuteChanged();
        OpenLogsCommand.NotifyCanExecuteChanged();
        ApplySelectedCommand.NotifyCanExecuteChanged();
        StopSelectedCommand.NotifyCanExecuteChanged();
        EditProfileCommand.NotifyCanExecuteChanged();
    }

    private async Task RunProfileOperationAsync(bool stop)
    {
        if (!CanEditProfile || SelectedProfile is not { } target) return;
        var previous = StatusText;
        IsBusy = true;
        try
        {
            if (stop && (RequestConfirmationAsync is null || !await RequestConfirmationAsync(
                Localize("tunnels.stop"), Format("tunnels.server.stop_confirmation", target.Name))))
            {
                StatusText = previous;
                return;
            }
            if (!IsConnected || SelectedProfile?.Id != target.Id)
            {
                StatusText = previous;
                return;
            }
            var result = stop ? await client.StopAsync(target.Id, Lifetime) : await client.ApplyAsync(target.Id, Lifetime);
            if (!IsConnected) return;
            var outcome = result.Succeeded
                ? Message("tunnels.status.operation", Localize($"tunnels.connection_state.{result.State}"))
                : Problem(result.ProblemCode);
            StatusText = Message("tunnels.server.result", target.Name, outcome);
            try { await RefreshCoreAsync(); }
            catch (Exception ex)
            {
                if (result.Succeeded && IsConnected) StatusText = Problem(ex);
            }
        }
        catch (Exception ex) { if (IsConnected) StatusText = Problem(ex); }
        finally { IsBusy = false; }
    }

    private async Task RefreshCoreAsync()
    {
        ++_definitionGeneration;
        _profilesCurrent = false;
        var tunnelsTask = LoadDefinitionsAsync(_definitionGeneration);
        var frpsTask = LoadFrpsAsync();

        // A runtime status failure must not suppress independently available definitions.
        async Task LoadProfilesAsync()
        {
            IReadOnlyList<TunnelServerProfileDto> profiles;
            try
            {
                var received = await client.ListProfilesAsync(_lifetime.Token);
                // The editor requests current credentials separately. Lists also feed logs and definition editors.
                profiles = received.Select(p => p.Token is null ? p : p with { Token = null }).ToArray();
            }
            catch { ProfilesFailed = true; throw; }
            ProfilesFailed = false;
            _lifetime.Token.ThrowIfCancellationRequested();
            var id = SelectedProfile?.Id;
            if (!Profiles.SequenceEqual(profiles))
            {
                Replace(Profiles, profiles);
                SelectedProfile = Profiles.FirstOrDefault(x => x.Id == id);
            }
            _profilesCurrent = true;
        }
        await Task.WhenAll(LoadProfilesAsync(), tunnelsTask, frpsTask, LoadRuntimeAsync());
    }

    private async Task LoadRuntimeAsync()
    {
        try
        {
            var current = await client.GetRuntimeAsync(Lifetime);
            Lifetime.ThrowIfCancellationRequested();
            Runtime = current;
            RuntimeFailed = false;
        }
        catch (Exception ex)
        {
            if (IsConnected)
            {
                RuntimeError = Problem(ex);
                RuntimeFailed = true;
            }
            throw;
        }
        finally { OnPropertyChanged(nameof(ClientRuntimeStatus)); }
    }

    private async Task LoadDefinitionsAsync(long generation)
    {
        try
        {
            var items = await client.ListAsync(_lifetime.Token);
            if (generation != _definitionGeneration || _lifetime.IsCancellationRequested) return;
            if (!Tunnels.SequenceEqual(items))
            {
                var selectedId = SelectedTunnel?.Id;
                Replace(Tunnels, items);
                SelectedTunnel = Tunnels.FirstOrDefault(item => item.Id == selectedId);
            }
            _definitionsLoaded = true;
            DefinitionsStale = false;
        }
        catch
        {
            if (generation == _definitionGeneration && !_lifetime.IsCancellationRequested) DefinitionsStale = true;
            throw;
        }
        finally
        {
            if (generation == _definitionGeneration && !_lifetime.IsCancellationRequested) NotifyDefinitionActions();
        }
    }

    private async Task RefreshTunnelStatesPeriodicallyAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), _lifetime.Token);
                if (IsBusy) continue;

                try
                {
                    await LoadDefinitionsAsync(_definitionGeneration);
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { throw; }
                catch { /* Keep the current display and retry at the next interval. */ }
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }

    private static void Replace<T>(ObservableCollection<T> collection, IEnumerable<T> values) { collection.Clear(); foreach (var value in values) collection.Add(value); }
    private string FormatRuntime(TunnelRuntimeDto runtime) => string.Join(" · ", new[]
    {
        Localize($"tunnels.runtime.state.{runtime.State}"),
        runtime.Version,
        string.IsNullOrEmpty(runtime.ProblemCode) ? null : Problem(runtime.ProblemCode).Resolve()
    }.Where(x => !string.IsNullOrWhiteSpace(x)));
    private void ApplyFrps(ManagedFrpsConfigurationDto value)
    {
        if (_lifetime.IsCancellationRequested) return;
        FrpsRevision = value.Revision;
        FrpsAppliedRevision = value.AppliedRevision;
        FrpsBindAddress = value.BindAddress;
        FrpsBindPort = value.BindPort;
        FrpsAllowPorts = string.Join(", ", value.AllowPorts.Select(x => x.Start == x.End ? x.Start.ToString() : $"{x.Start}-{x.End}"));
        FrpsState = value.State;
        FrpsStartedAt = value.StartedAt;
        HasFrpsProblem = !string.IsNullOrEmpty(value.ProblemCode) &&
            !(value.State == ManagedFrpsState.Unknown && value.ProblemCode == "tunnel.frps_process_unverified");
        FrpsStateText = HasFrpsProblem ? Problem(value.ProblemCode) : default;
        IsFrpsLoaded = true;
        FrpsLoadFailed = false;
    }
    public void Dispose()
    {
        _lifetime.Cancel();
        PrepareUninstallCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(IsConnected));
        NotifyProfileCommands();
        IsFrpsLoaded = false;
        FrpsError = Message("tunnels.login_required");
        FrpsLoadFailed = true;
        NotifyFrpsActions();
    }
}

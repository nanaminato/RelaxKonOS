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
    [ObservableProperty] private string _runtimeText = "—";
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
    [ObservableProperty] private int? _frpsHttpPort;
    [ObservableProperty] private int? _frpsHttpsPort;
    [ObservableProperty] private bool _frpsForceTls;
    [ObservableProperty] private string _frpsToken = string.Empty;
    [ObservableProperty] private bool _frpsTokenConfigured;
    [ObservableProperty] private bool _frpsDashboardEnabled;
    [ObservableProperty] private string _frpsDashboardAddress = "127.0.0.1";
    [ObservableProperty] private int? _frpsDashboardPort;
    [ObservableProperty] private string _frpsDashboardUser = string.Empty;
    [ObservableProperty] private string _frpsDashboardPassword = string.Empty;
    [ObservableProperty] private bool _frpsDashboardPasswordConfigured;
    [ObservableProperty] private bool _isFrpsLoaded;
    [ObservableProperty] private bool _frpsLoadFailed;
    [ObservableProperty] private ManagedFrpsState _frpsState = ManagedFrpsState.NotConfigured;
    [ObservableProperty] private DateTimeOffset? _frpsStartedAt;
    [ObservableProperty] private string _frpsStateText = "—";
    [ObservableProperty] private string _frpsLogsText = string.Empty;
    [ObservableProperty] private string _frpsAuditText = string.Empty;

    public Func<TunnelServerProfileDto?, Task>? OpenProfileEditorAsync { get; set; }
    public Func<TunnelDefinitionDto?, Task>? OpenTunnelEditorAsync { get; set; }
    public Func<TunnelServerProfileDto, Task>? OpenLogsWindowAsync { get; set; }
    public Func<Task>? ShowManagedFrpsConfigurationAsync { get; set; }
    public Func<Task>? ShowManagedFrpsDiagnosticsAsync { get; set; }
    public Func<string, string, Task<bool>>? RequestConfirmationAsync { get; set; }

    [ObservableProperty] private long _frpsRevision;
    [ObservableProperty] private long? _frpsAppliedRevision;
    private long? _frpsEditingRevision;
    public bool CanManage => canManage;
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
    public int ConnectedTunnelCount => Tunnels.Count(x => x.State == TunnelConnectionState.Connected);
    public int SavedTunnelCount => Tunnels.Count(x => x.State == TunnelConnectionState.SavedNotApplied);
    public bool RuntimeIsInstalled => Runtime is { Mode: TunnelRuntimeMode.Managed, State: TunnelRuntimeState.Available };
    public bool RuntimeIsNotInstalled => !RuntimeIsInstalled;
    public string RuntimeInstalledVersion => Runtime?.Version ?? "—";
    /// <summary>frpc/frps installation, update, repair, rollback and removal live in Component Center.</summary>
    public string FrpsRevisionText => string.Format(Localize("tunnels.frps.revision"), FrpsRevision);
    public string FrpsApplicationText => FrpsState == ManagedFrpsState.Unknown ? Localize("tunnels.problem.tunnel.frps_process_unverified")
        : FrpsState is not (ManagedFrpsState.Starting or ManagedFrpsState.Running) ? Localize("tunnels.frps.saved_stopped")
        : FrpsAppliedRevision is null ? Localize("tunnels.frps.applied_unknown")
        : FrpsAppliedRevision == FrpsRevision ? Localize("tunnels.frps.applied_current") : Localize("tunnels.problem.tunnel.frps_restart_required");
    partial void OnFrpsRevisionChanged(long value) { OnPropertyChanged(nameof(FrpsRevisionText)); OnPropertyChanged(nameof(FrpsApplicationText)); }
    partial void OnFrpsAppliedRevisionChanged(long? value) => OnPropertyChanged(nameof(FrpsApplicationText));
    public bool FrpsIsRunning => FrpsState == ManagedFrpsState.Running;
    public bool FrpsIsStarting => FrpsState == ManagedFrpsState.Starting;
    public string FrpsStateLabel => Localize($"tunnels.frps.state.{FrpsState}");
    public string FrpsActionText => Localize(FrpsIsRunning ? "tunnels.frps.stop" : "tunnels.frps.start");
    public int FrpsConnectionCount => ConnectedTunnelCount;
    public string FrpsEndpoint => $"{FrpsBindAddress}:{FrpsBindPort}";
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
        if (IsBusy) return;
        IsBusy = true;
        if (!IsFrpsLoaded) FrpsLoadFailed = false;
        try { await RefreshCoreAsync(); StatusText = Message("tunnels.status.ready"); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { FrpsLoadFailed = !IsFrpsLoaded; StatusText = Problem(ex); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private Task NewProfileAsync() => OpenProfileEditorAsync?.Invoke(null) ?? Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanManage))]
    private Task EditProfileAsync() => SelectedProfile is { } profile
        ? OpenProfileEditorAsync?.Invoke(profile) ?? Task.CompletedTask
        : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanNewTunnel))]
    private Task NewTunnelAsync() => CanNewTunnel && OpenTunnelEditorAsync is { } open ? open(null) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanEditTunnel))]
    private Task EditTunnelAsync() => CanEditTunnel && SelectedTunnel is { } tunnel
        ? OpenTunnelEditorAsync?.Invoke(tunnel) ?? Task.CompletedTask
        : Task.CompletedTask;

    [RelayCommand]
    private Task OpenLogsAsync(TunnelServerProfileDto? profile) => profile is null
        ? Task.CompletedTask
        : OpenLogsWindowAsync?.Invoke(profile) ?? Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanApplySelected))] private Task ApplySelectedAsync() => RunProfileOperationAsync(profile => client.ApplyAsync(profile.Id, _lifetime.Token));
    [RelayCommand(CanExecute = nameof(CanApplySelected))] private Task StopSelectedAsync() => RunProfileOperationAsync(profile => client.StopAsync(profile.Id, _lifetime.Token));
    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task SaveManagedFrpsAsync()
    {
        if (IsBusy) return;
        if (!await ConfirmAsync("common.save", "tunnels.frps.save_confirmation")) return;
        IsBusy = true;
        try
        {
            var saved = await client.UpdateManagedFrpsAsync(new UpdateManagedFrpsConfigurationRequest(true, FrpsBindAddress, FrpsBindPort, ParsePortRanges(FrpsAllowPorts), FrpsHttpPort, FrpsHttpsPort, FrpsForceTls,
                string.IsNullOrWhiteSpace(FrpsToken) ? null : FrpsToken, FrpsDashboardEnabled, FrpsDashboardAddress, FrpsDashboardPort,
                string.IsNullOrWhiteSpace(FrpsDashboardUser) ? null : FrpsDashboardUser, string.IsNullOrWhiteSpace(FrpsDashboardPassword) ? null : FrpsDashboardPassword, _frpsEditingRevision ?? FrpsRevision), _lifetime.Token);
            ApplyFrps(saved); _frpsEditingRevision = saved.Revision; StatusText = Message("tunnels.status.frps_saved");
        }
        catch (Exception ex) { StatusText = Problem(ex); }
        finally { IsBusy = false; }
    }
    [RelayCommand(CanExecute = nameof(CanManage))] private Task StartManagedFrpsAsync() => RunFrpsOperationAsync(() => client.StartManagedFrpsAsync(_lifetime.Token));
    [RelayCommand(CanExecute = nameof(CanManage))] private Task StopManagedFrpsAsync() => RunFrpsOperationAsync(() => client.StopManagedFrpsAsync(_lifetime.Token));
    [RelayCommand(CanExecute = nameof(CanManageFrps))]
    private Task ToggleManagedFrpsAsync() => FrpsIsRunning
        ? RunFrpsOperationAsync(() => client.StopManagedFrpsAsync(_lifetime.Token))
        : RunFrpsOperationAsync(() => client.StartManagedFrpsAsync(_lifetime.Token));
    [RelayCommand]
    private async Task OpenManagedFrpsConfigurationAsync()
    {
        await RefreshManagedFrpsAsync();
        if (ShowManagedFrpsConfigurationAsync is not null) await ShowManagedFrpsConfigurationAsync();
    }
    [RelayCommand]
    private async Task OpenManagedFrpsDiagnosticsAsync()
    {
        await RefreshManagedFrpsDiagnosticsAsync();
        if (ShowManagedFrpsDiagnosticsAsync is not null) await ShowManagedFrpsDiagnosticsAsync();
    }
    [RelayCommand]
    private async Task RefreshManagedFrpsAsync()
    {
        try { ApplyFrps(await client.GetManagedFrpsAsync(_lifetime.Token)); }
        catch (Exception ex) { FrpsLoadFailed = !IsFrpsLoaded; StatusText = Problem(ex); }
    }
    [RelayCommand]
    private async Task RefreshManagedFrpsDiagnosticsAsync()
    {
        try
        {
            var logsTask = client.GetManagedFrpsLogsAsync(_lifetime.Token);
            var auditTask = client.GetManagedFrpsAuditAsync(_lifetime.Token);
            await Task.WhenAll(logsTask, auditTask);
            FrpsLogsText = string.Join(Environment.NewLine, (await logsTask).Select(x => $"{x.Timestamp:HH:mm:ss} {x.Level}: {x.Message}"));
            FrpsAuditText = string.Join(Environment.NewLine, (await auditTask).Select(FormatAudit));
        }
        catch (Exception ex) { StatusText = Problem(ex); }
    }

    public async Task LoadManagedFrpsForEditingAsync()
    {
        var current = await client.GetManagedFrpsForEditingAsync(_lifetime.Token);
        ApplyFrps(current); _frpsEditingRevision = current.Revision;
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task ReloadManagedFrpsEditingAsync()
    {
        if (IsBusy || !await ConfirmAsync("common.refresh", "tunnels.frps.reload_confirmation")) return;
        IsBusy = true;
        try { var current = await client.GetManagedFrpsAsync(_lifetime.Token); ApplyFrps(current); _frpsEditingRevision = current.Revision; }
        catch (Exception ex) { StatusText = Problem(ex); }
        finally { IsBusy = false; }
    }

    public void EndManagedFrpsEditing() { FrpsToken = string.Empty; FrpsDashboardPassword = string.Empty; _frpsEditingRevision = null; }

    private bool CanApplySelected => CanManage && HasSelectedProfile && !IsBusy;
    private bool CanManageFrps => CanManage && !IsBusy && !FrpsIsStarting;
    partial void OnSelectedProfileChanged(TunnelServerProfileDto? value) => NotifyProfileCommands();
    partial void OnSelectedTunnelChanged(TunnelDefinitionDto? value)
    {
        OnPropertyChanged(nameof(HasSelectedTunnel));
        EditTunnelCommand.NotifyCanExecuteChanged();
    }

    private void NotifyDefinitionActions()
    {
        OnPropertyChanged(nameof(ShowEmptyDefinitions));
        OnPropertyChanged(nameof(NeedsServer));
        NewTunnelCommand.NotifyCanExecuteChanged();
        EditTunnelCommand.NotifyCanExecuteChanged();
    }
    partial void OnRuntimeChanged(TunnelRuntimeDto? value)
    {
        OnPropertyChanged(nameof(RuntimeIsInstalled));
        OnPropertyChanged(nameof(RuntimeIsNotInstalled));
        OnPropertyChanged(nameof(RuntimeInstalledVersion));
    }

    partial void OnIsBusyChanged(bool value)
    {
        if (value) StatusText = Message("common.operation_running");
        NotifyProfileCommands(); NotifyDefinitionActions();
        ToggleManagedFrpsCommand.NotifyCanExecuteChanged();
    }
    partial void OnFrpsStateChanged(ManagedFrpsState value)
    {
        OnPropertyChanged(nameof(FrpsApplicationText));
        OnPropertyChanged(nameof(FrpsIsRunning));
        OnPropertyChanged(nameof(FrpsIsStarting));
        OnPropertyChanged(nameof(FrpsStateLabel));
        OnPropertyChanged(nameof(FrpsActionText));
        ToggleManagedFrpsCommand.NotifyCanExecuteChanged();
    }
    partial void OnFrpsBindAddressChanged(string value) => OnPropertyChanged(nameof(FrpsEndpoint));
    partial void OnFrpsBindPortChanged(int value) => OnPropertyChanged(nameof(FrpsEndpoint));
    partial void OnFrpsAllowPortsChanged(string value) => OnPropertyChanged(nameof(FrpsAllowedPortsSummary));
    partial void OnFrpsStartedAtChanged(DateTimeOffset? value) => OnPropertyChanged(nameof(FrpsStartedAtText));
    partial void OnIsFrpsLoadedChanged(bool value) => OnPropertyChanged(nameof(IsFrpsLoading));
    partial void OnFrpsLoadFailedChanged(bool value) => OnPropertyChanged(nameof(IsFrpsLoading));
    private void NotifyProfileCommands()
    {
        ApplySelectedCommand.NotifyCanExecuteChanged(); StopSelectedCommand.NotifyCanExecuteChanged();
        EditProfileCommand.NotifyCanExecuteChanged();
    }

    private async Task<bool> ConfirmAsync(string titleKey, string messageKey, params object[] arguments) =>
        RequestConfirmationAsync is not null && await RequestConfirmationAsync(Localize(titleKey), Format(messageKey, arguments));

    private async Task RunProfileOperationAsync(Func<TunnelServerProfileDto, Task<TunnelOperationResultDto>> operation)
    {
        if (IsBusy || SelectedProfile is null) return;
        IsBusy = true;
        try
        {
            var result = await operation(SelectedProfile);
            StatusText = result.Succeeded ? Message("tunnels.status.operation", Localize($"tunnels.connection_state.{result.State}")) : Problem(result.ProblemCode);
        }
        catch (Exception ex) { StatusText = Problem(ex); }
        finally { IsBusy = false; }
        await RefreshAsync();
    }

    private async Task RefreshCoreAsync()
    {
        ++_definitionGeneration;
        _profilesCurrent = false;
        var profilesTask = client.ListProfilesAsync(_lifetime.Token);
        var tunnelsTask = LoadDefinitionsAsync(_definitionGeneration);
        var runtimeTask = client.GetRuntimeAsync(_lifetime.Token);
        var frpsTask = client.GetManagedFrpsAsync(_lifetime.Token);

        // A runtime status failure must not suppress independently available definitions.
        async Task LoadProfilesAsync()
        {
            var profiles = await profilesTask;
            _lifetime.Token.ThrowIfCancellationRequested();
            var id = SelectedProfile?.Id;
            Replace(Profiles, profiles);
            SelectedProfile = Profiles.FirstOrDefault(x => x.Id == id);
            _profilesCurrent = true;
        }
        async Task LoadFrpsAsync()
        {
            var current = await frpsTask;
            _lifetime.Token.ThrowIfCancellationRequested();
            ApplyFrps(current);
        }
        async Task LoadRuntimeAsync()
        {
            var current = await runtimeTask;
            _lifetime.Token.ThrowIfCancellationRequested();
            Runtime = current;
            RuntimeText = FormatRuntime(current);
        }
        await Task.WhenAll(LoadProfilesAsync(), tunnelsTask, LoadFrpsAsync(), LoadRuntimeAsync());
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
                UpdateCounters();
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

    private void UpdateCounters() { OnPropertyChanged(nameof(ConnectedTunnelCount)); OnPropertyChanged(nameof(SavedTunnelCount)); OnPropertyChanged(nameof(FrpsConnectionCount)); }
    private static void Replace<T>(ObservableCollection<T> collection, IEnumerable<T> values) { collection.Clear(); foreach (var value in values) collection.Add(value); }
    private string FormatRuntime(TunnelRuntimeDto runtime) => string.Join(" · ", new[]
    {
        Localize($"tunnels.runtime.state.{runtime.State}"),
        runtime.Version,
        string.IsNullOrEmpty(runtime.ProblemCode) ? null : Problem(runtime.ProblemCode).Resolve()
    }.Where(x => !string.IsNullOrWhiteSpace(x)));
    private string FormatAudit(TunnelAuditEntryDto entry)
    {
        var action = Localize($"tunnels.audit.action.{entry.Action}");
        var result = Localize($"tunnels.audit.result.{entry.Result}");
        var problem = string.IsNullOrEmpty(entry.ProblemCode) ? null : Problem(entry.ProblemCode).Resolve();
        return string.Join(" · ", new[] { entry.Timestamp.ToLocalTime().ToString("g"), action, result, problem }.Where(x => !string.IsNullOrWhiteSpace(x)));
    }
    private async Task RunFrpsOperationAsync(Func<Task<TunnelOperationResultDto>> operation) { if (IsBusy) return; IsBusy = true; try { var result = await operation(); StatusText = result.Succeeded ? Message("tunnels.status.frps_updated") : Problem(result.ProblemCode); } catch (Exception ex) { StatusText = Problem(ex); } finally { IsBusy = false; } await RefreshManagedFrpsAsync(); }
    private void ApplyFrps(ManagedFrpsConfigurationDto value) {
        FrpsRevision = value.Revision; FrpsAppliedRevision = value.AppliedRevision; FrpsBindAddress = value.BindAddress; FrpsBindPort = value.BindPort; FrpsAllowPorts = string.Join(", ", value.AllowPorts.Select(x => x.Start == x.End ? x.Start.ToString() : $"{x.Start}-{x.End}")); FrpsHttpPort = value.VhostHttpPort; FrpsHttpsPort = value.VhostHttpsPort; FrpsForceTls = value.ForceTls; FrpsTokenConfigured = value.TokenConfigured; FrpsToken = value.Token ?? string.Empty; FrpsDashboardPassword = value.DashboardPassword ?? string.Empty; FrpsDashboardEnabled = value.DashboardEnabled; FrpsDashboardAddress = value.DashboardAddress; FrpsDashboardPort = value.DashboardPort; FrpsDashboardUser = value.DashboardUser ?? string.Empty; FrpsDashboardPasswordConfigured = value.DashboardPasswordConfigured; FrpsState = value.State; FrpsStartedAt = value.StartedAt; FrpsStateText = string.IsNullOrEmpty(value.ProblemCode) ? string.Empty : Problem(value.ProblemCode).Resolve(); IsFrpsLoaded = true; FrpsLoadFailed = false; }
    private static IReadOnlyList<TunnelPortRangeDto> ParsePortRanges(string value) => string.IsNullOrWhiteSpace(value) ? [] : value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(x => { var parts = x.Split('-', StringSplitOptions.TrimEntries); return parts.Length switch { 1 when int.TryParse(parts[0], out var single) => new TunnelPortRangeDto(single, single), 2 when int.TryParse(parts[0], out var start) && int.TryParse(parts[1], out var end) => new TunnelPortRangeDto(start, end), _ => throw new TunnelRequestException("tunnel.frps_invalid_allow_ports") }; }).ToArray();
    public void Dispose() => _lifetime.Cancel();
}

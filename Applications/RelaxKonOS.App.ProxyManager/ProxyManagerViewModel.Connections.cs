using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.SystemMonitor;

namespace RelaxKonOS.App.ProxyManager;

public sealed partial class ProxyManagerViewModel
{
    [RelayCommand(CanExecute = nameof(CanSelectGroup))]
    private async Task ApplyGroupSelectionAsync()
    {
        if (!CanSelectGroup || SelectedGroup is not { } group || !Groups.Contains(group)) return;
        var target = SelectedProxy;
        if (target == group.Selected || !group.Nodes.Any(node => node.Name == target)) return;
        try
        {
            IsBusy = true;
            await _repository.SelectGroupAsync(group.Name, target, _lifetime.Token);
            if (_lifetime.IsCancellationRequested || !Groups.Contains(group)) return;
            group.SetSelected(target);
            StatusText = Message("proxy.status.node_selected", target);
        }
        catch (Exception exception) { SetFailureStatus(exception); }
        finally
        {
            if (!_lifetime.IsCancellationRequested)
            {
                if (SelectedGroup == group) SelectedProxy = group.Selected ?? string.Empty;
                SyncOverviewSelection();
            }
            IsBusy = false;
        }
    }

    private void SyncOverviewSelection()
    {
        _updatingOverviewProxySelection = true;
        try { SelectedOverviewProxyNode = CurrentProxyGroupItem?.Nodes.FirstOrDefault(node => node.IsSelected); }
        finally { _updatingOverviewProxySelection = false; }
        OnPropertyChanged(nameof(CurrentProxyNodeName));
    }

    [RelayCommand]
    private void ToggleProxyGroup(ProxyGroupItem? group)
    {
        if (group is not null) group.IsExpanded = !group.IsExpanded;
    }

    [RelayCommand(CanExecute = nameof(CanSelectProxyNode))]
    private async Task SelectProxyNodeAsync(ProxyNodeItem? node)
    {
        if (node is null || !CanSelectProxyNode(node)) return;
        var group = Groups.FirstOrDefault(candidate => candidate.Nodes.Contains(node));
        if (group is null) return;
        SelectedGroup = group;
        SelectedProxy = node.Name;
        await ApplyGroupSelectionAsync();
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task SetRoutingModeAsync(ProxyRoutingMode mode)
    {
        if (!CanManage || !Enum.IsDefined(mode) || RoutingMode == mode) return;
        try
        {
            IsBusy = true;
            await _repository.SetRoutingModeAsync(mode, _lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            RoutingMode = mode;
            StatusText = Message("proxy.status.routing_updated");
        }
        catch (Exception exception) { SetFailureStatus(exception); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void CycleProxyNodeSort()
    {
        ProxyNodeSortMode = ProxyNodeSortMode switch
        {
            ProxyNodeSortMode.Default => ProxyNodeSortMode.Name,
            ProxyNodeSortMode.Name => ProxyNodeSortMode.Delay,
            _ => ProxyNodeSortMode.Default,
        };
        foreach (var group in Groups) group.SortNodes(ProxyNodeSortMode);
    }

    [RelayCommand]
    private void ToggleLatencyTestTarget() => IsLatencyTestTargetVisible = !IsLatencyTestTargetVisible;

    [RelayCommand]
    private void Navigate(string? section)
    {
        if (!string.IsNullOrWhiteSpace(section)) NavigateRequested?.Invoke(section);
    }

    /// <summary>The overview switch is deliberately immediate, unlike the editable form which has an explicit Save button.</summary>
    [RelayCommand(CanExecute = nameof(CanManageSystemProxy))]
    private async Task ToggleSystemProxyAsync()
    {
        if (!CanManageSystemProxy || _persistedSettings is not { } saved) return;
        var before = SystemProxyEnabled;
        SystemProxyEnabled = !SystemProxyEnabled;
        var submitted = saved with { SystemProxyEnabled = SystemProxyEnabled };
        if (!await TrySaveSettingsAsync(submitted) && !_lifetime.IsCancellationRequested)
            SystemProxyEnabled = before;
    }

    [RelayCommand(CanExecute = nameof(CanManageSystemProxy))]
    private Task ShowSystemProxySettingsDialogAsync() => OpenNetworkSettingsDialogAsync?.Invoke(false) ?? Task.CompletedTask;

    [RelayCommand]
    private Task ShowTunSettingsDialogAsync() => OpenNetworkSettingsDialogAsync?.Invoke(true) ?? Task.CompletedTask;

    [RelayCommand]
    private void SelectNetworkSettingsPage(bool isTun) => IsTunSettingsSelected = isTun;

    public void SelectNetworkSettingsPageForDialog(bool isTun) => IsTunSettingsSelected = isTun;

    [RelayCommand(CanExecute = nameof(CanTestGroupSelectedProxyLatency))]
    private async Task TestGroupSelectedProxyLatencyAsync(ProxyGroupItem? group)
    {
        var node = group?.Nodes.FirstOrDefault(candidate => candidate.IsSelected);
        if (node is null) return;
        await TestLatencyAsync([node]);
    }

    [RelayCommand(CanExecute = nameof(CanTestGroupProxyLatencies))]
    private Task TestGroupProxyLatenciesAsync(ProxyGroupItem? group) => group is null
        ? Task.CompletedTask
        : TestLatencyAsync(group.Nodes.ToArray());

    private static bool SameConnection(ProxyConnectionDto row, ProxyConnectionDto selected) =>
        row.Id == selected.Id && row.StartedAt == selected.StartedAt && row.Network == selected.Network &&
        row.Source == selected.Source && row.Destination == selected.Destination;

    private void ApplyConnections(IReadOnlyList<ProxyConnectionDto> rows)
    {
        if (!Connections.SequenceEqual(rows))
        {
            var selection = SelectedConnection;
            Replace(Connections, rows);
            SelectedConnection = selection is null ? null : Connections.FirstOrDefault(row => SameConnection(row, selection));
            OnPropertyChanged(nameof(RunningConnectionCount));
        }
        ConnectionStatus = Connections.Count == 0 ? Message("proxy.connections_empty")
            : Message("proxy.connections_count", Connections.Count);
    }

    [RelayCommand(CanExecute = nameof(CanManageConnection))]
    private async Task CloseConnectionAsync()
    {
        if (!CanManageConnection || SelectedConnection is not { } connection) return;
        try
        {
            _closingConnection = true;
            IsBusy = true;
            // A paused snapshot may outlive the original connection.
            var current = await _repository.ListConnectionsAsync(_lifetime.Token);
            if (_lifetime.IsCancellationRequested || !HasManagePermission) return;
            if (SelectedConnection is not { } selected || !SameConnection(selected, connection) ||
                !current.Any(row => SameConnection(row, connection)))
            {
                ApplyConnections(current);
                StatusText = Message("proxy.connection_changed");
                return;
            }
            await _repository.CloseConnectionAsync(connection.Id, _lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            ApplyConnections(current.Where(row => !SameConnection(row, connection)).ToArray());
            StatusText = Message("proxy.status.connection_closed");
        }
        catch (Exception exception) { SetFailureStatus(exception); }
        finally { _closingConnection = false; IsBusy = false; }
    }

    [ObservableProperty] private string _logFilter = string.Empty;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelectedLog))]
    private ProxyLogEntryDto? _selectedLog;
    [ObservableProperty] private IReadOnlyList<ProxyLogEntryDto> _visibleLogs = [];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(LogStatus))]
    [NotifyCanExecuteChangedFor(nameof(LoadLogsCommand))]
    private bool _isLoadingLogs;
    private bool _logReadFailed;

    public bool HasSelectedLog => SelectedLog is not null;
    public ApplicationMessage LogStatus =>
        _lifetime.IsCancellationRequested ? Message("proxy.problem.session_changed") :
        IsLoadingLogs ? Message("proxy.logs_loading") :
        _logReadFailed ? Message("proxy.logs_failed") :
        Logs.Count == 0 ? Message("proxy.logs_empty") :
        VisibleLogs.Count == 0 ? Message("proxy.logs_no_match") :
        Message("proxy.logs_count", VisibleLogs.Count, Logs.Count);

    partial void OnLogFilterChanged(string value) => RefreshLogRows();

    private void RefreshLogRows()
    {
        var selected = SelectedLog;
        var filter = LogFilter.Trim();
        var rows = Logs.Where(entry => entry.Message.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            entry.Level.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (!VisibleLogs.SequenceEqual(rows))
        {
            VisibleLogs = rows;
            SelectedLog = selected is null ? null : rows.FirstOrDefault(entry => entry == selected);
        }
        OnPropertyChanged(nameof(LogStatus));
    }

    private bool CanLoadLogs => !_lifetime.IsCancellationRequested && !IsLoadingLogs;

    [RelayCommand(CanExecute = nameof(CanLoadLogs))]
    private async Task LoadLogsAsync()
    {
        if (!CanLoadLogs) return;
        IsLoadingLogs = true;
        try
        {
            var entries = await _repository.ListLogsAsync(cancellationToken: _lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            _logReadFailed = false;
            Replace(Logs, entries);
            RefreshLogRows();
        }
        catch (Exception exception) when (exception is ProxyRequestException or HttpRequestException or OperationCanceledException
            or InvalidOperationException or UnauthorizedAccessException or System.Text.Json.JsonException or IOException)
        {
            if (_lifetime.IsCancellationRequested) return;
            _logReadFailed = true;
            Logs.Clear();
            RefreshLogRows();
        }
        finally { IsLoadingLogs = false; }
    }

    public async Task LoadSystemProxyHostOptionsAsync()
    {
        if (_lifetime.IsCancellationRequested || ReadNetworkAddressesAsync is not { } read) return;
        try
        {
            var addresses = await read(_lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            var values = new[] { "127.0.0.1" }
                .Concat(addresses.Where(address => string.Equals(address.Family, "IPv4", StringComparison.OrdinalIgnoreCase)).Select(address => address.Address))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            SystemProxyHostOptions.Clear();
            foreach (var value in values) SystemProxyHostOptions.Add(value);
            if (!SystemProxyHostOptions.Contains(SystemProxyHost, StringComparer.Ordinal)) SystemProxyHostOptions.Add(SystemProxyHost);
        }
        catch (Exception) { }
    }
    private ApplicationMessage FormatOperation(ProxyOperationDto operation)
    {
        switch (operation.State)
        {
            case ProxyOperationState.Succeeded:
                return Message(operation.Kind switch
                {
                    "runtime.install" or "runtime.install_from_file" => "proxy.operation.completed.runtime_install",
                    "runtime.rollback" => "proxy.operation.completed.runtime_rollback",
                    "runtime.uninstall" => "proxy.operation.completed.runtime_uninstall",
                    "lifecycle.start" => "proxy.operation.completed.lifecycle_start",
                    "lifecycle.stop" => "proxy.operation.completed.lifecycle_stop",
                    "lifecycle.restart" => "proxy.operation.completed.lifecycle_restart",
                    "tun.enable" => "proxy.operation.completed.tun_enable",
                    "tun.disable" or "tun.emergency-disable" => "proxy.operation.completed.tun_disable",
                    "subscription.refresh" or "subscription.refresh_all" => "proxy.operation.completed.subscription_refresh",
                    "subscription.activate" => "proxy.operation.completed.subscription_activate",
                    _ => "proxy.operation.completed.generic",
                });
            case ProxyOperationState.Failed or ProxyOperationState.Interrupted:
                return Message("proxy.status.failed", (object?)FormatProblemCode(operation.ProblemCode));
            case ProxyOperationState.Cancelled:
                return Message("proxy.operation.cancelled");
        }

        var key = "proxy.operation." + operation.Stage;
        var stage = Label(key);
        return stage == key ? Message("proxy.operation.running") : ApplicationMessage.Literal(stage);
    }
    private void ReplaceGroups(IReadOnlyList<ProxyGroupDto> groups)
    {
        var expansion = Groups.ToDictionary(group => group.Name, group => group.IsExpanded, StringComparer.Ordinal);
        var selectedGroupName = SelectedGroup?.Name;
        var selectedProxyName = SelectedProxy;
        Groups.Clear();
        SelectedGroup = null;
        SelectedProxy = string.Empty;
        var visibleGroups = groups.Where(group => !string.Equals(group.Name, "GLOBAL", StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var group in visibleGroups)
        {
            // Expansion is a view-only preference for the current session. New groups must
            // never open automatically, so a refreshed proxy page stays compact by default.
            var isExpanded = expansion.TryGetValue(group.Name, out var expanded) && expanded;
            var item = new ProxyGroupItem(group.Name, group.Type, group.Selected, group.Proxies, isExpanded, Label);
            item.SortNodes(ProxyNodeSortMode);
            Groups.Add(item);
        }
        if (selectedGroupName is not null && Groups.FirstOrDefault(group => string.Equals(group.Name, selectedGroupName, StringComparison.Ordinal)) is { } selectedGroup)
        {
            SelectedGroup = selectedGroup;
            SelectedProxy = selectedGroup.Nodes.Any(node => string.Equals(node.Name, selectedProxyName, StringComparison.Ordinal))
                ? selectedProxyName
                : selectedGroup.Selected ?? string.Empty;
        }
        SyncOverviewSelection();
        TestGroupSelectedProxyLatencyCommand.NotifyCanExecuteChanged();
        TestGroupProxyLatenciesCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CurrentProxyGroupItem));
        OnPropertyChanged(nameof(CurrentProxyGroupName));
        OnPropertyChanged(nameof(CurrentProxyNodeName));
        OnPropertyChanged(nameof(OverviewProxyNodes));
    }

    private async Task TestLatencyAsync(IReadOnlyList<ProxyNodeItem> nodes)
    {
        if (nodes.Count == 0 || IsLatencyTesting) return;
        try
        {
            IsLatencyTesting = true;
            foreach (var node in nodes) node.IsTesting = true;
            using var concurrency = new SemaphoreSlim(Math.Min(6, nodes.Count));
            await Task.WhenAll(nodes.Select(node => TestNodeLatencyAsync(node, LatencyTestTarget, concurrency)));
            foreach (var group in Groups) group.SortNodes(ProxyNodeSortMode);
            StatusText = Message("proxy.status.latency_tested");
        }
        finally { IsLatencyTesting = false; }
    }

    private async Task TestNodeLatencyAsync(ProxyNodeItem node, string target, SemaphoreSlim concurrency)
    {
        await concurrency.WaitAsync();
        try
        {
            var delay = await _repository.TestProxyDelayAsync(node.GroupName, node.Name, new TestProxyDelayRequest(target), _lifetime.Token);
            node.SetDelay(delay.DelayMilliseconds, delay.TimedOut);
        }
        catch { node.SetDelay(null, true); }
        finally
        {
            concurrency.Release();
            node.IsTesting = false;
        }
    }

}

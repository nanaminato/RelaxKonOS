using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Svg;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.SystemMonitor;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.Input;

namespace RelaxKonOS.App.TaskManager.ViewModels;

/// <summary>性能数据来自服务端统一采样器；进程列表独立查询。</summary>
public sealed partial class TaskManagerViewModel : ObservableObject, IAsyncDisposable
{
    private readonly IServerProcesses _processes;
    private readonly ISystemLanguage _language;
    private readonly TaskManagerText _text;
    private IAppPermissionScope? _permissions;
    private readonly IServerMonitor _monitor;
    private IServerPerformanceStream? _stream;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _processTimer;
    private List<ProcessInfoDto> _allProcesses = [];
    private readonly Dictionary<(int Id, DateTimeOffset? StartTime), ProcessTreeItemViewModel> _processRows = [];
    private int _refreshingProcesses;
    private bool _rebuildingProcessRows;
    private long _lastSequence;
    private int _performanceRequest;
    private bool _streamLive;
    private bool _readingsExpired;
    internal const int HistoryCapacity = 60;
    private readonly Queue<DateTimeOffset> _sampleTimes = new();
    [ObservableProperty] private string _axisStart = string.Empty;
    [ObservableProperty] private string _axisEnd = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TrendLabel))]
    private int _inspectedIndex = -1;

    partial void OnSelectedPerformanceItemChanged(PerformanceResourceItem? value) => InspectedIndex = -1;

    public string TrendLabel
    {
        get
        {
            var index = InspectedIndex;
            if (SelectedPerformanceItem is not { } item || index < 0 || index >= _sampleTimes.Count || index >= item.History.Count)
                return _text.Get("task_manager.performance.history_window");
            var value = item.History[index];
            var reading = value is not double sample ? _text.Get("task_manager.performance.no_reading")
                : item.IsCpu || item.IsMemory ? FormatPercent(sample)
                : _text.Format("task_manager.performance.combined", FormatRate((long)sample));
            return $"{_sampleTimes.ElementAt(index).LocalDateTime:HH:mm:ss} · {reading}";
        }
    }

    private void ResetTrend()
    {
        InspectedIndex = -1;
        _sampleTimes.Clear();
        AxisStart = AxisEnd = string.Empty;
        _lastSequence = 0;
        foreach (var item in PerformanceItems) item.ClearHistory();
    }

    private int _disposed;
    private readonly IExternalServerConnection _connection;
    private IDisposable? _connectionObserver;
    private int _processModeGeneration;
    private bool _switchingProcessMode;
    public bool CanInteract => _disposed == 0 && !_lifetime.IsCancellationRequested;
    private bool CanRefresh => CanInteract && !IsLoading;

    public TaskManagerViewModel(IServerProcesses processes, IServerMonitor monitor, IExternalServerConnection connection, ISystemLanguage language)
    {
        _processes = processes;
        _monitor = monitor;
        _connection = connection;
        _language = language;
        _text = new TaskManagerText(language);
        _statusText = _text.Ref("task_manager.status.collecting");
        _connectionStatus = _text.Ref("task_manager.connection.initializing");
        _processTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _processTimer.Tick += async (_, _) => await RefreshProcessesAsync();
        FilteredProcesses = [];
        PerformanceItems = [];
    }

    public ObservableCollection<ProcessTreeItemViewModel> FilteredProcesses { get; }
    public ObservableCollection<PerformanceResourceItem> PerformanceItems { get; }
    public TaskManagerText Labels => new(_language);

    [ObservableProperty] private PerformanceInfoDto? _info;
    [ObservableProperty] private PerformanceRealtimeSnapshotDto? _snapshot;
    [ObservableProperty] private ProcessTreeItemViewModel? _selectedProcess;
    [ObservableProperty] private PerformanceResourceItem? _selectedPerformanceItem;
    [ObservableProperty] private bool _isAutoRefresh = true;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private TaskManagerLabel _statusText;
    [ObservableProperty] private TaskManagerLabel _connectionStatus;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProcessNotice))]
    private TaskManagerLabel _processNotice;
    public bool HasProcessNotice => ProcessNotice.Key is not null;
    private bool _processListExpired;
    [ObservableProperty] private string _killFeedback = string.Empty;
    [ObservableProperty] private TaskManagerTab _activeTab = TaskManagerTab.Performance;
    [ObservableProperty] private string _processFilter = string.Empty;
    [ObservableProperty] private string _processCountText = "0";
    [ObservableProperty] private bool _hasMultipleProcessMatches;
    [ObservableProperty] private bool _hasNoMatches;
    [ObservableProperty] private bool _isAdministratorMode;

    public string ProcessModeLabel => _text.Get(IsAdministratorMode
        ? "task_manager.process.normal_mode" : "task_manager.process.administrator_mode");
    partial void OnIsAdministratorModeChanged(bool value) => OnPropertyChanged(nameof(ProcessModeLabel));

    private bool CanToggleMode => CanRefresh && (IsAdministratorMode || _connection.IsController);

    [RelayCommand(CanExecute = nameof(CanToggleMode))]
    private async Task ToggleProcessModeAsync()
    {
        if (!CanToggleMode || KillProcessCommand.IsRunning) return;
        var nextMode = !IsAdministratorMode;
        _switchingProcessMode = true;
        IsLoading = true;
        try
        {
            if (!await EnsureProcessPermissionAsync(request: true)) return;
            if (nextMode)
            {
                if (!_connection.IsController) return;
                await _processes.AuthorizeAdministratorAsync(_lifetime.Token);
                if (!_connection.IsController) return;
            }
            if (_disposed != 0 || !_connection.IsCurrent) return;
            IsAdministratorMode = nextMode;
            ClearProcesses();
            ProcessNotice = default;
        }
        catch (Exception)
        {
            if (_disposed == 0 && _connection.IsCurrent)
                ProcessNotice = _text.Ref("task_manager.process.mode_failed");
            return;
        }
        finally { _switchingProcessMode = false; IsLoading = false; }
        await RefreshProcessesAsync();
    }

    public async Task StartAsync(IAppPermissionScope permissions)
    {
        if (!CanInteract || _connectionObserver is not null) return;
        _permissions = permissions;
        _connectionObserver = _connection.ObserveInvalidation(OnConnectionInvalidated);
        if (!CanInteract || !_connection.IsCurrent)
        {
            _connectionObserver.Dispose();
            _connectionObserver = null;
            OnConnectionInvalidated();
            return;
        }
        _language.LanguageChanged += OnLanguageChanged;
        var stream = _stream = _monitor.CreatePerformanceStream();
        stream.SnapshotReceived += OnSnapshotReceived;
        stream.Reconnected += OnStreamReconnected;
        stream.Disconnected += OnStreamDisconnected;
        var cancellationToken = _lifetime.Token;
        try
        {
            if (permissions.GetStatus(AppPermissions.ServerMetricsRead) == AppPermissionStatus.Undecided)
                await permissions.RequestAsync(AppPermissions.ServerMetricsRead, cancellationToken);
            if (cancellationToken.IsCancellationRequested || !_connection.IsCurrent) return;
            await RefreshPerformanceAsync();
            if (cancellationToken.IsCancellationRequested || !_connection.IsCurrent) return;
            var request = _performanceRequest;
            var status = await stream.StartAsync(cancellationToken);
            if (cancellationToken.IsCancellationRequested || !_connection.IsCurrent || request != _performanceRequest) return;
            _streamLive = status == AppCapabilityResult.Succeeded;
            if (status == AppCapabilityResult.PermissionDenied) RejectMetrics();
            else if (Snapshot is not null && !_readingsExpired)
                ConnectionStatus = _text.Ref(_streamLive ? "task_manager.connection.live" : "task_manager.connection.snapshot");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception)
        {
            if (cancellationToken.IsCancellationRequested || !_connection.IsCurrent) return;
            if (Snapshot is not null && !_readingsExpired) ConnectionStatus = _text.Ref("task_manager.connection.snapshot");
            else if (ConnectionStatus.Key == "task_manager.connection.initializing") MarkUnavailable();
        }
    }

    public void Stop() => _ = DisposeAsync();

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _lifetime.Cancel();
        _processTimer.Stop();
        _connectionObserver?.Dispose();
        _language.LanguageChanged -= OnLanguageChanged;
        foreach (var row in _processRows.Values) { row.ExpandedStateChanged -= OnProcessExpandedStateChanged; row.Dispose(); }
        _processRows.Clear();
        if (_stream is { } stream)
        {
            stream.SnapshotReceived -= OnSnapshotReceived;
            stream.Reconnected -= OnStreamReconnected;
            stream.Disconnected -= OnStreamDisconnected;
            await stream.DisposeAsync();
        }
        _lifetime.Dispose();
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))] private async Task RefreshAsync()
    {
        if (!CanRefresh || !_connection.IsCurrent) return;
        if (ActiveTab == TaskManagerTab.Processes) await RefreshProcessesAsync(requestPermission: true);
        else await RefreshPerformanceAsync();
    }

    public Func<string, string, string, Task<bool>>? ConfirmTerminationAsync { get; set; }

    [RelayCommand(CanExecute = nameof(CanKill))]
    private async Task KillProcessAsync()
    {
        var process = SelectedProcess?.Process;
        if (!CanKill || process?.StartTime is not { } start || ConfirmTerminationAsync is not { } confirm) return;
        var generation = _processModeGeneration;
        var administrator = IsAdministratorMode;
        bool SameTarget() => CanKill && _connection.IsCurrent && _processModeGeneration == generation
            && IsAdministratorMode == administrator && SelectedProcess?.Process is { } selected
            && selected.Id == process.Id && selected.StartTime == start;
        var submitted = false;
        try
        {
            if (!SameTarget() || !await EnsureProcessPermissionAsync(request: true) || !SameTarget()) return;
            var label = _text.Get("task_manager.end_task");
            if (!await confirm(label, _text.Format("task_manager.process.confirm_end", process.Name, process.Id,
                    start.ToLocalTime().ToString("O")), label)
                || !SameTarget() || !await EnsureProcessPermissionAsync(request: false) || !SameTarget()) return;
            KillFeedback = _text.Format("task_manager.process.terminating", process.Name, process.Id);
            submitted = true;
            var result = await _processes.TerminateAsync(process.Id, start, administrator, _lifetime.Token);
            if (_disposed != 0 || !_connection.IsCurrent || generation != _processModeGeneration) return;
            if (result.Success)
            {
                KillFeedback = _text.Format("task_manager.process.terminated", process.Name, process.Id);
                if (SameTarget()) SelectedProcess = null;
            }
            else if (result.ProblemCode == "process.termination_unverified") KillFeedback = TerminationProblem(result);
            else if (result.RequiresElevation && result.ProblemCode == "process.permission_denied") KillFeedback = _text.Format("task_manager.process.elevation_required", process.Name, process.Id, TerminationProblem(result));
            else KillFeedback = _text.Format("task_manager.process.termination_failed", TerminationProblem(result));
        }
        catch (Exception)
        {
            if (submitted && _disposed == 0 && _connection.IsCurrent)
                KillFeedback = _text.Get("task_manager.termination.unverified");
        }
        finally
        {
            // A transport failure leaves the outcome unknown. Reconcile without replaying the mutation.
            if (submitted && _disposed == 0 && _connection.IsCurrent && generation == _processModeGeneration)
                await RefreshProcessesAsync();
        }
    }

    private string TerminationProblem(KillProcessResultDto result) => _text.Get(result.ProblemCode switch
    {
        "process.instance_changed" or "process.not_found" => "task_manager.termination.instance_changed",
        "process.permission_denied" => "task_manager.termination.permission_denied",
        "process.termination_unverified" => "task_manager.termination.unverified",
        _ => "task_manager.termination.failed",
    });
    private bool CanKill => CanRefresh && _connection.IsController && !_processListExpired
        && SelectedProcess?.Process is { Id: > 0, StartTime: { } start } && start != default;
    partial void OnIsLoadingChanged(bool value) => NotifyActions();
    private void NotifyActions()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        ToggleProcessModeCommand.NotifyCanExecuteChanged();
        KillProcessCommand.NotifyCanExecuteChanged();
    }
    partial void OnSelectedProcessChanged(ProcessTreeItemViewModel? value) => KillProcessCommand.NotifyCanExecuteChanged();
    [RelayCommand] private void SwitchToPerformance() => ActiveTab = TaskManagerTab.Performance;
    [RelayCommand] private void SwitchToProcesses() => ActiveTab = TaskManagerTab.Processes;
    [RelayCommand] private void ClearFilter() => ProcessFilter = string.Empty;

    partial void OnActiveTabChanged(TaskManagerTab value)
    {
        if (CanInteract && value == TaskManagerTab.Processes)
        {
            _ = RefreshProcessesAsync(requestPermission: true);
            if (IsAutoRefresh) _processTimer.Start();
        }
        else _processTimer.Stop();
    }

    partial void OnIsAutoRefreshChanged(bool value)
    {
        switch (value)
        {
            case true when CanInteract && ActiveTab == TaskManagerTab.Processes && !_processTimer.IsEnabled:
                _processTimer.Start();
                break;
            case false when _processTimer.IsEnabled:
                _processTimer.Stop();
                break;
        }
    }

    partial void OnProcessFilterChanged(string value) => RebuildFilteredProcesses(SelectedProcess, filterChanged: true);

    private void RejectMetrics()
    {
        ResetTrend();
        Info = null;
        Snapshot = null;
        SelectedPerformanceItem = null;
        PerformanceItems.Clear();
        _readingsExpired = false;
        StatusText = string.Empty;
        ConnectionStatus = _text.Ref("task_manager.connection.permission_denied");
    }

    private void MarkUnavailable(string key = "task_manager.connection.unavailable")
    {
        _readingsExpired = Snapshot is not null;
        ConnectionStatus = _text.Ref(key);
        StatusText = _readingsExpired ? _text.Ref("task_manager.status.stale") : default(TaskManagerLabel);
    }

    private async Task RefreshPerformanceAsync()
    {
        if (!CanInteract || !_connection.IsCurrent) return;
        var request = ++_performanceRequest;
        var cancellationToken = _lifetime.Token;
        var previous = Snapshot;
        bool Current() => request == _performanceRequest && !cancellationToken.IsCancellationRequested && _connection.IsCurrent;
        try
        {
            var infoTask = _monitor.GetPerformanceInfoAsync(cancellationToken);
            var historyTask = _monitor.GetPerformanceHistoryAsync(cancellationToken: cancellationToken);
            try { await Task.WhenAll(infoTask, historyTask); }
            catch (Exception) when (
                (infoTask.IsCompletedSuccessfully && infoTask.Result.Status == AppCapabilityResult.PermissionDenied) ||
                (historyTask.IsCompletedSuccessfully && historyTask.Result.Status == AppCapabilityResult.PermissionDenied))
            {
                // A transport error on one endpoint must not conceal revocation on the other.
                if (Current()) RejectMetrics();
                return;
            }
            if (!Current()) return;
            var info = await infoTask;
            var history = await historyTask;
            if (info.Status == AppCapabilityResult.PermissionDenied || history.Status == AppCapabilityResult.PermissionDenied)
            {
                RejectMetrics();
                return;
            }
            if (info.Data is null || history.Data is null)
            {
                if (ReferenceEquals(previous, Snapshot)) MarkUnavailable();
                return;
            }
            var samples = history.Data;
            if (samples.Count == 0)
            {
                var sample = await _monitor.GetPerformanceSnapshotAsync(cancellationToken);
                if (!Current()) return;
                if (sample.Status == AppCapabilityResult.PermissionDenied) { RejectMetrics(); return; }
                if (sample.Data is null)
                {
                    if (!ReferenceEquals(previous, Snapshot)) return;
                    if (Snapshot is null)
                    {
                        Info = info.Data;
                        BuildPerformanceItems();
                        MarkUnavailable("task_manager.connection.awaiting_sample");
                    }
                    else MarkUnavailable();
                    return;
                }
                samples = [sample.Data];
            }
            // A stream update may have arrived while either request was pending.
            if (!ReferenceEquals(previous, Snapshot) && samples.Max(sample => sample.Sequence) < _lastSequence) return;
            Info = info.Data;
            BuildPerformanceItems();
            ReplaceHistory(samples);
            ConnectionStatus = _text.Ref(_streamLive ? "task_manager.connection.live" : "task_manager.connection.snapshot_updated");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception)
        {
            if (Current() && ReferenceEquals(previous, Snapshot)) MarkUnavailable();
        }
    }

    private void ClearProcesses()
    {
        _processModeGeneration++;
        foreach (var row in _processRows.Values)
        {
            row.ExpandedStateChanged -= OnProcessExpandedStateChanged;
            row.Dispose();
        }
        _processRows.Clear();
        _allProcesses.Clear();
        FilteredProcesses.Clear();
        SelectedProcess = null;
        ProcessCountText = "0";
        HasNoMatches = false;
        HasMultipleProcessMatches = false;
        KillFeedback = string.Empty;
    }

    private void RejectProcesses()
    {
        ClearProcesses();
        IsAdministratorMode = false;
        ProcessNotice = _text.Ref("task_manager.process.permission_denied");
    }

    private async Task<bool> EnsureProcessPermissionAsync(bool request)
    {
        if (_disposed != 0 || _lifetime.IsCancellationRequested || _permissions is null || !_connection.IsCurrent) return false;
        var token = _lifetime.Token;
        var permission = _permissions.GetStatus(AppPermissions.ServerProcessesManage);
        if (permission == AppPermissionStatus.Undecided && request)
            permission = await _permissions.RequestAsync(AppPermissions.ServerProcessesManage, token);
        if (token.IsCancellationRequested || !_connection.IsCurrent) return false;
        if (permission == AppPermissionStatus.Granted) return true;
        RejectProcesses();
        return false;
    }

    private async Task RefreshProcessesAsync(bool requestPermission = false)
    {
        if (_switchingProcessMode || _lifetime.IsCancellationRequested) return;
        if (IsAdministratorMode && !_connection.IsController)
        {
            IsAdministratorMode = false;
            ClearProcesses();
        }
        if (Interlocked.CompareExchange(ref _refreshingProcesses, 1, 0) != 0) return;
        IsLoading = true;
        var generation = _processModeGeneration;
        try
        {
            if (!await EnsureProcessPermissionAsync(requestPermission)) return;
            var page = await QueryAllProcessesAsync();
            if (_disposed != 0 || generation != _processModeGeneration || !_connection.IsCurrent) return;
            if (!await EnsureProcessPermissionAsync(false)) return;
            _processListExpired = false;
            ProcessNotice = default;
            _allProcesses = page.Items.ToList();
            RebuildFilteredProcesses(SelectedProcess);
            StatusText = UpdatedStatus(Snapshot?.Timestamp ?? page.SampledAt, Snapshot);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!CanInteract || !_connection.IsCurrent || generation != _processModeGeneration) return;
            if (error is UnauthorizedAccessException || _permissions?.GetStatus(AppPermissions.ServerProcessesManage) != AppPermissionStatus.Granted)
            {
                RejectProcesses();
                return;
            }
            _processListExpired = true;
            ProcessNotice = _text.Ref(_allProcesses.Count == 0
                ? "task_manager.process.load_failed" : "task_manager.process.refresh_failed");
        }
        finally { IsLoading = false; Interlocked.Exchange(ref _refreshingProcesses, 0); }
    }

    private async Task<ProcessPageDto> QueryAllProcessesAsync()
    {
        const int pageSize = 500;
        var elevated = IsAdministratorMode;
        var token = _lifetime.Token;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var first = await _processes.QueryAsync(page: 1, pageSize: pageSize, sort: "memory", administratorMode: elevated, cancellationToken: token);
            token.ThrowIfCancellationRequested();
            if (first.TotalCount <= first.Items.Count) return first;
            var pageCount = (first.TotalCount + pageSize - 1) / pageSize;
            var remaining = await Task.WhenAll(Enumerable.Range(2, pageCount - 1)
                .Select(page => _processes.QueryAsync(page: page, pageSize: pageSize, sort: "memory", administratorMode: elevated, cancellationToken: token)));
            token.ThrowIfCancellationRequested();
            var items = first.Items.Concat(remaining.SelectMany(page => page.Items)).ToArray();
            if (remaining.All(page => page.SampledAt == first.SampledAt && page.TotalCount == first.TotalCount)
                && items.Length == first.TotalCount && items.Select(item => item.Id).Distinct().Count() == items.Length)
                return first with { Items = items };
        }
        throw new InvalidOperationException("Process snapshot changed during pagination; refresh to retry.");
    }

    public async Task LoadProcessIconAsync(ProcessTreeItemViewModel row)
    {
        if (!CanInteract || row.IsIconLoaded || row.IsDisposed) return;
        row.IsIconLoaded = true;
        if (row.Process.StartTime is not { } startTime) return;
        try
        {
            var icon = await _processes.GetIconAsync(row.Process.Id, startTime, IsAdministratorMode, _lifetime.Token);
            if (!CanInteract || !_connection.IsCurrent || row.IsDisposed || icon is null || icon.Value.Data.Length == 0) return;
            using var stream = new MemoryStream(icon.Value.Data, writable: false);
            row.IconImage = icon.Value.ContentType == "image/svg+xml"
                ? new SvgImage { Source = SvgSource.Load(stream) }
                : new Bitmap(stream);
        }
        catch { /* The row keeps its category glyph when the host has no matching icon. */ }
    }

    private void OnSnapshotReceived(PerformanceRealtimeSnapshotDto snapshot) => Dispatcher.UIThread.Post(() =>
    {
        if (!CanInteract || !_connection.IsCurrent || Info is null || snapshot.Sequence <= _lastSequence) return;
        ApplySnapshot(snapshot, false);
        _streamLive = true;
        ConnectionStatus = _text.Ref("task_manager.connection.live");
    });
    private void OnStreamReconnected() => Dispatcher.UIThread.Post(async () =>
    {
        if (_lifetime.IsCancellationRequested || !_connection.IsCurrent) return;
        _streamLive = true;
        ConnectionStatus = _text.Ref("task_manager.connection.backfilling");
        await RefreshPerformanceAsync();
    });
    private void OnStreamDisconnected() => Dispatcher.UIThread.Post(() =>
    {
        if (!CanInteract || !_connection.IsCurrent) return;
        _streamLive = false;
        _performanceRequest++;
        if (ConnectionStatus.Key != "task_manager.connection.permission_denied")
            MarkUnavailable(Snapshot is null ? "task_manager.connection.unavailable" : "task_manager.connection.disconnected");
    });

    private void BuildPerformanceItems()
    {
        (PerformanceResourceKind Kind, string Id)? selected = SelectedPerformanceItem is null
            ? null
            : (SelectedPerformanceItem.Kind, SelectedPerformanceItem.Id);
        PerformanceItems.Clear();
        ResetTrend();
        if (Info is null) return;
        var resources = new List<PerformanceResourceItem>();
        resources.Add(new PerformanceResourceItem(PerformanceResourceKind.Cpu, "cpu", "CPU", Info.Cpu.Model ?? _text.Get("task_manager.processor"), Color.Parse("#0078D4"), _text.Ref("task_manager.metric.collecting")));
        resources.Add(new PerformanceResourceItem(PerformanceResourceKind.Memory, "memory", _text.Get("task_manager.memory"), FormatBytes(Info.Memory.TotalBytes), Color.Parse("#8A2BE2"), _text.Ref("task_manager.metric.collecting")));
        foreach (var disk in Info.Disks.OrderBy(DiskSortKey, StringComparer.OrdinalIgnoreCase)) resources.Add(new PerformanceResourceItem(PerformanceResourceKind.Disk, disk.Id, DiskTitle(disk), disk.Model ?? _text.Get("task_manager.disk_io"), Color.Parse("#A65E00"), _text.Ref("task_manager.metric.collecting")));
        foreach (var network in Info.Networks) resources.Add(new PerformanceResourceItem(PerformanceResourceKind.Network, network.Id, network.Name, _text.Get("task_manager.network_adapter"), Color.Parse("#C45A00"), _text.Ref("task_manager.metric.collecting")));
        var counts = resources.CountBy(resource => resource.Title, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(StringComparer.OrdinalIgnoreCase);
        foreach (var resource in resources)
        {
            if (resource.UsesStandardDetails && counts[resource.Title] > 1 && resource.Title != resource.Id)
                resource.IdentityHint = resource.Id;
            PerformanceItems.Add(resource);
        }
        SelectedPerformanceItem = selected is null ? PerformanceItems.FirstOrDefault() : PerformanceItems.FirstOrDefault(x => x.Kind == selected.Value.Kind && x.Id == selected.Value.Id) ?? PerformanceItems.FirstOrDefault();
    }

    private void ReplaceHistory(IReadOnlyList<PerformanceRealtimeSnapshotDto> history)
    {
        ResetTrend();
        foreach (var snapshot in history.OrderBy(x => x.Sequence)) ApplySnapshot(snapshot, false);
    }

    private void ApplySnapshot(PerformanceRealtimeSnapshotDto snapshot, bool resetHistory)
    {
        switch (resetHistory)
        {
            case false when snapshot.Sequence <= _lastSequence:
                return;
            case true:
            {
                ResetTrend();
                break;
            }
        }

        _lastSequence = Math.Max(_lastSequence, snapshot.Sequence);
        _sampleTimes.Enqueue(snapshot.Timestamp);
        var trimmed = _sampleTimes.Count > HistoryCapacity;
        if (trimmed) _sampleTimes.Dequeue();
        AxisStart = _sampleTimes.Count > 1 ? _sampleTimes.Peek().LocalDateTime.ToString("HH:mm:ss") : string.Empty;
        AxisEnd = snapshot.Timestamp.LocalDateTime.ToString("HH:mm:ss");
        _readingsExpired = false;
        Snapshot = snapshot;
        foreach (var item in PerformanceItems) UpdateItem(item, snapshot);
        if (trimmed && InspectedIndex >= 0) InspectedIndex--;
        StatusText = UpdatedStatus(snapshot.Timestamp, snapshot);
    }

    private void UpdateItem(PerformanceResourceItem item, PerformanceRealtimeSnapshotDto snapshot)
    {
        if (snapshot.Health.IsStale || snapshot.Health.Error is not null)
        {
            item.MarkUnavailable();
            return;
        }
        switch (item.Kind)
        {
            case PerformanceResourceKind.Cpu:
                var cpu = snapshot.Cpu;
                var load = ValidPercent(cpu.TotalPercent);
                item.Update(load, FormatPercent(load), $"{FormatPercent(load)}  {FormatFrequency(cpu.CurrentFrequencyMHz)}",
                    _text.Get("task_manager.metric.utilization"), FormatPercent(load), _text.Get("task_manager.metric.speed"), FormatFrequency(cpu.CurrentFrequencyMHz),
                    _text.Get("task_manager.metric.processes"), FormatCount(cpu.ProcessCount), _text.Get("task_manager.threads"), FormatCount(cpu.ThreadCount));
                item.SetAdditionalDetails(
                    (_text.Get("task_manager.metric.handles"), FormatCount(cpu.HandleCount)),
                    (_text.Get("task_manager.metric.uptime"), FormatUptime(snapshot.UptimeSeconds)),
                    (_text.Get("task_manager.metric.base_speed"), FormatFrequency(Info?.Cpu.BaseFrequencyMHz)),
                    (_text.Get("task_manager.metric.sockets"), FormatCount(Info?.Cpu.SocketCount)),
                    (_text.Get("task_manager.metric.cores"), FormatCount(Info?.Cpu.PhysicalCoreCount)),
                    (_text.Get("task_manager.metric.logical_processors"), FormatCount(Info?.Cpu.LogicalProcessorCount)),
                    (_text.Get("task_manager.metric.virtualization"), FormatBoolean(Info?.Cpu.VirtualizationEnabled)),
                    (_text.Get("task_manager.metric.l1_cache"), FormatBytes(Info?.Cpu.L1CacheBytes)),
                    (_text.Get("task_manager.metric.l2_cache"), FormatBytes(Info?.Cpu.L2CacheBytes)),
                    (_text.Get("task_manager.metric.l3_cache"), FormatBytes(Info?.Cpu.L3CacheBytes)));
                break;
            case PerformanceResourceKind.Memory:
                var memory = snapshot.Memory;
                double? percent = memory.TotalBytes > 0 && memory.UsedBytes >= 0 && memory.UsedBytes <= memory.TotalBytes
                    ? memory.UsedBytes * 100d / memory.TotalBytes : null;
                item.Update(percent, percent is null ? "—" : $"{FormatBytes(memory.UsedBytes)} / {FormatBytes(memory.TotalBytes)}", FormatPercent(percent),
                    _text.Get("task_manager.metric.used"), FormatBytes(memory.UsedBytes), _text.Get("task_manager.metric.available"), FormatBytes(memory.AvailableBytes),
                    _text.Get("task_manager.metric.cached"), FormatBytes(memory.CachedBytes), _text.Get("task_manager.metric.swap_used"), FormatBytes(memory.SwapUsedBytes));
                item.SetAdditionalDetails(
                    (_text.Get("task_manager.metric.total_memory"), FormatBytes(memory.TotalBytes)),
                    (_text.Get("task_manager.metric.buffers"), FormatBytes(memory.BufferedBytes)),
                    (_text.Get("task_manager.metric.swap_total"), FormatBytes(memory.SwapTotalBytes)));
                break;
            case PerformanceResourceKind.Disk:
                var disk = snapshot.Disks.FirstOrDefault(x => x.Id == item.Id);
                if (disk is not null)
                {
                    var rate = disk.ReadBytesPerSecond + disk.WriteBytesPerSecond;
                    item.Update(rate, _text.Format("task_manager.metric.read", FormatRate(disk.ReadBytesPerSecond)), _text.Format("task_manager.metric.write", FormatRate(disk.WriteBytesPerSecond)), _text.Get("task_manager.metric.read_speed"), FormatRate(disk.ReadBytesPerSecond), _text.Get("task_manager.metric.write_speed"), FormatRate(disk.WriteBytesPerSecond), _text.Get("task_manager.metric.active_time"), FormatPercent(disk.ActivityPercent), _text.Get("task_manager.metric.average_response_time"), FormatLatency(disk.LatencyMs));
                }
                else item.MarkUnavailable();
                break;
            case PerformanceResourceKind.Network:
                var network = snapshot.Networks.FirstOrDefault(x => x.Id == item.Id);
                if (network is not null)
                {
                    var rate = network.ReceiveBytesPerSecond + network.SendBytesPerSecond;
                    item.Update(rate, _text.Format("task_manager.metric.send", FormatRate(network.SendBytesPerSecond)), _text.Format("task_manager.metric.receive", FormatRate(network.ReceiveBytesPerSecond)), _text.Get("task_manager.metric.sent"), FormatRate(network.SendBytesPerSecond), _text.Get("task_manager.metric.received"), FormatRate(network.ReceiveBytesPerSecond), _text.Get("task_manager.metric.bytes_sent"), FormatBytes(network.BytesSent), _text.Get("task_manager.metric.bytes_received"), FormatBytes(network.BytesReceived));
                }
                else item.MarkUnavailable();
                break;
        }
    }

    public string ProcessSortColumn { get; private set; } = "MemoryBytes";
    public bool ProcessSortDescending { get; private set; } = true;

    public void SortProcesses(string column)
    {
        ProcessSortDescending = column == ProcessSortColumn ? !ProcessSortDescending
            : column is "CpuPercent" or "MemoryBytes" or "ThreadCount";
        ProcessSortColumn = column;
        RebuildFilteredProcesses(SelectedProcess);
    }

    private IEnumerable<ProcessTreeItemViewModel> SortProcessRows(IEnumerable<ProcessTreeItemViewModel> rows)
    {
        var comparer = Comparer<ProcessTreeItemViewModel>.Create((left, right) =>
        {
            var a = left.Process;
            var b = right.Process;
            var result = ProcessSortColumn switch
            {
                "Name" => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name),
                "Id" => a.Id.CompareTo(b.Id),
                "CpuPercent" => a.CpuPercent.CompareTo(b.CpuPercent),
                "MemoryBytes" => a.MemoryBytes.CompareTo(b.MemoryBytes),
                "UserName" => StringComparer.CurrentCultureIgnoreCase.Compare(a.UserName, b.UserName),
                "ThreadCount" => a.ThreadCount.CompareTo(b.ThreadCount),
                _ => 0,
            };
            return ProcessSortDescending ? -result : result;
        });
        return rows.OrderBy(row => row, comparer).ThenBy(row => row.Process.Id);
    }

    private static bool Matches(ProcessInfoDto process, string[] terms)
    {
        if (terms.Length == 0) return true;
        var name = SearchText.FoldWidth(process.Name);
        var user = SearchText.FoldWidth(process.UserName ?? string.Empty);
        string? pid = null;
        foreach (var term in terms)
        {
            if (name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                user.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (pid ??= process.Id.ToString()).Contains(term, StringComparison.Ordinal)) continue;
            return false;
        }
        return true;
    }

    internal ProcessTreeItemViewModel? VisibleMatch(int direction, bool fromEdge)
    {
        if (fromEdge) return direction < 0
            ? FilteredProcesses.LastOrDefault(row => row.IsFilterMatch)
            : FilteredProcesses.FirstOrDefault(row => row.IsFilterMatch);
        if (string.IsNullOrWhiteSpace(ProcessFilter)) return null;
        var count = FilteredProcesses.Count;
        var current = SelectedProcess is null ? -1 : FilteredProcesses.IndexOf(SelectedProcess);
        if (current < 0 && direction < 0) current = count;
        for (var step = 1; step <= count; step++)
        {
            var row = FilteredProcesses[(current + step * direction + count) % count];
            if (row.IsFilterMatch) return row;
        }
        return null;
    }

    private void RebuildFilteredProcesses(ProcessTreeItemViewModel? selected, bool filterChanged = false)
    {
        if (_rebuildingProcessRows) return;
        _rebuildingProcessRows = true;
        try
        {
            (int Id, DateTimeOffset? StartTime)? selectedKey = selected is null
                ? null : (selected.Process.Id, selected.Process.StartTime);
            var nextKeys = _allProcesses.Select(process => (process.Id, process.StartTime)).ToHashSet();
            foreach (var stale in _processRows.Keys.Where(key => !nextKeys.Contains(key)).ToArray())
            {
                var old = _processRows[stale];
                old.ExpandedStateChanged -= OnProcessExpandedStateChanged;
                old.Dispose();
                _processRows.Remove(stale);
            }

            var rows = new List<ProcessTreeItemViewModel>(_allProcesses.Count);
            var byId = new Dictionary<int, ProcessTreeItemViewModel>();
            foreach (var process in _allProcesses)
            {
                var key = (process.Id, process.StartTime);
                if (!_processRows.TryGetValue(key, out var row))
                {
                    row = new ProcessTreeItemViewModel(process);
                    row.ExpandedStateChanged += OnProcessExpandedStateChanged;
                    _processRows.Add(key, row);
                }
                else row.Process = process;
                rows.Add(row);
                byId[process.Id] = row;
            }

            var parentIds = new Dictionary<int, int>();
            var children = rows.ToDictionary(row => row.Process.Id, _ => new List<ProcessTreeItemViewModel>());
            var roots = new List<ProcessTreeItemViewModel>();
            foreach (var row in rows)
            {
                var process = row.Process;
                if (process.ParentProcessId is { } parentId && parentId != process.Id && byId.TryGetValue(parentId, out var parent)
                    && string.Equals(parent.Process.Name, process.Name, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(parent.Process.UserName, process.UserName, StringComparison.OrdinalIgnoreCase)
                    && (parent.Process.StartTime is null || process.StartTime is null || parent.Process.StartTime <= process.StartTime))
                {
                    parentIds[process.Id] = parentId;
                    children[parentId].Add(row);
                }
                else roots.Add(row);
            }
            // Present related instances as a shallow application group, rather than an OS ancestry tree.
            foreach (var row in rows)
            {
                var id = row.Process.Id;
                var ancestry = new HashSet<int> { id };
                while (parentIds.TryGetValue(id, out var parentId) && ancestry.Add(parentId)) id = parentId;
                if (id == row.Process.Id || parentIds.ContainsKey(id)) continue;
                var previousParent = parentIds[row.Process.Id];
                if (previousParent == id) continue;
                children[previousParent].Remove(row);
                children[id].Add(row);
                parentIds[row.Process.Id] = id;
            }
            var terms = SearchText.FoldWidth(ProcessFilter).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var filter = string.Join(' ', terms);
            foreach (var row in rows)
                row.IsFilterMatch = Matches(row.Process, terms);
            var matches = rows.Count(row => row.IsFilterMatch);
            ProcessCountText = filter.Length == 0 ? rows.Count.ToString() : $"{matches} / {rows.Count}";
            HasNoMatches = rows.Count > 0 && matches == 0 && filter.Length > 0;

            var included = new HashSet<int>();
            if (string.IsNullOrWhiteSpace(filter)) included.UnionWith(byId.Keys);
            else
            {
                foreach (var row in rows.Where(row => row.IsFilterMatch))
                {
                    var id = row.Process.Id;
                    while (included.Add(id) && parentIds.TryGetValue(id, out var parentId)) id = parentId;
                }
            }

            foreach (var row in rows)
                row.ApplyFilter(filter, children[row.Process.Id].Count(child => included.Contains(child.Process.Id)));

            var visible = new List<ProcessTreeItemViewModel>(included.Count);
            var visited = new HashSet<int>();
            void AddVisible(ProcessTreeItemViewModel row, int depth)
            {
                var id = row.Process.Id;
                if (!included.Contains(id) || !visited.Add(id)) return;
                row.Depth = depth;
                visible.Add(row);
                if (row.IsExpanded)
                    foreach (var child in SortProcessRows(children[id])) AddVisible(child, depth + 1);
            }

            var reachable = new HashSet<int>();
            void MarkSubtree(ProcessTreeItemViewModel root)
            {
                var pending = new Stack<ProcessTreeItemViewModel>();
                pending.Push(root);
                while (pending.TryPop(out var row))
                    if (reachable.Add(row.Process.Id))
                        foreach (var child in children[row.Process.Id]) pending.Push(child);
            }
            foreach (var root in SortProcessRows(roots)) { MarkSubtree(root); AddVisible(root, 0); }
            // Only disconnected cycles need a synthetic root. Collapsed descendants already
            // belong to a root and must remain hidden.
            foreach (var row in SortProcessRows(rows))
                if (!reachable.Contains(row.Process.Id)) { MarkSubtree(row); AddVisible(row, 0); }
            UpdateVisibleRows(visible);
            HasMultipleProcessMatches = filter.Length > 0 && visible.Where(row => row.IsFilterMatch).Skip(1).Any();
            // Ancestors provide tree context. Do not carry a previous action target into a new search.
            SelectedProcess = selectedKey is { } identity
                ? FilteredProcesses.FirstOrDefault(row => row.Process.Id == identity.Id && row.Process.StartTime == identity.StartTime
                    && (!filterChanged || row.IsFilterMatch))
                : null;
        }
        finally { _rebuildingProcessRows = false; }
    }

    private void UpdateVisibleRows(List<ProcessTreeItemViewModel> next)
    {
        // Rows already publish metric changes. Do not tear down the grid for a new sample
        // or for a single contiguous insertion/removal (including tree expansion).
        var current = FilteredProcesses;
        var start = 0;
        while (start < current.Count && start < next.Count && ReferenceEquals(current[start], next[start])) start++;
        var oldEnd = current.Count;
        var newEnd = next.Count;
        while (oldEnd > start && newEnd > start && ReferenceEquals(current[oldEnd - 1], next[newEnd - 1]))
        {
            oldEnd--;
            newEnd--;
        }

        // A broad reorder is cheaper to rebuild than to remove and reinsert most rows.
        // For local changes remove the old range first, so sorted items never appear twice.
        if (oldEnd - start + newEnd - start > Math.Max(current.Count, next.Count) ||
            (next.Count == 0 && current.Count > 0))
        {
            current.Clear();
            foreach (var row in next) current.Add(row);
            return;
        }
        for (var index = oldEnd - 1; index >= start; index--) current.RemoveAt(index);
        for (var index = start; index < newEnd; index++) current.Insert(index, next[index]);
    }

    private void OnProcessExpandedStateChanged(object? sender, EventArgs e) => RebuildFilteredProcesses(SelectedProcess);

    private void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs args)
    {
        if (Dispatcher.UIThread.CheckAccess()) OnPropertyChanged(string.Empty);
        else Dispatcher.UIThread.Post(() =>
        {
            if (_disposed == 0) OnPropertyChanged(string.Empty);
        });
    }

    private void OnConnectionInvalidated()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnConnectionInvalidated);
            return;
        }
        if (!CanInteract) return;

        // The capabilities are bound to this identity. A stream outage can keep a snapshot,
        // but an invalidated identity must release it and cannot reconnect this window.
        Stop();
        IsAutoRefresh = false;
        IsLoading = false;
        IsAdministratorMode = false;
        ProcessNotice = default;
        Info = null;
        Snapshot = null;
        SelectedPerformanceItem = null;
        PerformanceItems.Clear();
        ResetTrend();
        ClearProcesses();
        ProcessFilter = string.Empty;
        ConnectionStatus = _text.Ref("task_manager.connection.ended");
        StatusText = _text.Ref("task_manager.status.reopen");
        OnPropertyChanged(nameof(CanInteract));
        NotifyActions();
    }

    private static string FormatBytes(long? bytes) => bytes is null or < 0 ? "—" : Converters.BytesConverter.FormatBytes(bytes.Value);
    private string FormatRate(long bytes) => Converters.BytesConverter.FormatBytes(bytes) + _text.Get("task_manager.metric.per_second");
    private static double? ValidPercent(double? percent) => percent is >= 0 and <= 100 ? percent : null;
    private static string FormatPercent(double? percent) => ValidPercent(percent) is { } value ? $"{value:0}%" : "—";
    private TaskManagerLabel UpdatedStatus(DateTimeOffset time, PerformanceRealtimeSnapshotDto? sample)
    {
        if (_readingsExpired) return _text.Ref("task_manager.status.stale");
        if (sample is { Health: var health } && (health.IsStale || health.Error is not null))
        {
            var key = health.Error is null ? "task_manager.status.stale" : "task_manager.status.sampler_error";
            return health.LastSuccessfulSampleAt is { } last
                ? _text.Ref(key + "_since", last.LocalDateTime)
                : _text.Ref(key);
        }
        return _text.Ref("task_manager.status.updated", time.LocalDateTime,
            ValidPercent(sample?.Cpu.TotalPercent) is { } value ? $"{value:0.0}%" : "—");
    }
    private static string FormatLatency(double? milliseconds) => milliseconds is null ? "—" : $"{milliseconds.Value:0.0} ms";
    private string DiskSortKey(DiskInfoDto disk)
    {
        var firstWindowsVolume = disk.FilesystemIds
            .Select(id => Info?.Filesystems.FirstOrDefault(filesystem => filesystem.Id == id)?.MountPoint)
            .Where(mount => mount is { Length: >= 2 } && mount[1] == ':')
            .OrderBy(mount => mount, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        return firstWindowsVolume is null ? $"~{disk.Id}" : $"{firstWindowsVolume}\0{disk.Id}";
    }
    private string DiskTitle(DiskInfoDto disk)
    {
        var title = disk.Id.StartsWith("windows-disk:", StringComparison.Ordinal)
            ? _text.Format("task_manager.disk_detail", disk.Id["windows-disk:".Length..])
            : disk.Name;
        var mounts = disk.FilesystemIds
            .Select(id => Info?.Filesystems.FirstOrDefault(filesystem => filesystem.Id == id))
            .Where(filesystem => filesystem is not null)
            .Select(filesystem => FormatMountName(filesystem!))
            .ToArray();
        return mounts.Length == 0 ? title : $"{title} ({string.Join(", ", mounts)})";
    }

    private static string FormatMountName(FilesystemInfoDto filesystem)
    {
        var mount = filesystem.MountPoint;
        return mount.Length >= 2 && mount[1] == ':' ? mount.TrimEnd('\\', '/') : mount;
    }
    private static string FormatFrequency(double? mhz) => mhz is null ? "—" : mhz >= 1000 ? $"{mhz / 1000:0.00} GHz" : $"{mhz:0} MHz";
    private static string FormatCount(long? value) => value is null or < 0 ? "—" : value.Value.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
    private string FormatBoolean(bool? value) => value is null ? "—" : _text.Get(value.Value ? "task_manager.boolean.enabled" : "task_manager.boolean.disabled");
    private string FormatUptime(long seconds)
    {
        if (seconds < 0) return "—";
        var uptime = TimeSpan.FromSeconds(seconds);
        return uptime.TotalDays >= 1
            ? _text.Format("task_manager.uptime_days", (int)uptime.TotalDays, uptime.Hours, uptime.Minutes, uptime.Seconds)
            : $"{uptime.Hours:00}:{uptime.Minutes:00}:{uptime.Seconds:00}";
    }
}

public enum TaskManagerTab { Performance, Processes }
public enum PerformanceResourceKind { Cpu, Memory, Disk, Network }

public sealed partial class PerformanceResourceItem : ObservableObject
{
    public PerformanceResourceItem(PerformanceResourceKind kind, string id, string title, string subtitle, Color accentColor, TaskManagerLabel initialMetric)
    { Kind = kind; Id = id; Title = string.IsNullOrWhiteSpace(title) ? id : title; Subtitle = subtitle; AccentColor = accentColor; History = []; _metric = initialMetric; }

    public PerformanceResourceKind Kind { get; }
    public bool IsCpu => Kind == PerformanceResourceKind.Cpu;
    public bool IsMemory => Kind == PerformanceResourceKind.Memory;
    public bool UsesStandardDetails => !IsCpu && !IsMemory;
    public string Id { get; }
    public string Title { get; }
    public string Subtitle { get; }
    public string? IdentityHint { get; internal set; }
    public string DisplayTitle => IdentityHint is null ? Title : $"{Title} · {IdentityHint}";
    public override string ToString() => DisplayTitle;
    public Color AccentColor { get; }
    public ObservableCollection<double?> History { get; }
    [ObservableProperty] private TaskManagerLabel _metric;
    [ObservableProperty] private string _sideDetail = string.Empty;
    public double ChartMaximum => IsCpu || IsMemory ? 100 : Math.Max(1_048_576, (History.Max() ?? 0) * 1.25);
    [ObservableProperty] private TaskManagerLabel _detail1Label;
    [ObservableProperty] private string _detail1Value = "—";
    [ObservableProperty] private TaskManagerLabel _detail2Label;
    [ObservableProperty] private string _detail2Value = "—";
    [ObservableProperty] private TaskManagerLabel _detail3Label;
    [ObservableProperty] private string _detail3Value = "—";
    [ObservableProperty] private TaskManagerLabel _detail4Label;
    [ObservableProperty] private string _detail4Value = "—";
    [ObservableProperty] private TaskManagerLabel _detail5Label;
    [ObservableProperty] private string _detail5Value = "—";
    [ObservableProperty] private TaskManagerLabel _detail6Label;
    [ObservableProperty] private string _detail6Value = "—";
    [ObservableProperty] private TaskManagerLabel _detail7Label;
    [ObservableProperty] private string _detail7Value = "—";
    [ObservableProperty] private TaskManagerLabel _detail8Label;
    [ObservableProperty] private string _detail8Value = "—";
    [ObservableProperty] private TaskManagerLabel _detail9Label;
    [ObservableProperty] private string _detail9Value = "—";
    [ObservableProperty] private TaskManagerLabel _detail10Label;
    [ObservableProperty] private string _detail10Value = "—";
    [ObservableProperty] private TaskManagerLabel _detail11Label;
    [ObservableProperty] private string _detail11Value = "—";
    [ObservableProperty] private TaskManagerLabel _detail12Label;
    [ObservableProperty] private string _detail12Value = "—";
    [ObservableProperty] private TaskManagerLabel _detail13Label;
    [ObservableProperty] private string _detail13Value = "—";
    [ObservableProperty] private TaskManagerLabel _detail14Label;
    [ObservableProperty] private string _detail14Value = "—";

    public void ClearHistory()
    {
        History.Clear();
        OnPropertyChanged(nameof(ChartMaximum));
    }
    public void MarkUnavailable()
    {
        Update(null, "—", "—", Detail1Label, "—", Detail2Label, "—", Detail3Label, "—", Detail4Label, "—");
        SetAdditionalDetails();
    }

    public void Update(double? value, string metric, string sideDetail, string l1, string v1, string l2, string v2, string l3, string v3, string l4, string v4)
    {
        Metric = metric; SideDetail = sideDetail;
        Detail1Label = l1; Detail1Value = v1; Detail2Label = l2; Detail2Value = v2; Detail3Label = l3; Detail3Value = v3; Detail4Label = l4; Detail4Value = v4;
        History.Add(value is >= 0 and <= double.MaxValue ? value : null);
        while (History.Count > TaskManagerViewModel.HistoryCapacity) History.RemoveAt(0);
        if (!IsCpu && !IsMemory) OnPropertyChanged(nameof(ChartMaximum));
    }

    public void SetAdditionalDetails(params (string Label, string Value)[] details)
    {
        var values = details.Concat(Enumerable.Repeat((Label: string.Empty, Value: "—"), 10)).ToArray();
        Detail5Label = values[0].Label; Detail5Value = values[0].Value;
        Detail6Label = values[1].Label; Detail6Value = values[1].Value;
        Detail7Label = values[2].Label; Detail7Value = values[2].Value;
        Detail8Label = values[3].Label; Detail8Value = values[3].Value;
        Detail9Label = values[4].Label; Detail9Value = values[4].Value;
        Detail10Label = values[5].Label; Detail10Value = values[5].Value;
        Detail11Label = values[6].Label; Detail11Value = values[6].Value;
        Detail12Label = values[7].Label; Detail12Value = values[7].Value;
        Detail13Label = values[8].Label; Detail13Value = values[8].Value;
        Detail14Label = values[9].Label; Detail14Value = values[9].Value;
    }
}

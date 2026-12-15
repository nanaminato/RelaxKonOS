using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Core.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Examples.ServerMonitor.Services;

namespace RelaxKonOS.Examples.ServerMonitor.ViewModels;

/// <summary>Sampling, formatting, and settings state for one Server Monitor window.</summary>
public sealed partial class ServerMonitorViewModel : ObservableObject
{
    private readonly IServerMonitor _monitor;
    private readonly IExternalServerConnection _connection;
    private bool _expired;
    private readonly MonitorSettingsStore _settingsStore;
    private MonitorSettings _settings;
    private CancellationTokenSource? _shutdown;
    private readonly object _refreshGate = new();
    private Task _refresh = Task.CompletedTask;
    private readonly Func<Task> _openPermissions;
    private bool _showPermissionPath;
    private int _permissionVersion;
    [ObservableProperty] private bool _needsPermission;

    public ServerMonitorViewModel(IServerMonitor monitor, IExternalServerConnection connection, MonitorSettings settings, MonitorSettingsStore settingsStore, string language, Func<Task> openPermissions)
    {
        _monitor = monitor;
        _openPermissions = openPermissions;
        _connection = connection;
        _settings = settings.Normalize();
        _settingsStore = settingsStore;
        Labels = new MonitorText(language);
        _statusText = Labels.Connecting;
        _selectedRefreshOption = RefreshOptions.First(option => option.Milliseconds == _settings.RefreshIntervalMilliseconds);
        _selectedHistoryOption = HistoryOptions.First(option => option.Samples == _settings.HistoryLength);
        UpdateIntervalLabels();
    }

    public MonitorText Labels { get; private set; }
    private ServerMetricsSnapshot? _lastSample;
    // A failed poll clears the display, but must not let a replay fill the gap.
    private DateTimeOffset? _lastAcceptedTime;
    private Func<MonitorText, string> _status = text => text.Connecting;

    public void SelectLanguage(string language)
    {
        Labels = new MonitorText(language);
        OnPropertyChanged(nameof(Labels));
        NotifyChartLabels();
        StatusText = _status(Labels);
        UpdateIntervalLabels();
        if (_lastSample is not null) Present(_lastSample, NetworkRates(_lastSample));
    }

    private void UpdateIntervalLabels()
    {
        foreach (var option in RefreshOptions)
            option.Label = string.Format(Labels.Seconds, option.Milliseconds / 1000);
        if (SelectedRefreshOption is { } selected) UpdateHistoryLabels(selected);
    }

    private void UpdateHistoryLabels(RefreshOption interval)
    {
        foreach (var option in HistoryOptions)
            option.Label = Labels.HistoryDuration(option.Samples, interval.Milliseconds / 1000);
    }

    private void SetStatus(Func<MonitorText, string> status, bool olderSample = false)
    {
        HasOlderSample = olderSample;
        _status = status;
        StatusText = status(Labels);
    }

    public ObservableCollection<double?> CpuHistory { get; } = [];
    public ObservableCollection<double?> MemoryHistory { get; } = [];
    public ObservableCollection<double?> NetworkHistory { get; } = [];
    public IReadOnlyList<RefreshOption> RefreshOptions { get; } = [new(1000), new(2000), new(5000), new(10000)];
    public IReadOnlyList<HistoryOption> HistoryOptions { get; } = [new(30), new(60), new(120), new(240)];
    public ObservableCollection<MetricRow> CpuCores { get; } = [];
    public ObservableCollection<MetricRow> Disks { get; } = [];
    public ObservableCollection<MetricRow> Networks { get; } = [];
    public ObservableCollection<MetricRow> Gpus { get; } = [];

    [ObservableProperty] private bool _hasOlderSample;
    [ObservableProperty] private string _statusText;
    [ObservableProperty] private string _lastUpdatedText = string.Empty;
    [ObservableProperty] private string _cpuPercentText = "—";
    [ObservableProperty] private string _memoryPercentText = "—";
    [ObservableProperty] private string _networkRateText = "—";
    [ObservableProperty] private string _memoryCapacityText = string.Empty;
    [ObservableProperty] private string _networkRatesText = string.Empty;
    [ObservableProperty] private string _uptimeText = "—";
    [ObservableProperty] private string? _deviceQuery;
    [ObservableProperty] private bool _showDisks = true;
    [ObservableProperty] private bool _showNetworks = true;
    [ObservableProperty] private bool _showGpus = true;
    [ObservableProperty] private bool _canCycleDevices;
    [ObservableProperty] private bool _noDeviceMatch;
    [ObservableProperty] private string _deviceCount = string.Empty;
    [ObservableProperty] private string _deviceCountDescription = string.Empty;
    [ObservableProperty] private string _diskHint = string.Empty;
    [ObservableProperty] private string _networkHint = string.Empty;
    [ObservableProperty] private string _gpuHint = string.Empty;
    [ObservableProperty] private RefreshOption? _selectedRefreshOption;
    [ObservableProperty] private HistoryOption? _selectedHistoryOption;

    [ObservableProperty] private bool _settingsUnsaved;
    private CancellationTokenSource? _refreshDelay;
    [ObservableProperty] private bool _autoRefresh = true;
    public bool CanSchedule => CanRefresh();

    // Wake the loop on either transition. An in-flight read may also belong to F5.
    private TimeSpan? _pausedInterval;
    partial void OnAutoRefreshChanged(bool value)
    {
        StatusText = _status(Labels);
        if (!value) _pausedInterval ??= TimeSpan.FromMilliseconds(_settings.RefreshIntervalMilliseconds);
        _refreshDelay?.Cancel();
    }

    public async Task StartAsync(CancellationToken closed)
    {
        _shutdown = CancellationTokenSource.CreateLinkedTokenSource(closed);
        using var observation = _connection.ObserveInvalidation(ExpireConnection);
        try
        {
            while (!_shutdown.IsCancellationRequested)
            {
                if (AutoRefresh) await RefreshCoreAsync(_shutdown.Token);
                using var delay = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                _refreshDelay = delay;
                if (AutoRefresh) delay.CancelAfter(_settings.RefreshIntervalMilliseconds);
                try { await Task.Delay(Timeout.Infinite, delay.Token); }
                catch (OperationCanceledException) when (delay.IsCancellationRequested) { }
                finally { _refreshDelay = null; }
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        finally
        {
            _shutdown.Dispose();
            _shutdown = null;
        }
    }

    private void ExpireConnection()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(ExpireConnection);
            return;
        }
        if (_expired) return;
        _expired = true;
        NeedsPermission = false;
        _shutdown?.Cancel();
        ClearHistory();
        ClearReadings(text => text.Reopen);
        RefreshCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanSchedule));
    }

    partial void OnNeedsPermissionChanged(bool value)
    {
        _permissionVersion++;
        _showPermissionPath = false;
        OpenPermissionsCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(NeedsPermission))]
    private async Task OpenPermissionsAsync()
    {
        if (!NeedsPermission || !CanRefresh()) return;
        var version = _permissionVersion;
        try
        {
            await _openPermissions();
            if (version != _permissionVersion || !CanRefresh()) return;
            _showPermissionPath = false;
            SetStatus(text => text.Denied);
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (version != _permissionVersion || !CanRefresh()) return;
            _showPermissionPath = true;
            SetStatus(text => text.PermissionPath);
        }
    }

    private bool CanRefresh() => !_expired && _connection.IsCurrent;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAsync() => RefreshCoreAsync(_shutdown?.Token ?? CancellationToken.None);

    public double NetworkMaximum => Math.Max(1048576, NetworkHistory.Max() ?? 0);
    public string NetworkMaximumText => string.Format(Labels.Maximum, FormatRate(NetworkMaximum));

    public string CpuPeakText => PeakPercent(CpuHistory);
    public string MemoryPeakText => PeakPercent(MemoryHistory);
    public string NetworkPeakText => NetworkHistory.Max() is { } peak
        ? string.Format(Labels.Peak, FormatRate(peak)) : Labels.NoSamples;

    private string PeakPercent(IEnumerable<double?> values) => values.Max() is { } peak
        ? string.Format(Labels.Peak, Percent(peak)) : Labels.NoSamples;

    private readonly List<DateTimeOffset?> _sampleTimes = [];
    [ObservableProperty] private int _sampleIndex = -1;

    partial void OnSampleIndexChanged(int value) => NotifyChartLabels();

    public string CpuReadingName => $"{Labels.CpuUsage} · {CpuChartText}";
    public string CpuChartText => Reading(CpuHistory, CpuPeakText, value => Percent(value));
    public string MemoryReadingName => $"{Labels.MemoryUsage} · {MemoryChartText}";
    public string MemoryChartText => Reading(MemoryHistory, MemoryPeakText, value => Percent(value));
    public string NetworkReadingName => $"{Labels.Throughput} · {NetworkChartText}";
    public string NetworkChartText => Reading(NetworkHistory, NetworkPeakText, FormatRate);

    private string Reading(IReadOnlyList<double?> values, string peak, Func<double, string> format)
    {
        if (SampleIndex < 0 || SampleIndex >= _sampleTimes.Count) return peak;
        if (_sampleTimes[SampleIndex] is not { } time) return Labels.MissingSample;
        var value = values[SampleIndex] is { } sample ? format(sample) : "—";
        return $"{time.LocalDateTime:HH:mm:ss} · {value}";
    }

    public string ChartAction => SampleIndex < 0 ? Labels.LocatePeak : Labels.ShowPeaks;
    public bool CanInspectCpu => SampleIndex >= 0 || CpuHistory.Any(value => value.HasValue);
    public bool CanInspectMemory => SampleIndex >= 0 || MemoryHistory.Any(value => value.HasValue);
    public bool CanInspectNetwork => SampleIndex >= 0 || NetworkHistory.Any(value => value.HasValue);

    private void NotifyChartLabels()
    {
        OnPropertyChanged(nameof(ChartAction));
        OnPropertyChanged(nameof(CanInspectCpu));
        OnPropertyChanged(nameof(CanInspectMemory));
        OnPropertyChanged(nameof(CanInspectNetwork));
        OnPropertyChanged(nameof(CpuReadingName));
        OnPropertyChanged(nameof(CpuChartText));
        OnPropertyChanged(nameof(MemoryReadingName));
        OnPropertyChanged(nameof(MemoryChartText));
        OnPropertyChanged(nameof(NetworkReadingName));
        OnPropertyChanged(nameof(NetworkChartText));
        OnPropertyChanged(nameof(CpuPeakText));
        OnPropertyChanged(nameof(MemoryPeakText));
        OnPropertyChanged(nameof(NetworkPeakText));
        OnPropertyChanged(nameof(NetworkMaximumText));
    }

    private bool HasHistory() => CpuHistory.Count > 0;

    private void UpdateChartState()
    {
        var removed = _sampleTimes.Count - CpuHistory.Count;
        if (removed > 0)
        {
            _sampleTimes.RemoveRange(0, removed);
            SampleIndex = Math.Max(-1, SampleIndex - removed);
        }
        OnPropertyChanged(nameof(NetworkMaximum));
        NotifyChartLabels();
        ClearHistoryCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(HasHistory))]
    private void ClearHistory()
    {
        _lastAcceptedTime = null;
        if (HasOlderSample) ClearClockWarning();
        CpuHistory.Clear();
        MemoryHistory.Clear();
        NetworkHistory.Clear();
        UpdateChartState();
    }

    partial void OnSelectedRefreshOptionChanged(RefreshOption? value)
    {
        if (value is null) return;
        UpdateHistoryLabels(value);
        if (AutoRefresh) _refreshDelay?.CancelAfter(value.Milliseconds);
        SaveSettings(_settings with { RefreshIntervalMilliseconds = value.Milliseconds });
    }

    partial void OnSelectedHistoryOptionChanged(HistoryOption? value)
    {
        if (value is null) return;
        SaveSettings(_settings with { HistoryLength = value.Samples });
        TrimHistory(CpuHistory);
        TrimHistory(MemoryHistory);
        TrimHistory(NetworkHistory);
        UpdateChartState();
    }

    private Task RefreshCoreAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || !CanRefresh()) return Task.CompletedTask;
        // Polling and F5 share one read and one update of the chart history.
        lock (_refreshGate)
        {
            if (_refresh.IsCompleted) _refresh = ReadSnapshotAsync(cancellationToken);
            return _refresh;
        }
    }

    private async Task ReadSnapshotAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await _monitor.GetSnapshotAsync(cancellationToken).WaitAsync(cancellationToken);
            await Dispatcher.UIThread.InvokeAsync(() => { if (!cancellationToken.IsCancellationRequested && CanRefresh()) ApplyResult(result); });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!cancellationToken.IsCancellationRequested && CanRefresh())
                {
                    NeedsPermission = false;
                    ClearReadings(text => text.Offline);
                }
            });
        }
    }

    private void ApplyResult(ServerMetricsResult result)
    {
        NeedsPermission = result.Status == AppCapabilityResult.PermissionDenied;
        if (NeedsPermission)
        {
            ClearHistory();
            ClearReadings(text => _showPermissionPath ? text.PermissionPath : text.Denied);
            return;
        }
        if (result.Status != AppCapabilityResult.Succeeded || result.Snapshot is null)
        {
            ClearReadings(text => text.Unavailable);
            return;
        }

        var snapshot = result.Snapshot;
        if (_lastAcceptedTime is { } latest && snapshot.Timestamp <= latest)
        {
            if (snapshot.Timestamp < latest)
                SetStatus(text => _lastSample is null ? text.OlderAfterGap : text.OlderSample, olderSample: true);
            else if (HasOlderSample || _lastSample is null)
                ClearClockWarning();
            return;
        }
        var (receive, send) = NetworkRates(snapshot);
        // Only an accepted timestamp can end a pause. Keep a single break regardless of its duration.
        if (_pausedInterval is { } interval && _sampleTimes.LastOrDefault() is { } previous &&
            snapshot.Timestamp - previous >= interval * 2)
            AppendGap();
        _pausedInterval = AutoRefresh ? null : TimeSpan.FromMilliseconds(_settings.RefreshIntervalMilliseconds);
        _sampleTimes.Add(snapshot.Timestamp);
        AppendHistory(CpuHistory, ValidPercent(snapshot.CpuPercent));
        AppendHistory(MemoryHistory, MemoryPercent(snapshot));
        AppendHistory(NetworkHistory, receive + send);
        UpdateChartState();

        _lastAcceptedTime = snapshot.Timestamp;
        _lastSample = snapshot;
        SetStatus(_ => string.Empty);
        Present(snapshot, (receive, send));
    }

    private void ClearClockWarning() =>
        SetStatus(_lastSample is null
            ? text => AutoRefresh ? text.WaitingForSample : text.ManualRefreshNeeded
            : _ => string.Empty);

    private void ClearReadings(Func<MonitorText, string> status)
    {
        _lastSample = null;
        CpuPercentText = MemoryPercentText = NetworkRateText = UptimeText = "—";
        if (_expired || NeedsPermission) DeviceQuery = null;
        MemoryCapacityText = NetworkRatesText = string.Empty;
        LastUpdatedText = DiskHint = NetworkHint = GpuHint = string.Empty;
        CpuCores.Clear();
        Disks.Clear();
        Networks.Clear();
        Gpus.Clear();
        FilterDevices();
        if (HasHistory())
        {
            AppendGap();
            UpdateChartState();
        }
        SetStatus(status);
    }

    private static double? ValidPercent(double? value) => value is >= 0 and <= 100 ? value : null;
    private static bool HasMemoryCapacity(ServerMetricsSnapshot sample) =>
        sample.MemoryTotalBytes > 0 && sample.MemoryUsedBytes >= 0 && sample.MemoryUsedBytes <= sample.MemoryTotalBytes;
    private static double? MemoryPercent(ServerMetricsSnapshot sample) =>
        HasMemoryCapacity(sample) ? ValidPercent(sample.MemoryPercent) : null;
    private static string Percent(double? value) => ValidPercent(value) is { } valid ? $"{valid:0.0}%" : "—";

    private static (double? Receive, double? Send) NetworkRates(ServerMetricsSnapshot snapshot)
    {
        if (snapshot.Networks.Count == 0) return (null, null);
        double? receive = 0, send = 0;
        foreach (var network in snapshot.Networks)
        {
            receive += network.ReceiveRateBytesPerSecond >= 0 ? network.ReceiveRateBytesPerSecond : (double?)null;
            send += network.SendRateBytesPerSecond >= 0 ? network.SendRateBytesPerSecond : (double?)null;
        }
        return (receive, send);
    }

    private void Present(ServerMetricsSnapshot snapshot, (double? Receive, double? Send) rates)
    {
        CpuPercentText = Percent(snapshot.CpuPercent);
        MemoryPercentText = Percent(MemoryPercent(snapshot));
        MemoryCapacityText = HasMemoryCapacity(snapshot)
            ? string.Format(Labels.MemoryCapacity, FormatBytes(snapshot.MemoryUsedBytes), FormatBytes(snapshot.MemoryTotalBytes))
            : string.Empty;
        var (receive, send) = rates;
        NetworkRateText = (receive + send) is { } total ? FormatRate(total) : "—";
        NetworkRatesText = receive == null && send == null ? string.Empty :
            string.Format(Labels.NetworkRates, receive is { } down ? FormatRate(down) : "—", send is { } up ? FormatRate(up) : "—");
        UptimeText = string.Format(Labels.Uptime, snapshot.CpuCoreCount, FormatUptime(snapshot.UptimeSeconds));
        UpdateRows(CpuCores, snapshot.CpuPerCorePercent.Select((value, index) => ($"CPU {index}", Percent(value))));
        UpdateRows(Disks, snapshot.Disks.Select(disk => (disk.Name,
            disk.TotalBytes <= 0 || disk.UsedBytes < 0 || disk.UsedBytes > disk.TotalBytes || ValidPercent(disk.Percent) is null
                ? "—" : $"{disk.Percent:0}% · {FormatBytes(disk.UsedBytes)} / {FormatBytes(disk.TotalBytes)}")));
        UpdateRows(Networks, snapshot.Networks.Select(network => (network.Name,
            $"↓ {FormatRate(network.ReceiveRateBytesPerSecond)}    ↑ {FormatRate(network.SendRateBytesPerSecond)}")));
        UpdateRows(Gpus, snapshot.Gpus.Select(gpu => (gpu.Name,
            $"{(ValidPercent(gpu.UsagePercent) is { } usage ? $"{usage:0}%" : "—")}" +
            (gpu.TemperatureCelsius is { } temperature && double.IsFinite(temperature) ? $" · {temperature:0}°C" : string.Empty))));
        FilterDevices();
        LastUpdatedText = string.Format(Labels.Updated, snapshot.Timestamp.LocalDateTime);
    }

    private void SaveSettings(MonitorSettings settings)
    {
        _settings = settings.Normalize();
        PersistSettings();
    }

    [RelayCommand]
    private void PersistSettings() => SettingsUnsaved = !_settingsStore.TrySave(_settings);

    private string[] _deviceTerms = [];

    partial void OnDeviceQueryChanged(string? value)
    {
        _deviceTerms = SearchText.FoldWidth(value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        FilterDevices();
    }

    private void FilterDevices()
    {
        var unfiltered = _deviceTerms.Length == 0;
        var matches = 0;
        (string Hint, bool Visible) Apply(ObservableCollection<MetricRow> rows, string group, string empty)
        {
            if (rows.Count == 0) return (_lastSample is null ? string.Empty : empty, unfiltered);
            var before = matches;
            group = SearchText.FoldWidth(group);
            foreach (var row in rows)
            {
                row.Matches = unfiltered || _deviceTerms.All(term =>
                    group.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    row.SearchName.Contains(term, StringComparison.OrdinalIgnoreCase));
                if (row.Matches) matches++;
            }
            return matches > before ? (string.Empty, true) : (Labels.NoMatch, false);
        }
        (DiskHint, ShowDisks) = Apply(Disks, Labels.Disks, Labels.NoDisks);
        (NetworkHint, ShowNetworks) = Apply(Networks, Labels.Adapters, Labels.NoNetworks);
        (GpuHint, ShowGpus) = Apply(Gpus, "GPU", Labels.NoGpu);
        NoDeviceMatch = _lastSample != null && !unfiltered && matches == 0;
        var total = Disks.Count + Networks.Count + Gpus.Count;
        var showCount = !unfiltered && matches > 0 && _lastSample != null;
        CanCycleDevices = showCount && matches > 1;
        DeviceCountDescription = showCount ? string.Format(Labels.DeviceCount, matches, total) : string.Empty;
        DeviceCount = showCount ? $"{matches} / {total}" : string.Empty;
    }

    private void AppendGap()
    {
        _sampleTimes.Add(null);
        AppendHistory(CpuHistory, null);
        AppendHistory(MemoryHistory, null);
        AppendHistory(NetworkHistory, null);
    }

    private void AppendHistory(ObservableCollection<double?> history, double? value)
    {
        history.Add(value);
        TrimHistory(history);
    }

    private void TrimHistory(ObservableCollection<double?> history)
    {
        while (history.Count > _settings.HistoryLength)
            history.RemoveAt(0);
    }

    private void UpdateRows(ObservableCollection<MetricRow> rows, IEnumerable<(string Name, string Value)> readings)
    {
        // Keep selection and focus on the existing device while its reading changes.
        // Match duplicate names in order without assuming a device name is unique.
        var index = 0;
        foreach (var (name, value) in readings)
        {
            var match = index;
            while (match < rows.Count && rows[match].Name != name) match++;
            if (match == rows.Count) rows.Insert(index, new MetricRow(name, value));
            else
            {
                if (match != index) rows.Move(match, index);
                rows[index].Value = value;
            }
            index++;
        }
        while (rows.Count > index) rows.RemoveAt(rows.Count - 1);
        if (rows == CpuCores) return;

        // The snapshot has no hardware IDs. Ordinals refer only to this sample.
        var totals = rows.CountBy(row => row.Name, StringComparer.Ordinal).ToDictionary();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var count = totals[row.Name];
            if (count == 1) row.Position = null;
            else
            {
                var position = seen[row.Name] = seen.GetValueOrDefault(row.Name) + 1;
                row.Position = $"{position} / {count}";
            }
        }
    }

    private static string FormatBytes(double value)
    {
        ReadOnlySpan<string> units = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];
        var size = Math.Max(value, 0);
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return $"{size:0.#} {units[unit]}";
    }

    private static string FormatRate(double value) => value < 0 ? "—" : $"{FormatBytes(value)}/s";
    private static string FormatUptime(long seconds) =>
        seconds < 0 || seconds > TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerSecond
            ? "—" : TimeSpan.FromTicks(seconds * TimeSpan.TicksPerSecond).ToString(@"d\.hh\:mm\:ss");
}

public sealed partial class RefreshOption(int milliseconds) : ObservableObject
{
    public int Milliseconds { get; } = milliseconds;
    [ObservableProperty] private string _label = string.Empty;
}

public sealed partial class HistoryOption(int samples) : ObservableObject
{
    public int Samples { get; } = samples;
    [ObservableProperty] private string _label = string.Empty;
}

public sealed class MetricRow(string name, string value) : ObservableObject
{
    public string Name { get; } = name;
    internal string SearchName { get; } = SearchText.FoldWidth(name);
    private string? _position;
    public string? Position
    {
        get => _position;
        internal set { if (SetProperty(ref _position, value)) OnPropertyChanged(nameof(AccessibleName)); }
    }
    public string AccessibleName => Position == null ? Name : $"{Name} · {Position}";
    private bool _matches = true;
    public bool Matches { get => _matches; internal set => SetProperty(ref _matches, value); }
    private string _value = value;
    public string Value { get => _value; internal set => SetProperty(ref _value, value); }
}

using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using RelaxKonOS.Protocol.SystemMonitor;
using RelaxKonOS.ServerModule.SystemPerformance.Contracts;

namespace RelaxKonOS.Server.SystemPerformance;

/// <summary>
/// 单例后台采样器。它是 CPU、磁盘和网络差分状态的唯一所有者，故订阅者和 HTTP 请求数量
/// 不会影响采样频率或速率计算。
/// </summary>
public sealed class PerformanceSampler(
    ISystemPerformanceSource source,
    PerformanceHistory history,
    PerformanceSubscriptionRegistry subscriptions,
    ISystemPerformanceWorkLeaseSource workLeases) : BackgroundService, IPerformanceSampler
{
    private readonly object _stateGate = new();
    private readonly SemaphoreSlim _subscriberSignal = new(0, 1);
    private RawPerformanceSample? _previous;
    private long _sequence;
    private DateTimeOffset? _lastSuccess;
    private string? _lastError;
    private long _collectionRevision = -1;
    private readonly SystemPerformanceRequestLifetime _requests = new(() => { });
    private readonly TaskCompletionSource _snapshotStopped = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public event Action<PerformanceRealtimeSnapshotDto>? SnapshotAvailable;

    public async ValueTask<PerformanceInfoDto> GetInfoAsync(CancellationToken cancellationToken = default)
    {
        using var request = _requests.Enter(cancellationToken);
        using var work = await workLeases.AcquireAsync(cancellationToken);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, work.Stopping);
        stopping.Token.ThrowIfCancellationRequested();
        var info = await source.GetInfoAsync(stopping.Token);
        stopping.Token.ThrowIfCancellationRequested();
        return info;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _requests.BeginStop();
        _snapshotStopped.TrySetResult();
        await Task.WhenAll(base.StopAsync(cancellationToken), _requests.StopAsync(cancellationToken));
    }

    public override void Dispose()
    {
        _requests.BeginStop();
        _snapshotStopped.TrySetResult();
        base.Dispose();
    }

    public async ValueTask<PerformanceRealtimeSnapshotDto?> GetLatestAsync(CancellationToken cancellationToken = default)
    {
        using var request = _requests.Enter(cancellationToken);
        using var work = await workLeases.AcquireAsync(cancellationToken);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, work.Stopping);
        ThrowIfReadStopping(stopping.Token);
        var latest = ReadLatest();
        ThrowIfReadStopping(stopping.Token);
        return latest;
    }

    public async ValueTask<IReadOnlyList<PerformanceRealtimeSnapshotDto>> GetHistoryAsync(int seconds, CancellationToken cancellationToken = default)
    {
        using var request = _requests.Enter(cancellationToken);
        using var work = await workLeases.AcquireAsync(cancellationToken);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, work.Stopping);
        ThrowIfReadStopping(stopping.Token);
        ReconcileCollectionState();
        var snapshots = history.GetRecent(seconds);
        ThrowIfReadStopping(stopping.Token);
        return snapshots;
    }

    private PerformanceRealtimeSnapshotDto? ReadLatest() { ReconcileCollectionState(); return history.Latest(); }

    private void ThrowIfReadStopping(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_snapshotStopped.Task.IsCompleted)
            throw new RelaxKonOS.Server.Residency.ModuleUnavailableException("module-host-stopping", 30, "Performance read admission is closed.");
    }

    /// <summary>
    /// 一次性读取：有有效快照就直接给；没有就为本请求申请一段有界 demand，等它产出第一份有效样本。
    /// 等待窗口结束后租约立即释放，空闲的服务器随即回到完全不采样。
    /// </summary>
    public async ValueTask<PerformanceRealtimeSnapshotDto?> ReadSnapshotAsync(TimeSpan wait, CancellationToken cancellationToken = default)
    {
        if (wait < TimeSpan.Zero || wait.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(wait));
        using var request = _requests.Enter(cancellationToken);
        using var work = await workLeases.AcquireAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, work.Stopping);
        void ThrowIfStopping()
        {
            timeout.Token.ThrowIfCancellationRequested();
            if (_snapshotStopped.Task.IsCompleted)
                throw new RelaxKonOS.Server.Residency.ModuleUnavailableException("module-host-stopping", 30, "Performance snapshot admission is closed.");
        }
        ThrowIfStopping();
        if (ReadLatest() is { } ready) { ThrowIfStopping(); return ready; }

        var published = new TaskCompletionSource<PerformanceRealtimeSnapshotDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnSnapshot(PerformanceRealtimeSnapshotDto snapshot) => published.TrySetResult(snapshot);
        SnapshotAvailable += OnSnapshot;
        try
        {
            using var demand = subscriptions.RequestCollection(wait);
            ThrowIfStopping();
            // Close the publication gap between the initial cache read and handler registration.
            if (ReadLatest() is { } available) { ThrowIfStopping(); return available; }
            // 第一份原始读只建立差分基线，所以有效样本要等下一个周期；窗口必须覆盖这一点，而不只是读本身。
            var expired = Task.Delay(wait, timeout.Token);
            var completed = await Task.WhenAny(published.Task, expired, _snapshotStopped.Task).ConfigureAwait(false);
            ThrowIfStopping();
            if (completed != published.Task)
            {
                var latest = ReadLatest();
                ThrowIfStopping();
                return latest;
            }
            return await published.Task.ConfigureAwait(false);
        }
        finally
        {
            SnapshotAvailable -= OnSnapshot;
            timeout.Cancel();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        subscriptions.CollectionNeededChanged += OnCollectionNeededChanged;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (!subscriptions.NeedsCollection)
                    await _subscriberSignal.WaitAsync(stoppingToken);
                if (!subscriptions.NeedsCollection) continue;

                // Rates are meaningful only relative to a sample taken in this collection period.
                lock (_stateGate) _previous = null;
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
                if (!await SampleOnceAsync(stoppingToken)) return;
                while (subscriptions.NeedsCollection && await timer.WaitForNextTickAsync(stoppingToken))
                    if (!await SampleOnceAsync(stoppingToken)) return;
            }
        }
        finally
        {
            subscriptions.CollectionNeededChanged -= OnCollectionNeededChanged;
            lock (_stateGate) { _previous = null; _lastSuccess = null; _lastError = null; history.Clear(); }
        }
    }

    private async Task<bool> SampleOnceAsync(CancellationToken cancellationToken)
    {
        var collection = subscriptions.CollectionState;
        if (!collection.Needed) return true;
        CancellationToken moduleStopping = default;
        try
        {
            using var work = await workLeases.AcquireAsync(cancellationToken);
            moduleStopping = work.Stopping;
            using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, moduleStopping);
            var current = await source.ReadAsync(stopping.Token);
            stopping.Token.ThrowIfCancellationRequested();
            PerformanceRealtimeSnapshotDto? snapshot = null;
            lock (_stateGate)
            {
                if (subscriptions.CollectionState != collection) return true;
                if (_collectionRevision != collection.Revision)
                { _previous = null; history.Clear(); _collectionRevision = collection.Revision; }
                var previous = _previous;
                _previous = current;
                _lastSuccess = current.Timestamp;
                _lastError = null;
                // 第一份原始读只建立当前需求代次的基线。
                if (previous is not null) { snapshot = BuildSnapshot(previous, current); history.Add(snapshot); }
            }
            if (snapshot is not null) Publish(snapshot, collection.Revision, stopping.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (moduleStopping.IsCancellationRequested) { return false; }
        catch (RelaxKonOS.Server.Residency.ModuleUnavailableException error) when (error.Code == "module-host-stopping") { return false; }
        catch
        {
            // 不向 API 暴露异常细节或宿主路径；下一周期继续尝试采集。
            lock (_stateGate) if (subscriptions.CollectionState == collection) _lastError = "Sampling is temporarily unavailable.";
        }
        return true;
    }

    private PerformanceRealtimeSnapshotDto BuildSnapshot(RawPerformanceSample previous, RawPerformanceSample current)
    {
        var elapsedSeconds = Math.Max(0.001, (current.MonotonicTimestamp - previous.MonotonicTimestamp) / (double)Stopwatch.Frequency);
        var cpu = CreateCpu(previous.Cpu, current.Cpu);
        var filesystems = current.Filesystems.Select(file =>
        {
            var used = Math.Max(0, file.TotalBytes - file.AvailableBytes);
            return new FilesystemUsageDto(file.Id, file.TotalBytes, used, file.AvailableBytes,
                file.TotalBytes > 0 ? Math.Round(used * 100d / file.TotalBytes, 1) : 0);
        }).ToArray();
        var disks = CreateDisks(previous.Disks, current.Disks, elapsedSeconds);
        var networks = CreateNetworks(previous.Networks, current.Networks, elapsedSeconds);
        var memory = new MemoryRealtimeMetricsDto(
            current.Memory.TotalBytes,
            Math.Max(0, current.Memory.TotalBytes - current.Memory.AvailableBytes),
            current.Memory.AvailableBytes,
            current.Memory.CachedBytes,
            current.Memory.BufferedBytes,
            current.Memory.SwapTotalBytes is null || current.Memory.SwapAvailableBytes is null
                ? null : Math.Max(0, current.Memory.SwapTotalBytes.Value - current.Memory.SwapAvailableBytes.Value),
            current.Memory.SwapTotalBytes);
        DateTimeOffset? lastSuccess;
        string? error;
        lock (_stateGate) { lastSuccess = _lastSuccess; error = _lastError; }
        return new PerformanceRealtimeSnapshotDto(
            Interlocked.Increment(ref _sequence), current.Timestamp, cpu, memory, filesystems, disks, networks,
            current.UptimeSeconds, new PerformanceHealthDto(false, lastSuccess, error));
    }

    private static CpuRealtimeMetricsDto CreateCpu(RawCpuTimes previous, RawCpuTimes current)
    {
        static double? Percent(long? before, long? after, long deltaTotal)
            => before is null || after is null || deltaTotal <= 0 ? null : Math.Clamp((after.Value - before.Value) * 100d / deltaTotal, 0, 100);
        var total = current.Total - previous.Total;
        var usage = total <= 0 ? 0 : Math.Clamp((1 - (current.Idle - previous.Idle) / (double)total) * 100, 0, 100);
        var perCpu = new List<double>(current.LogicalProcessors.Count);
        for (var i = 0; i < current.LogicalProcessors.Count; i++)
        {
            if (i >= previous.LogicalProcessors.Count) continue;
            var now = current.LogicalProcessors[i];
            var before = previous.LogicalProcessors[i];
            var processorTotal = now.Total - before.Total;
            if (processorTotal <= 0) continue;
            perCpu.Add(Math.Round(Math.Clamp((1 - (now.Idle - before.Idle) / (double)processorTotal) * 100, 0, 100), 1));
        }
        return new CpuRealtimeMetricsDto(Math.Round(usage, 1),
            Percent(previous.User, current.User, total), Percent(previous.System, current.System, total),
            Percent(previous.Idle, current.Idle, total), Percent(previous.Iowait, current.Iowait, total), perCpu,
            current.CurrentFrequencyMHz, current.ProcessCount, current.ThreadCount, current.HandleCount);
    }

    private static IReadOnlyList<DiskRealtimeMetricsDto> CreateDisks(
        IReadOnlyList<RawDiskCounters> previous, IReadOnlyList<RawDiskCounters> current, double elapsed)
    {
        var prior = previous.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var result = new List<DiskRealtimeMetricsDto>();
        foreach (var now in current)
        {
            if (!prior.TryGetValue(now.Id, out var before)) continue;
            var readSectors = Delta(now.ReadSectors, before.ReadSectors);
            var writeSectors = Delta(now.WriteSectors, before.WriteSectors);
            var activity = Math.Clamp(Delta(now.BusyMilliseconds, before.BusyMilliseconds) / (elapsed * 10d), 0, 100);
            double? queue = now.QueueMilliseconds is null || before.QueueMilliseconds is null ? null
                : Math.Max(0, Delta(now.QueueMilliseconds.Value, before.QueueMilliseconds.Value) / (elapsed * 1000d));
            var completed = Delta(now.ReadOperations, before.ReadOperations) + Delta(now.WriteOperations, before.WriteOperations);
            double? latency = now.ReadMilliseconds is null || before.ReadMilliseconds is null
                || now.WriteMilliseconds is null || before.WriteMilliseconds is null || completed <= 0
                ? null
                : Math.Max(0, (Delta(now.ReadMilliseconds.Value, before.ReadMilliseconds.Value)
                    + Delta(now.WriteMilliseconds.Value, before.WriteMilliseconds.Value)) / (double)completed);
            result.Add(new DiskRealtimeMetricsDto(now.Id,
                (long)(readSectors * (double)now.SectorSizeBytes / elapsed),
                (long)(writeSectors * (double)now.SectorSizeBytes / elapsed),
                Math.Round(Delta(now.ReadOperations, before.ReadOperations) / elapsed, 1),
                Math.Round(Delta(now.WriteOperations, before.WriteOperations) / elapsed, 1),
                Math.Round(activity, 1), queue is null ? null : Math.Round(queue.Value, 2), latency is null ? null : Math.Round(latency.Value, 2)));
        }
        return result;
    }

    private static IReadOnlyList<NetworkRealtimeMetricsDto> CreateNetworks(
        IReadOnlyList<RawNetworkCounters> previous, IReadOnlyList<RawNetworkCounters> current, double elapsed)
    {
        var prior = previous.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var result = new List<NetworkRealtimeMetricsDto>();
        foreach (var now in current)
        {
            if (!prior.TryGetValue(now.Id, out var before)) continue;
            result.Add(new NetworkRealtimeMetricsDto(now.Id, now.BytesReceived, now.BytesSent,
                (long)(Delta(now.BytesReceived, before.BytesReceived) / elapsed),
                (long)(Delta(now.BytesSent, before.BytesSent) / elapsed), now.ReceivePackets, now.SendPackets,
                now.ReceiveErrors, now.SendErrors, now.ReceiveDropped, now.SendDropped));
        }
        return result;
    }

    private static long Delta(long current, long previous) => current >= previous ? current - previous : 0;

    private void Publish(PerformanceRealtimeSnapshotDto snapshot, long revision, CancellationToken stopping)
    {
        var handlers = SnapshotAvailable;
        if (handlers is null) return;
        foreach (Action<PerformanceRealtimeSnapshotDto> handler in handlers.GetInvocationList())
        {
            if (stopping.IsCancellationRequested || subscriptions.CollectionState != (true, revision)) return;
            try { handler(snapshot); }
            catch { /* 订阅者不能影响采样循环。 */ }
        }
    }

    private void ReconcileCollectionState()
    {
        var collection = subscriptions.CollectionState;
        lock (_stateGate)
        {
            if (_collectionRevision >= collection.Revision) return;
            _previous = null; history.Clear(); _collectionRevision = collection.Revision;
        }
    }

    private void OnCollectionNeededChanged(bool needed)
    {
        ReconcileCollectionState();
        if (!subscriptions.NeedsCollection) return;
        try { _subscriberSignal.Release(); }
        catch (SemaphoreFullException) { }
    }
}

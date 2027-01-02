using System;
using System.Collections.Generic;
using System.Threading;

namespace RelaxKonOS.Server.SystemPerformance;

/// <summary>
/// 记录当前谁需要采样：已订阅的 PerformanceHub 连接，以及一次性 REST 读取申请的短期 demand 租约。
/// 两者都为空时采样器必须完全空闲（成本规则：没有消费者就没有 1 Hz 的 OS 读取）。
/// </summary>
public sealed class PerformanceSubscriptionRegistry
{
    private readonly object _gate = new();
    private sealed record Subscriber(Func<Task<bool>> Current, Action Close);
    private readonly Dictionary<string, Subscriber> _connections = new(StringComparer.Ordinal);
    private int _demands;
    private long _revision;

    internal (bool Needed, long Revision) CollectionState
    { get { lock (_gate) return (NeedsCollectionLocked(), _revision); } }

    /// <summary>是否仍有消费者需要样本：存在订阅连接，或存在未释放的 demand 租约。</summary>
    public bool NeedsCollection
    {
        get { lock (_gate) return NeedsCollectionLocked(); }
    }

    /// <summary>需求从无到有或从有到无时触发一次；参数为触发之后的状态。</summary>
    public event Action<bool>? CollectionNeededChanged;

    // Never hold the sampling lock across a workspace lookup. Recheck membership by reference
    // after all lookups so a replacement subscription cannot inherit an earlier authorization.
    internal async Task<IReadOnlyList<string>> RecipientsAsync(CancellationToken ct)
    {
        KeyValuePair<string, Subscriber>[] candidates;
        lock (_gate) candidates = _connections.ToArray();
        var approved = new List<KeyValuePair<string, Subscriber>>(candidates.Length);
        foreach (var entry in candidates)
        {
            ct.ThrowIfCancellationRequested();
            bool current;
            try { current = await entry.Value.Current(); }
            catch (Exception) when (!ct.IsCancellationRequested) { current = false; }
            if (current) approved.Add(entry);
            else
            {
                lock (_gate)
                {
                    if (!ReferenceEquals(_connections.GetValueOrDefault(entry.Key), entry.Value)) continue;
                }
                entry.Value.Close();
            }
        }
        lock (_gate)
            return approved.Where(pair => ReferenceEquals(_connections.GetValueOrDefault(pair.Key), pair.Value))
                .Select(pair => pair.Key).ToArray();
    }

    internal void Subscribe(string connectionId, Func<Task<bool>> current, Action close)
    {
        bool becameNeeded;
        lock (_gate)
        {
            var needed = NeedsCollectionLocked();
            becameNeeded = _connections.TryAdd(connectionId, new(current, close)) && !needed;
            if (becameNeeded) _revision++;
        }
        if (becameNeeded) CollectionNeededChanged?.Invoke(true);
    }

    public void Unsubscribe(string connectionId)
    {
        bool becameIdle;
        lock (_gate)
        {
            becameIdle = _connections.Remove(connectionId) && !NeedsCollectionLocked();
            if (becameIdle) _revision++;
        }
        if (becameIdle) CollectionNeededChanged?.Invoke(false);
    }

    /// <summary>
    /// 为一次一次性读取申请有界采样窗口。调用方应在拿到答案后立即释放；无论如何 <paramref name="window"/>
    /// 之后租约都会自动释放——一个卡住的请求不能把 1 Hz 采样永久钉在这台机器上。
    /// </summary>
    public IDisposable RequestCollection(TimeSpan window)
    {
        if (window < TimeSpan.Zero || window.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(window));
        bool becameNeeded;
        lock (_gate)
        {
            var needed = NeedsCollectionLocked();
            becameNeeded = ++_demands == 1 && !needed;
            if (becameNeeded) _revision++;
        }
        try
        {
            if (becameNeeded) CollectionNeededChanged?.Invoke(true);
            return new DemandLease(this, window);
        }
        catch { ReleaseDemand(); throw; }
    }

    private bool NeedsCollectionLocked() => _connections.Count != 0 || _demands != 0;

    private void ReleaseDemand()
    {
        bool becameIdle;
        lock (_gate)
        {
            if (_demands == 0) return;
            becameIdle = --_demands == 0 && !NeedsCollectionLocked();
            if (becameIdle) _revision++;
        }
        if (becameIdle) CollectionNeededChanged?.Invoke(false);
    }

    /// <summary>单次 demand。重复释放是安全的，也不会多减计数。</summary>
    private sealed class DemandLease : IDisposable
    {
        private readonly PerformanceSubscriptionRegistry _registry;
        private readonly Timer _expiry;
        private int _released;

        public DemandLease(PerformanceSubscriptionRegistry registry, TimeSpan window)
        {
            _registry = registry;
            // 计时器先建为不触发，回调才不会早于字段赋值运行。
            _expiry = new Timer(_ => Release(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _expiry.Change(window, Timeout.InfiniteTimeSpan);
        }

        public void Dispose() => Release();

        private void Release()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            _expiry.Dispose();
            _registry.ReleaseDemand();
        }
    }
}

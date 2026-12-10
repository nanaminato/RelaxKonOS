using System.Diagnostics;
using System.IO.Pipelines;
using System.Text.Json;
using RelaxKonOS.ServerModule.Proxy.Contracts;

namespace RelaxKonOS.Server.Proxy;

/// <summary>One reusable read generation for the connection parser and the overview executor.</summary>
internal sealed class ProxyConnectionExecutionGate
{
    internal const string OverviewEntryType = "RelaxKonOS.ServerModule.Proxy.ProxyOverviewExecutor";
    internal const string SnapshotReaderEntryType = "RelaxKonOS.ServerModule.Proxy.MihomoConnectionSnapshotReader";
    internal static ProxyConnectionExecutionGate Shared { get; } = new(TimeSpan.FromSeconds(30));
    internal const int MaximumOutstandingGenerations = 4;
    private const int MaximumRecordBytes = 256 * 1024;
    private const int MaximumSnapshotBytes = 32 * 1024 * 1024;
    private readonly object _gate = new();
    private readonly List<WeakReference> _generations = [];
    private readonly Timer _timer;
    private readonly TimeSpan _idleDelay;
    private readonly Func<string> _resolvePath;
    private Generation? _current;
    private int _active;
    private long _lastRelease;

    internal ProxyConnectionExecutionGate(TimeSpan idleDelay, Func<string>? resolvePath = null)
    {
        this._idleDelay = idleDelay;
        this._resolvePath = resolvePath ?? ProxyExecutionLoadContext.BundledAssemblyPath;
        if (ExecutionContext.IsFlowSuppressed()) _timer = CreateTimer();
        else
        {
            using var flow = ExecutionContext.SuppressFlow();
            _timer = CreateTimer();
        }
    }

    private Timer CreateTimer() => new(_ => ReleaseIdle(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

    internal WeakReference? CurrentCode
    {
        get { lock (_gate) return _current?.Code; }
    }

    internal OverviewCode AcquireOverview() => new(this, Acquire().Overview);

    internal async Task<int> ReadAsync(Stream stream, Action<ProxyConnectionSnapshotEntry>? project, CancellationToken ct) =>
        (await ReadSnapshotAsync(stream, project, statisticsOnly: false, ct)).Count;

    internal async Task<ProxyConnectionStatistics> ReadStatisticsAsync(Stream stream, CancellationToken ct) =>
        (await ReadSnapshotAsync(stream, null, statisticsOnly: true, ct)).Statistics;

    private async Task<(int Count, ProxyConnectionStatistics Statistics)> ReadSnapshotAsync(Stream stream,
        Action<ProxyConnectionSnapshotEntry>? project, bool statisticsOnly, CancellationToken ct)
    {
        Generation? generation = null;
        try
        {
            await using var ownedStream = stream;
            ct.ThrowIfCancellationRequested();
            generation = Acquire();
            var parser = CreateReader(generation.Reader, project, statisticsOnly);
            var pipe = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
            long consumed = 0;
            try
            {
                while (true)
                {
                    var read = await pipe.ReadAsync(ct);
                    var buffer = read.Buffer;
                    if (consumed + buffer.Length > MaximumSnapshotBytes) throw new JsonException();
                    var parsed = Parse(parser, buffer, read.IsCompleted, ct);
                    consumed += parsed;
                    if (buffer.Length - parsed > MaximumRecordBytes) throw new JsonException();
                    pipe.AdvanceTo(buffer.GetPosition(parsed), buffer.End);
                    if (read.IsCompleted) return (parser.Count, statisticsOnly ? parser.Statistics : default);
                }
            }
            finally { await pipe.CompleteAsync(); }
        }
        finally
        {
            if (generation is not null) Release();
        }
    }

    private void Release()
    {
        lock (_gate)
        {
            if (--_active != 0) return;
            _lastRelease = Stopwatch.GetTimestamp();
            _timer.Change(_idleDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private Generation Acquire()
    {
        lock (_gate)
        {
            if (_current is null)
            {
                _generations.RemoveAll(reference => !reference.IsAlive);
                if (_generations.Count >= MaximumOutstandingGenerations)
                    throw new InvalidDataException("Proxy connection parser code collection is pending.");
                var context = new ProxyExecutionLoadContext("connections");
                var code = new WeakReference(context);
                _generations.Add(code);
                try
                {
                    using var stream = File.OpenRead(_resolvePath());
                    var assembly = context.LoadFromStream(stream);
                    var reader = assembly.GetType(SnapshotReaderEntryType, throwOnError: true)!;
                    var overview = (IProxyOverviewExecutor)Activator.CreateInstance(
                        assembly.GetType(OverviewEntryType, throwOnError: true)!)!;
                    _current = new Generation(context, reader, overview, code);
                }
                catch (Exception)
                {
                    context.Unload();
                    throw new InvalidDataException("Proxy connection parser could not be loaded.");
                }
            }
            _active++;
            return _current;
        }
    }

    private void ReleaseIdle()
    {
        lock (_gate)
        {
            if (_active != 0 || _current is null) return;
            var remaining = _idleDelay - Stopwatch.GetElapsedTime(_lastRelease);
            if (remaining > TimeSpan.Zero)
            {
                _timer.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }
            // Preserve a usable generation when the GC has not reclaimed older code yet.
            // Releasing the last one at the limit would make low-traffic reads depend on GC.
            _generations.RemoveAll(reference => !reference.IsAlive);
            if (_generations.Count >= MaximumOutstandingGenerations)
            {
                _timer.Change(_idleDelay, Timeout.InfiniteTimeSpan);
                return;
            }
            var idle = _current;
            _current = null;
            idle.Context.Unload();
        }
    }

    private static IProxyConnectionSnapshotReader CreateReader(Type type, Action<ProxyConnectionSnapshotEntry>? project, bool statisticsOnly)
    {
        try { return (IProxyConnectionSnapshotReader)Activator.CreateInstance(type, [project, statisticsOnly])!; }
        catch (Exception) { throw new InvalidDataException("Proxy connection parser could not be created."); }
    }

    private static long Parse(IProxyConnectionSnapshotReader reader, System.Buffers.ReadOnlySequence<byte> buffer, bool final, CancellationToken ct)
    {
        try { return reader.Parse(buffer, final, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (Exception) { throw new JsonException("Invalid Proxy connection snapshot."); }
    }

    internal sealed class OverviewCode(ProxyConnectionExecutionGate gate, IProxyOverviewExecutor executor) : IDisposable
    {
        private IProxyOverviewExecutor? _execution = executor;

        internal async Task<ProxyOverviewReadout> ReadAsync(ProxyOverviewReads reads, CancellationToken ct)
        {
            var reader = _execution ?? throw new ObjectDisposedException(nameof(OverviewCode));
            try { return await reader.ReadAsync(reads, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
            catch (Exception) { throw new InvalidOperationException("Proxy overview observation failed."); }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _execution, null) is not null) gate.Release();
        }
    }

    private sealed record Generation(ProxyExecutionLoadContext Context, Type Reader, IProxyOverviewExecutor Overview, WeakReference Code);
}

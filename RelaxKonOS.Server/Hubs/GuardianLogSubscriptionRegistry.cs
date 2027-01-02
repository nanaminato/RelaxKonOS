using System.Security.Claims;
using RelaxKonOS.Protocol.ProcessGuardian;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Hubs;

/// <summary>Bind the initial read and every subsequent delivery to the same live observation.</summary>
public sealed class GuardianLogSubscriptionRegistry(IServiceScopeFactory scopes)
{
    private sealed class Viewer(ClaimsPrincipal principal, ObservationScope scope, CancellationToken aborted, string fingerprint)
    {
        internal ClaimsPrincipal Principal { get; } = principal;
        internal ObservationScope Scope { get; } = scope;
        internal CancellationToken Aborted { get; } = aborted;
        internal string Fingerprint { get; set; } = fingerprint;
    }

    private readonly Dictionary<string, Dictionary<string, Viewer>> viewers = new(StringComparer.Ordinal);
    private readonly object gate = new();

    private async Task<ObservationScope?> CaptureAsync(ClaimsPrincipal principal, CancellationToken aborted)
    {
        if (aborted.IsCancellationRequested) return null;
        await using var services = scopes.CreateAsyncScope();
        var factory = services.ServiceProvider.GetRequiredService<ObservationScopeFactory>();
        try { return await factory.CreateAsync(principal, ObservationPolicy.Guardian, aborted); }
        catch (OperationCanceledException) when (aborted.IsCancellationRequested) { return null; }
    }

    internal async Task<IReadOnlyList<GuardianLogEntryDto>?> SubscribeAsync(string connectionId, string workloadId,
        Func<ClaimsPrincipal?> current, CancellationToken aborted, Func<Task<IReadOnlyList<GuardianLogEntryDto>>> read)
    {
        if (current() is not { } principal || await CaptureAsync(principal, aborted) is not { } scope ||
            aborted.IsCancellationRequested || !ReferenceEquals(current(), principal)) return null;
        var logs = await read();
        var digest = GuardianLogBroadcastService.CreateFingerprint(logs);
        if (await CaptureAsync(principal, aborted) != scope || !ReferenceEquals(current(), principal)) return null;
        lock (gate)
        {
            if (aborted.IsCancellationRequested) return null;
            if (!viewers.TryGetValue(workloadId, out var subscribers))
                viewers.Add(workloadId, subscribers = new(StringComparer.Ordinal));
            subscribers[connectionId] = new(principal, scope, aborted, digest);
        }
        return logs;
    }

    public void Unsubscribe(string connectionId, string workloadId)
    {
        lock (gate)
        {
            if (!viewers.TryGetValue(workloadId, out var subscribers)) return;
            subscribers.Remove(connectionId);
            if (subscribers.Count == 0) viewers.Remove(workloadId);
        }
    }

    public void RemoveConnection(string connectionId)
    {
        lock (gate)
        {
            foreach (var pair in viewers.ToArray())
                if (pair.Value.Remove(connectionId) && pair.Value.Count == 0) viewers.Remove(pair.Key);
        }
    }

    // The single polling worker captures subscription identities before IPC. A reconnect
    // (even under the same connection ID) must not receive an older in-flight snapshot.
    internal async Task PollAsync(string workloadId, Func<Task<IReadOnlyList<GuardianLogEntryDto>>> read,
        Func<string, IReadOnlyList<GuardianLogEntryDto>, Task> send, Func<string, Task> ended, CancellationToken stopping)
    {
        KeyValuePair<string, Viewer>[] candidates;
        lock (gate)
        {
            if (!viewers.TryGetValue(workloadId, out var subscribers)) return;
            candidates = subscribers.ToArray();
        }

        async Task<bool> Current(string id, Viewer viewer)
        {
            stopping.ThrowIfCancellationRequested();
            var allowed = await CaptureAsync(viewer.Principal, viewer.Aborted) == viewer.Scope;
            lock (gate)
            {
                if (!viewers.TryGetValue(workloadId, out var subscribers) ||
                    !ReferenceEquals(subscribers.GetValueOrDefault(id), viewer)) return false;
                if (allowed && !viewer.Aborted.IsCancellationRequested) return true;
                subscribers.Remove(id);
                if (subscribers.Count == 0) viewers.Remove(workloadId);
            }
            if (!viewer.Aborted.IsCancellationRequested)
            {
                try { await ended(id); }
                catch (Exception e) when (!stopping.IsCancellationRequested &&
                    e is IOException or OperationCanceledException or ObjectDisposedException) { }
            }
            return false;
        }

        // Revoke idle readers even when the Agent is unavailable or output is unchanged.
        var active = new List<KeyValuePair<string, Viewer>>();
        foreach (var entry in candidates)
            if (await Current(entry.Key, entry.Value)) active.Add(entry);
        if (active.Count == 0) return;
        stopping.ThrowIfCancellationRequested();
        var logs = await read();
        var digest = GuardianLogBroadcastService.CreateFingerprint(logs);
        await Task.WhenAll(active.Select(async entry =>
        {
            var target = entry.Value;
            if (!await Current(entry.Key, target) || target.Fingerprint == digest) return;
            try
            {
                await send(entry.Key, logs);
                target.Fingerprint = digest;
            }
            catch (Exception e) when (!stopping.IsCancellationRequested &&
                e is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // Retry only this viewer. A replacement starts with its own initial snapshot.
            }
        }));
    }

    public IReadOnlyList<string> WorkloadIds
    {
        get { lock (gate) return viewers.Keys.ToArray(); }
    }
}

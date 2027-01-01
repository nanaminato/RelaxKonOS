using System.Security.Claims;
using RelaxKonOS.Server.Identity;

namespace RelaxKonOS.Server.Hubs;

/// <summary>Validate each viewer before polling and again before delivering logs.</summary>
public sealed class GuardianLogSubscriptionRegistry(SessionValidityService validity)
{
    private readonly Dictionary<string, Dictionary<string, ClaimsPrincipal>> viewers = new(StringComparer.Ordinal);
    private readonly object gate = new();

    internal bool CanObserve(ClaimsPrincipal viewer) => validity.HasWorkspaceAccess(viewer, false);

    public bool Subscribe(string connectionId, string workloadId, ClaimsPrincipal principal)
    {
        if (!CanObserve(principal)) return false;
        lock (gate)
        {
            if (!viewers.TryGetValue(workloadId, out var subscribers))
                viewers.Add(workloadId, subscribers = new(StringComparer.Ordinal));
            subscribers[connectionId] = principal;
            return true;
        }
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

    internal IReadOnlyList<string> Recipients(string workloadId)
    {
        KeyValuePair<string, ClaimsPrincipal>[] candidates;
        lock (gate)
        {
            if (!viewers.TryGetValue(workloadId, out var subscribers)) return [];
            candidates = subscribers.ToArray();
        }
        // Never hold the subscription lock across repository calls.
        var active = new List<string>();
        foreach (var (id, principal) in candidates)
        {
            var allowed = CanObserve(principal);
            lock (gate)
            {
                if (!viewers.TryGetValue(workloadId, out var subscribers) ||
                    !ReferenceEquals(subscribers.GetValueOrDefault(id), principal)) continue;
                if (allowed) active.Add(id);
                else
                {
                    subscribers.Remove(id);
                    if (subscribers.Count == 0) viewers.Remove(workloadId);
                }
            }
        }
        return active;
    }

    internal bool CanPoll(string workloadId) => Recipients(workloadId).Count != 0;

    public IReadOnlyList<string> WorkloadIds
    {
        get { lock (gate) return viewers.Keys.ToArray(); }
    }
}

using System.Collections.Concurrent;
using System.Security.Claims;
using RelaxKonOS.Server.Endpoints;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using RelaxKonOS.Protocol.EventAlerts;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Server.EventAlerts;

namespace RelaxKonOS.Server.Hubs;

/// <summary>Authenticated invalidation channel. It intentionally carries no event evidence.</summary>
[Authorize(Policy = EventAlertEndpoints.ReadPolicy)]
public sealed class EventAlertsHub(EventAlertSubscriptions subscriptions) : Hub<IEventAlertsHubClient>
{
    public async Task Subscribe()
    {
        if (Context.User is not { } user ||
            !await subscriptions.SubscribeAsync(Context.ConnectionId, user, Context.ConnectionAborted))
            throw new HubException("Access denied.");
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        subscriptions.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

/// <summary>Group membership alone outlives workspace revocation. Check each live login at dispatch.</summary>
public sealed class EventAlertSubscriptions(IServiceScopeFactory scopes)
{
    private sealed class Viewer(ClaimsPrincipal principal, CancellationToken aborted)
    {
        internal ClaimsPrincipal Principal { get; } = principal;
        internal CancellationToken Aborted { get; } = aborted;
    }
    private readonly ConcurrentDictionary<string, Viewer> viewers = new(StringComparer.Ordinal);

    internal async Task<bool> SubscribeAsync(string connectionId, ClaimsPrincipal principal, CancellationToken aborted)
    {
        var viewer = new Viewer(principal, aborted);
        if (!await CanReadAsync(viewer)) return false;
        viewers[connectionId] = viewer;
        if (!aborted.IsCancellationRequested) return true;
        viewers.TryRemove(new(connectionId, viewer));
        return false;
    }

    internal void Remove(string connectionId) => viewers.TryRemove(connectionId, out _);

    private async Task<bool> CanReadAsync(Viewer viewer)
    {
        if (viewer.Aborted.IsCancellationRequested) return false;
        using var scope = scopes.CreateScope();
        var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        return (await authorization.AuthorizeAsync(viewer.Principal, null, EventAlertEndpoints.ReadPolicy)).Succeeded;
    }

    internal Task DispatchAsync(Func<string, Task> send) =>
        Task.WhenAll(viewers.ToArray().Select(entry => DeliverAsync(entry, send)));

    private async Task DeliverAsync(KeyValuePair<string, Viewer> entry, Func<string, Task> send)
    {
        if (!await CanReadAsync(entry.Value) || entry.Value.Aborted.IsCancellationRequested)
        {
            viewers.TryRemove(entry);
            return;
        }
        if (!viewers.TryGetValue(entry.Key, out var current) || !ReferenceEquals(current, entry.Value)) return;
        // A disconnected viewer must not turn a committed write into a failed HTTP response.
        try { await send(entry.Key); }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException)
        {
            viewers.TryRemove(entry);
        }
    }
}

/// <summary>Bridges committed store changes to the hub after the SQLite transaction commits.</summary>
public sealed class EventAlertNotificationHub(EventAlertStore store, EventAlertSubscriptions subscriptions,
    IHubContext<EventAlertsHub, IEventAlertsHubClient> hub)
{
    public Task BroadcastAsync(AlertChangedDto change) =>
        subscriptions.DispatchAsync(id => hub.Clients.Client(id).OnAlertChanged(change));

    public void Attach() => store.AlertChanged += BroadcastAsync;
}

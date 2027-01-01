using System.Collections.Concurrent;
using System.Security.Claims;
using RelaxKonOS.Server.Observations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;

namespace RelaxKonOS.Server.ApplicationDeployments;

/// <summary>Bounded, sanitized tails. Producers never wait for a browser or a network write.</summary>
internal sealed class ApplicationDeploymentLiveLogs
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Tail> _tails = [];
    internal const int MaximumLines = 300;

    public void Append(Guid id, string message, DeploymentStage? stage = null)
    {
        var clean = ApplicationDeploymentLogSanitizer.Sanitize(message);
        if (clean.Length == 0 && stage is null) return;
        lock (_gate)
        {
            if (!_tails.TryGetValue(id, out var tail))
            {
                // At most four operations normally run concurrently; retain recent finished tails.
                foreach (var stale in _tails.Where(x => x.Value.Completed).OrderBy(x => x.Value.Updated)
                             .Take(Math.Max(0, _tails.Count - 63)).Select(x => x.Key).ToArray())
                    _tails.Remove(stale);
                _tails[id] = tail = new Tail();
            }
            tail.Lines.Enqueue(new DeploymentLiveLogLine(DateTimeOffset.UtcNow, clean, stage));
            tail.Version++;
            tail.Updated = DateTimeOffset.UtcNow;
            if (tail.Lines.Count > MaximumLines) { tail.Lines.Dequeue(); tail.Truncated = true; }
        }
    }

    public void Complete(Guid id)
    {
        lock (_gate) if (_tails.TryGetValue(id, out var tail)) tail.Completed = true;
    }

    public DeploymentLiveLogSnapshot Snapshot(Guid id)
    {
        lock (_gate) return _tails.TryGetValue(id, out var tail)
            ? new DeploymentLiveLogSnapshot(id, tail.Version, tail.Lines.ToArray(), tail.Truncated)
            : new DeploymentLiveLogSnapshot(id, 0, [], false);
    }

    private sealed class Tail
    {
        public Queue<DeploymentLiveLogLine> Lines { get; } = new();
        public long Version;
        public bool Truncated;
        public bool Completed;
        public DateTimeOffset Updated = DateTimeOffset.UtcNow;
    }
}

internal sealed class ApplicationDeploymentLogSubscriptions
{
    internal sealed class Subscription(Guid operation, ClaimsPrincipal viewer, ObservationScope scope)
    {
        internal Guid Operation { get; } = operation;
        internal ClaimsPrincipal Viewer { get; } = viewer;
        internal ObservationScope Scope { get; } = scope;
        internal bool AccessEnded { get; set; }
        internal long Delivered { get; set; } = -1;
    }

    internal ConcurrentDictionary<string, Subscription> Connections { get; } = new();

    internal async Task DeliverAsync(string connection, Subscription subscription, ObservationScope? scope,
        ApplicationDeploymentLiveLogs logs, IApplicationDeploymentLogsClient client, CancellationToken token)
    {
        if (!Connections.TryGetValue(connection, out var registered) || registered != subscription) return;
        var id = subscription.Operation;
        if (subscription.AccessEnded || scope != subscription.Scope)
        {
            // After a failed send only the withdrawal can be retried, even if the grant returns.
            subscription.AccessEnded = true;
            await client.OnDeploymentLogAccessEnded(id).WaitAsync(TimeSpan.FromSeconds(2), token);
            Connections.TryRemove(new KeyValuePair<string, Subscription>(connection, subscription));
            return;
        }
        var snapshot = logs.Snapshot(id);
        if (subscription.Delivered == snapshot.Version ||
            !Connections.TryGetValue(connection, out var current) || current != subscription) return;
        await client.OnDeploymentLogs(snapshot).WaitAsync(TimeSpan.FromSeconds(2), token);
        subscription.Delivered = snapshot.Version;
    }
}

[Authorize(Policy = ApplicationDeploymentEndpoints.ReadPolicy)]
internal sealed class ApplicationDeploymentLogsHub(ApplicationDeploymentOperationStore operations,
    ApplicationDeploymentLiveLogs logs, ApplicationDeploymentLogSubscriptions subscriptions, IServerModeResolver mode,
    ObservationScopeFactory scopes)
    : Hub<IApplicationDeploymentLogsClient>
{
    public async Task<DeploymentLiveLogSnapshot> Subscribe(Guid operationId)
    {
        if (!mode.Supports(ServerHostFeature.ApplicationDeployments)) throw new HubException("privileged-feature-unavailable");
        var viewer = Context.User?.Clone() ?? throw new HubException("Workspace session expired.");
        var scope = await scopes.CreateAsync(viewer, ObservationPolicy.Deployment, Context.ConnectionAborted);
        if (scope == null) throw new HubException("Workspace session expired.");
        // Same read permission and operation visibility as the REST diagnostics endpoint.
        if (operations.Get(operationId) is null)
            throw new HubException(ApplicationDeploymentProblemCodes.OperationNotFound);
        var snapshot = logs.Snapshot(operationId);
        if (await scopes.CreateAsync(viewer, ObservationPolicy.Deployment, Context.ConnectionAborted) != scope)
            throw new HubException("Workspace session expired.");
        subscriptions.Connections[Context.ConnectionId] = new(operationId, viewer, scope) { Delivered = snapshot.Version };
        return snapshot;
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        subscriptions.Connections.TryRemove(Context.ConnectionId, out _);
        return base.OnDisconnectedAsync(exception);
    }
}

/// <summary>Coalesces noisy Docker output and sends only changed tails, at most twice per second.</summary>
internal sealed class ApplicationDeploymentLogBroadcastService(ApplicationDeploymentLiveLogs logs,
    ApplicationDeploymentLogSubscriptions subscriptions,
    IHubContext<ApplicationDeploymentLogsHub, IApplicationDeploymentLogsClient> hub,
    IServiceScopeFactory services, ILogger<ApplicationDeploymentLogBroadcastService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var (connection, subscription) in subscriptions.Connections.ToArray())
            {
                var id = subscription.Operation;
                try
                {
                    await using var lifetime = services.CreateAsyncScope();
                    var scopes = lifetime.ServiceProvider.GetRequiredService<ObservationScopeFactory>();
                    var scope = subscription.AccessEnded ? null :
                        await scopes.CreateAsync(subscription.Viewer, ObservationPolicy.Deployment, stoppingToken);
                    await subscriptions.DeliverAsync(connection, subscription, scope, logs, hub.Clients.Client(connection), stoppingToken);
                }
                catch (Exception) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogDebug("Deployment log delivery deferred. OperationId={OperationId}", id);
                }
            }
        }
    }
}

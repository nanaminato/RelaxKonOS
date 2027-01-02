using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.EventAlerts;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.Observability;
using RelaxKonOS.Protocol.Workspace;

internal static class EventAlertsCapabilityChecks
{
    public static async Task RunAsync(ShellSettings settings, ISystemLanguage language)
    {
        var auth = WorkspaceRecoveryChecks.Login();
        var session = (WorkspaceLoginFixture)(object)auth;
        session.Role = DeviceRole.Observer;
        var permission = new Permission();
        using var transport = new AlertTransport();
        using var http = new HttpClient(transport);
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "event-alert-memory.json"));
        var client = new RemoteEventAlertClient(http, auth);
        var factory = new ExternalAppContextFactory(permission, null!, language, settings, null!, auth,
            null!, null!, null!, new ExplorerClient(http, auth, memory), new SshDesktopSession(null!, settings), null!, null!, null!,
            null!, null!, memory, null!, client, null!, null!);
        var manifest = new ApplicationManifest(new AppId("relaxkonos.event-alerts"), "Event & Alert Center",
            "1.0.0", RequestedPermissions: [AppPermissions.ServerEventAlertsRead]);
        var capability = factory.Create(manifest).ServerAlerts;

        Check(await capability.ReadAsync() is { Status: AppCapabilityResult.PermissionDenied, Snapshot: null }
            && transport.Routes.Count == 0, "An ungranted app must never send an alert request.");
        permission.Granted = true;
        var result = await capability.ReadAsync();
        Check(result is { Status: AppCapabilityResult.Succeeded, Snapshot: { OpenCount: 1, CriticalCount: 1,
            Alerts: [{ Severity: "Critical", Type: "docker", ProblemCode: "docker-unavailable", Status: "Open", OccurrenceCount: 2,
                AlertId: var id, LastOccurredAt: var occurred }] } }
            && id == transport.AlertId && occurred == transport.LastOccurredAt
            && transport.Routes.SequenceEqual([EventAlertApiRoutes.Alerts]),
            "The SDK must expose the authenticated summary and first alert page.");

        transport.Routes.Clear();
        transport.BeforeResponse = _ => permission.Revision++;
        Check(await capability.ReadAsync() is { Status: AppCapabilityResult.PermissionDenied, Snapshot: null },
            "Regranting permission must not publish an old response.");
        transport.Routes.Clear();
        transport.BeforeResponse = _ => permission.Granted = false;
        Check(await capability.ReadAsync() is { Status: AppCapabilityResult.PermissionDenied, Snapshot: null }
            && transport.Routes.SequenceEqual([EventAlertApiRoutes.Alerts]),
            "Revocation during the snapshot request must discard counts and alerts together.");

        transport.Routes.Clear();
        permission.Granted = true;
        transport.BeforeResponse = route =>
        {
            if (route == EventAlertApiRoutes.Alerts) session.ServiceId = "http://replacement.invalid";
        };
        Check(await capability.ReadAsync() is { Status: AppCapabilityResult.Unavailable, Snapshot: null }
            && transport.Routes.SequenceEqual([EventAlertApiRoutes.Alerts]),
            "Switching connections during the list request must discard the old response.");
        transport.Routes.Clear();
        Check(await capability.ReadAsync() is { Status: AppCapabilityResult.Unavailable, Snapshot: null }
            && transport.Routes.Count == 0, "A stale window must not send requests to the new server.");
        session.ServiceId = "http://fixture.invalid";
        transport.BeforeResponse = null;
        var timeline = factory.Create(manifest with
        {
            RequestedPermissions = [AppPermissions.ServerEventAlertsRead, AppPermissions.ServerLogsTimelineRead]
        }).ServerAlerts;
        var now = DateTimeOffset.UtcNow;
        var query = new LogsTimelineQuery([new(LogsTimelineSource.Guardian, "workload")], now.AddHours(-1), now);
        Check((await timeline.QueryTimelineAsync(query)).Status == AppCapabilityResult.PermissionDenied
            && transport.Routes.Count == 0, "Alert access does not automatically grant timeline access.");
        permission.TimelineGranted = true;
        Check(await timeline.QueryTimelineAsync(query) is { Status: AppCapabilityResult.Succeeded, Page: not null }
            && transport.Routes.SequenceEqual([LogsTimelineRoutes.Query]), "Timeline uses its authenticated query route.");
        transport.BeforeResponse = _ => permission.Revision++;
        Check(await timeline.QueryTimelineAsync(query) is { Status: AppCapabilityResult.PermissionDenied, Page: null },
            "Regranting timeline permission must not publish an old response.");
        transport.BeforeResponse = _ => permission.TimelineGranted = false;
        Check(await timeline.QueryTimelineAsync(query) is { Status: AppCapabilityResult.PermissionDenied, Page: null },
            "Revoking timeline permission discards an in-flight response.");
        var fullId = new string('a', 64);
        Check(RelaxKonOsActivationUris.TryReadLogsTimeline(
                RelaxKonOsActivationUris.LogsTimeline(LogsTimelineSource.DockerContainer, fullId), out var container)
            && container?.ResourceId == fullId &&
            !RelaxKonOsActivationUris.TryReadLogsTimeline(
                RelaxKonOsActivationUris.LogsTimeline(LogsTimelineSource.DockerContainer, "short"), out _),
            "Docker timeline activation accepts only full container IDs.");
        var route = RelaxKonOsActivationUris.LogsTimeline(LogsTimelineSource.Guardian, "workload");
        Check(RelaxKonOsActivationUris.TryReadLogsTimeline(route, out var target)
            && target == query.Targets[0]
            && !RelaxKonOsActivationUris.TryReadLogsTimeline(new Uri("relaxkonos://event-alerts/timeline?Guardian=..%2Fpath"), out _),
            "Timeline activation preserves the selected source and rejects filesystem paths.");
        Console.WriteLine("Event Alerts SDK authentication, grant, revocation and connection switch passed.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Permission : IAppPermissionManager
    {
        public bool Granted { get; set; }
        public bool TimelineGranted { get; set; }
        public bool IsGranted(AppId id, string permission) =>
            id.Value == "relaxkonos.event-alerts" && (permission == AppPermissions.ServerEventAlertsRead && Granted
                || permission == AppPermissions.ServerLogsTimelineRead && TimelineGranted);
        public long Revision;
        public long GetRevision(AppId id, string permission) => Revision;
        public AppPermissionStatus GetUserDecision(AppId id, string permission) => AppPermissionStatus.Undecided;
        public AppPermissionStatus GetStatus(AppId id, string permission) =>
            IsGranted(id, permission) ? AppPermissionStatus.Granted : AppPermissionStatus.Denied;
        public void SetStatus(AppId id, string permission, AppPermissionStatus status) => throw new NotSupportedException();
        public void SetGranted(AppId id, string permission, bool granted) => throw new NotSupportedException();
        public void Clear(AppId id) => throw new NotSupportedException();
    }

    internal sealed class OfflineAlerts(IRemoteEventAlertClient client) : IRemoteEventAlertClient
    {
        public Task WatchAsync(Func<bool> current, Action invalidate, CancellationToken ct) => Task.Delay(Timeout.Infinite, ct);
        public Task<EventAlertPageDto<OperationalAlertDto>> ListAlertsAsync(UsageMemoryScope connection, CancellationToken ct) =>
            client.ListAlertsAsync(connection, ct);
        public Task<LogsTimelinePage> QueryTimelineAsync(UsageMemoryScope connection, LogsTimelineQuery query, CancellationToken ct) =>
            client.QueryTimelineAsync(connection, query, ct);
    }

    internal sealed class AlertTransport : HttpMessageHandler
    {
        public Guid AlertId { get; } = Guid.NewGuid();
        public DateTimeOffset LastOccurredAt { get; set; } = DateTimeOffset.UtcNow.AddMinutes(-3);
        public List<string> Routes { get; } = [];
        public Action<string>? BeforeResponse { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var method = uri.AbsolutePath == LogsTimelineRoutes.Query ? HttpMethod.Post : HttpMethod.Get;
            Check(request.Method == method && uri.Host == "fixture.invalid"
                && request.Headers.Authorization is { Scheme: "Bearer", Parameter: "fixture-token" },
                "The transport must use the original authenticated server and read-only routes.");
            Routes.Add(uri.AbsolutePath);
            BeforeResponse?.Invoke(uri.AbsolutePath);
            var timestamp = DateTimeOffset.UtcNow;
            var content = uri.AbsolutePath switch
            {
                LogsTimelineRoutes.Query => JsonContent.Create(new LogsTimelinePage([], [], null),
                    options: RelaxKonOsJsonOptions.Default),
                EventAlertApiRoutes.Alerts => JsonContent.Create(new EventAlertPageDto<OperationalAlertDto>(
                    new(1, 0, 1, EventAlertSeverity.Critical, timestamp),
                    [new(1, AlertId, "docker", EventAlertSeverity.Critical, OperationalAlertStatus.Open, timestamp.AddHours(-1), LastOccurredAt,
                        2, Guid.NewGuid(), "docker-unavailable", null, null, null, new(RemediationTargetKind.None))], null),
                    options: RelaxKonOsJsonOptions.Default),
                _ => throw new NotSupportedException(uri.AbsolutePath),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}

public class EventAlertsAuthFixture : NotepadAuthFixture
{
    internal RelaxKonOS.Protocol.Workspace.WorkspaceDto? Workspace { get; set; }
    internal string ServiceId { get; set; } = "http://fixture.invalid";
    internal AuthSessionState State { get; set; } = AuthSessionState.Authenticated;
    internal ServerDescriptorDto? Server { get; set; }
    internal DeviceDto? Device { get; set; }
    internal Guid? UserId { get; set; }
    private EventHandler<AuthSessionStateChangedEventArgs>? _changed;

    internal void NotifyStateChanged() => _changed?.Invoke(this, new AuthSessionStateChangedEventArgs(State));

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method?.Name)
        {
            case "add_StateChanged": _changed += (EventHandler<AuthSessionStateChangedEventArgs>)args![0]!; return null;
            case "remove_StateChanged": _changed -= (EventHandler<AuthSessionStateChangedEventArgs>)args![0]!; return null;
            case "get_ServiceId" or "get_EffectiveBaseUrl": return ServiceId;
            case "get_State": return State;
            case "get_CurrentWorkspace" when Workspace is not null: return Workspace;
            case "get_CurrentUser": return UserId is { } id ? User with { Id = id } : User;
            case "get_CurrentServer": return Server;
            case "get_CurrentDevice": return Device;
            default: return base.Invoke(method, args);
        }
    }

    private static UserDto User { get; } = new(Guid.NewGuid(), "fixture", HostPlatformKind.Windows, "fixture", DateTimeOffset.UtcNow, null);
}

using RelaxKonOS.ServerModule.Abstractions;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Protocol.Observability;
using RelaxKonOS.Protocol.ProcessGuardian;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.UserExecution;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Observability;
using RelaxKonOS.Server.ProcessGuardian;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;

internal static class LogsTimelineChecks
{
    private static readonly string ContainerId = new('a', 64);
    private static readonly DateTimeOffset Center = new(2026, 11, 4, 9, 0, 0, TimeSpan.Zero);

    internal sealed record Handoff(IProcessGuardianService Service, string Workload, GuardianLogEntryDto First,
        DateTimeOffset After);

    internal static async Task RunAsync(Handoff? live = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("timeline-fixture")
            .AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("timeline-fixture", _ => { });
        var users = new InMemoryUserRepository();
        var sessions = new InMemorySessionRepository();
        var workspaces = new InMemoryWorkspaceRepository();
        var user = users.Add(new() { Id = Guid.NewGuid(), SecurityVersion = 1 });
        var login = sessions.Add(new() { Id = Guid.NewGuid(), UserId = user.Id, WorkspaceId = Guid.NewGuid(),
            DeviceId = Guid.NewGuid(), AuthenticationMethod = "system", Status = SessionStatus.Active,
            AuthenticatedAt = DateTimeOffset.UtcNow.AddMinutes(-1) });
        var workspace = workspaces.Add(new() { Id = login.WorkspaceId, UserId = user.Id,
            ControllerDeviceId = login.DeviceId, ControllerGrantedAt = login.AuthenticatedAt,
            ControllerLeaseExpiresAt = DateTimeOffset.UtcNow.AddHours(1) });
        builder.Services.AddSingleton<IUserRepository>(users);
        builder.Services.AddSingleton<ISessionRepository>(sessions);
        builder.Services.AddSingleton<IWorkspaceRepository>(workspaces);
        builder.Services.AddSingleton<IUserExecutionContextResolver>(new EditorHttpChecks.CurrentUser(user.Id));
        builder.Services.AddSingleton<SessionValidityService>();
        builder.Services.AddScoped<ObservationScopeFactory>();
        builder.Services.AddSingleton(new Claim[] { new("sub", user.Id.ToString()), new("amr", "system"),
            new("sid", login.Id.ToString()), new("device_id", login.DeviceId.ToString()),
            new("workspace_id", workspace.Id.ToString()), new("security_version", "1"), new("auth_time", "1") });
        SessionValidityService? validity = null;
        builder.Services.AddAuthorization(options => AuthenticationServiceRegistration.AddWorkspacePolicies(options,
            (principal, control) => validity!.HasWorkspaceAccess(principal, control)));
        builder.Services.AddSingleton(RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.DockerId }));
        builder.Services.AddSingleton<IServerModeResolver, UploadSessionChecks.SystemMode>();
        builder.Services.AddSingleton<IObservabilitySanitizer>(new ObservabilitySanitizer(new ObservabilityOptions()));
        var leases = new Leases();
        builder.Services.AddSingleton<IResidentModuleWorkLeaseSource>(leases);
        var docker = DispatchProxy.Create<IDockerEngineService, Source>();
        var guardian = live?.Service ?? DispatchProxy.Create<IProcessGuardianService, Source>();
        var generation = Guid.NewGuid();
        var probes = 0;
        builder.Services.AddSingleton(new DockerEndpointReader((scope, status, ct) =>
        {
            probes++;
            return Task.FromResult<DockerReadGrant?>(new(scope, generation, "fixture", "engine"));
        }, endpoint => endpoint == "fixture" ? docker : throw new InvalidOperationException()));
        builder.Services.AddSingleton(guardian);
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            foreach (var converter in RelaxKonOsJsonOptions.Default.Converters) options.SerializerOptions.Converters.Add(converter);
        });
        await using var app = builder.Build();
        validity = app.Services.GetRequiredService<SessionValidityService>();
        app.MapLogsTimelineEndpoints();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
        LogsTimelineTarget[] targets =
        [
            new(LogsTimelineSource.DockerContainer, ContainerId),
            new(LogsTimelineSource.Guardian, "workload"),
            new(LogsTimelineSource.Website, Guid.NewGuid().ToString("D")),
        ];
        var query = new LogsTimelineQuery(targets, Center.AddHours(-1), Center.AddHours(1), PageSize: 2);
        using var anonymous = await client.PostAsJsonAsync(LogsTimelineRoutes.Query, query, RelaxKonOsJsonOptions.Default);
        Check(anonymous.StatusCode == HttpStatusCode.Unauthorized && leases.Acquisitions == 0,
            "anonymous requests cannot reach any source");
        client.DefaultRequestHeaders.Add("Fixture", "1");
        client.DefaultRequestHeaders.Add("Observer", "1");
        if (live != null)
        {
            var target = new LogsTimelineTarget(LogsTimelineSource.Guardian, live.Workload);
            var history = new LogsTimelineQuery([target], live.First.Timestamp.AddMinutes(-1),
                DateTimeOffset.UtcNow.AddMinutes(1), PageSize: 100);
            var page = await ReadAsync(history);
            Check(page.Sources.Single().Coverage == LogsTimelineCoverage.TailLimited &&
                page.Entries.Any(row => row.Target == target && row.At == live.First.Timestamp && row.Channel == live.First.Stream) &&
                page.Entries.Any(row => row.Target == target && row.At > live.After && row.Message.Length > 0),
                "live Guardian HTTP query returned original and post-handoff process output via authenticated IPC");
            login.Status = SessionStatus.Expired;
            sessions.Update(login);
            var expired = await ReadAsync(history);
            Check(expired.Sources.Single().Coverage == LogsTimelineCoverage.Denied &&
                expired.Entries.Count == 0 && expired.Next == null,
                "expired live Guardian reader cannot retrieve the same history");
            return;
        }
        var observer = await ReadAsync(query with { Targets = [targets[0], targets[1]] });
        Check(observer.Sources[0].Coverage == LogsTimelineCoverage.Denied && probes == 0 &&
            observer.Entries.Single().Target == targets[1], "observer cannot read container logs but retains Guardian access");
        client.DefaultRequestHeaders.Remove("Observer");
        var first = await ReadAsync(query);
        Check(first.Entries.Count == 2 && first.Next is not null
            && first.Entries[0].At > Center.AddSeconds(1) && first.Entries[0].At < Center.AddSeconds(2)
            && first.Entries[1].At == Center, "cross-source ordering includes offsets");
        Check(first.Entries[0].OriginalTimestamp.Contains(".123456789Z", StringComparison.Ordinal)
            && first.Entries[0].Truncated, "Docker preserves original precision and flags long lines");
        Check(first.Sources[0] is { Coverage: LogsTimelineCoverage.TailLimited, UnverifiedBefore: not null }
            && first.Sources[2].Reason == "module-disabled",
            "truncated sources and disabled modules are visible");
        var next = await ReadAsync(query with { Before = first.Next });
        Check(next.Entries.Count == 1 && next.Entries[0].At == Center && next.Next is null
            && first.Entries.All(row => row.Key != next.Entries[0].Key)
            && next.Entries.Concat(first.Entries).All(row => !row.Message.Contains("super-secret")),
            "equal-time keyset pages do not repeat entries and secrets are removed");
        Check(next.Entries.Concat(first.Entries).Single(row => row.Target.Source == LogsTimelineSource.Guardian)
            is { Channel: "stdout", OriginalTimestamp: var guardianTime } && guardianTime.EndsWith("+09:00", StringComparison.Ordinal),
            "Guardian channel and source offset survive the query");
        Check(leases.Active == 0 && leases.Acquisitions == 2, "each Docker read releases its work lease");
        var beforeInvalid = probes;
        using var shortId = await client.PostAsJsonAsync(LogsTimelineRoutes.Query, query with {
            Targets = [new(LogsTimelineSource.DockerContainer, "short")] }, RelaxKonOsJsonOptions.Default);
        Check(shortId.StatusCode == HttpStatusCode.BadRequest && probes == beforeInvalid,
            "names and short IDs are rejected before inspecting the engine");
        var isolated = await ReadAsync(query with { Targets = [new(LogsTimelineSource.Guardian, "missing")] });
        Check(isolated.Sources.Single() is { Coverage: LogsTimelineCoverage.Unavailable, Reason: "agent-not-installed" },
            "an interrupted Guardian source is distinct from empty observations");
        using var invalid = await client.PostAsJsonAsync(LogsTimelineRoutes.Query, query with { PageSize = 101 }, RelaxKonOsJsonOptions.Default);
        Check(invalid.StatusCode == HttpStatusCode.BadRequest, "out-of-budget page requests are rejected");

        var source = (Source)(object)docker;
        var agent = (Source)(object)guardian;
        var reads = source.LogReads;
        source.InspectedId = new string('b', 64);
        Check((await ReadAsync(query)).Sources[0].Reason == "container-unavailable" && source.LogReads == reads,
            "inspection of another full ID never dispatches a log read");
        source.InspectedId = ContainerId;
        source.Name = "relaxkonos-ad-managed";
        Check((await ReadAsync(query)).Sources[0].Reason == "use-deployment-source" && source.LogReads == reads,
            "deployment-owned containers never use the raw Docker source");
        source.Name = "container";
        source.OnInspect = () => generation = Guid.NewGuid();
        Check((await ReadAsync(query)).Sources[0].Coverage == LogsTimelineCoverage.Denied && source.LogReads == reads,
            "grant changed during inspection prevents log dispatch");
        source.OnInspect = () => { workspace.ControllerDeviceId = Guid.NewGuid(); workspaces.Update(workspace); };
        Check((await ReadAsync(query)).Sources[0].Coverage == LogsTimelineCoverage.Denied && source.LogReads == reads,
            "control transfer during inspection prevents log dispatch");
        workspace.ControllerDeviceId = login.DeviceId;
        workspaces.Update(workspace);
        source.OnInspect = null;
        source.OnLogs = () => generation = Guid.NewGuid();
        var changed = await ReadAsync(query);
        Check(changed.Sources[0].Coverage == LogsTimelineCoverage.Denied && changed.Entries.Single().Target == targets[1],
            "engine grant replacement discards the pinned sample");
        source.OnLogs = null;
        agent.OnLogs = () => { workspace.ControllerDeviceId = Guid.NewGuid(); workspaces.Update(workspace); };
        var transferred = await ReadAsync(query with { PageSize = 1 });
        Check(transferred.Sources[0] is { Coverage: LogsTimelineCoverage.Denied, OldestObservedAt: null, UnverifiedBefore: null }
            && transferred.Entries.Single().Target == targets[1] && transferred.Next == null,
            "control transfer during Guardian read removes prior Docker lines, coverage and cursor");
        workspace.ControllerDeviceId = login.DeviceId;
        workspaces.Update(workspace);
        agent.OnLogs = null;
        source.Rotated = true;
        var rotated = await ReadAsync(query with { Before = first.Next });
        Check(rotated.Entries.All(row => row.Target.Source != LogsTimelineSource.DockerContainer)
            && rotated.Sources[0] is { Coverage: LogsTimelineCoverage.TailLimited, UnverifiedBefore: not null },
            "rotating away older container entries leaves a visible coverage limit");
        source.Block = true;
        var blocked = ReadAsync(query);
        await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(leases.Active == 1, "the lease stays live while a source read is in progress");
        leases.Stop.Cancel();
        var stopped = await blocked.WaitAsync(TimeSpan.FromSeconds(5));
        Check(stopped.Sources[0] is { Coverage: LogsTimelineCoverage.Unavailable, Reason: "read-interrupted" }
            && stopped.Entries.All(row => row.Target.Source != LogsTimelineSource.DockerContainer)
            && leases.Active == 0, "module stop cancels and releases the active source read");

        agent.OnLogs = () => { login.Status = SessionStatus.Expired; sessions.Update(login); };
        var revoked = await ReadAsync(query with { Targets = [targets[1], targets[2]] });
        Check(revoked.Sources.All(s => s.Coverage == LogsTimelineCoverage.Denied) &&
            revoked.Entries.Count == 0 && revoked.Next == null, "logout while reading Guardian denies all remaining sources");

        async Task<LogsTimelinePage> ReadAsync(LogsTimelineQuery request)
        {
            using var response = await client.PostAsJsonAsync(LogsTimelineRoutes.Query, request, RelaxKonOsJsonOptions.Default);
            response.EnsureSuccessStatusCode();
            Check(response.Headers.CacheControl?.NoStore == true, "timeline response disables caching");
            return (await response.Content.ReadFromJsonAsync<LogsTimelinePage>(RelaxKonOsJsonOptions.Default))!;
        }
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
        Console.WriteLine("PASS logs timeline: " + message);
    }

    private sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder, Claim[] claims) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.ContainsKey("Fixture")) return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity(claims.Append(new Claim("role",
                Request.Headers.ContainsKey("Observer") ? "observer" : "controller")), Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    public class Source : DispatchProxy
    {
        public string InspectedId { get; set; } = ContainerId;
        public string Name { get; set; } = "container";
        public Action? OnInspect { get; set; }
        public int LogReads { get; private set; }
        public Action? OnLogs { get; set; }
        public bool Block { get; set; }
        public bool Rotated { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            nameof(IDockerEngineService.GetContainerAsync) => InspectAsync(),
            nameof(IDockerEngineService.GetContainerLogsAsync) => DockerLogsAsync((CancellationToken)args![2]!),
            nameof(IProcessGuardianService.ListLogsAsync) when (string)args![0]! == "missing" =>
                Task.FromException<IReadOnlyList<GuardianLogEntryDto>>(new GuardianReadException("guardian.agent_not_installed")),
            nameof(IProcessGuardianService.ListLogsAsync) => GuardianLogsAsync(),
            _ => throw new NotSupportedException(method?.Name)
        };

        private Task<DockerContainerDetailsDto?> InspectAsync()
        {
            OnInspect?.Invoke();
            return Task.FromResult<DockerContainerDetailsDto?>(
                new(InspectedId, Name, "image", "", "", "", "", "", "", [], [], [], [], new Dictionary<string, string>()));
        }

        private Task<IReadOnlyList<GuardianLogEntryDto>> GuardianLogsAsync()
        {
            OnLogs?.Invoke();
            return Task.FromResult<IReadOnlyList<GuardianLogEntryDto>>(
                [new(Center.ToOffset(TimeSpan.FromHours(9)), "stdout", "password=super-secret")]);
        }

        private async Task<DockerContainerLogsDto?> DockerLogsAsync(CancellationToken ct)
        {
            LogReads++;
            OnLogs?.Invoke();
            if (Block)
            {
                Entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            return new(Rotated ? ["2026-11-04T09:00:02Z after rotation"]
                : ["2026-11-04T09:00:01.123456789Z " + new string('x', 900),
                    "2026-11-04T09:00:00Z token=super-secret", "no timestamp here"], true);
        }
    }

    private sealed class Leases : IResidentModuleWorkLeaseSource
    {
        public CancellationTokenSource Stop { get; } = new();
        public int Active { get; private set; }
        public int Acquisitions { get; private set; }

        public ValueTask<IModuleWorkLease> AcquireAsync(string moduleId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Active++;
            Acquisitions++;
            return ValueTask.FromResult<IModuleWorkLease>(new Lease(this));
        }

        private sealed class Lease(Leases owner) : IModuleWorkLease
        {
            public CancellationToken Stopping => owner.Stop.Token;
            public void RequireRecovery() => throw new NotSupportedException();
            public void Dispose() => owner.Active--;
        }
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR.Client;
using RelaxKonOS.Server.Hubs;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Protocol.ProcessGuardian;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.ProcessGuardian;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.UserExecution;

internal sealed class GuardianAccessChecks
{
    private readonly Session session;
    private readonly Workspace workspace;
    private SessionValidityService validity = null!;
    private HttpContext? request;
    private bool ambiguous;

    internal GuardianAccessChecks(WebApplicationBuilder builder, User? account = null, Func<bool>? control = null)
    {
        var user = account ?? new User { Id = Guid.NewGuid(), Username = "fixture" };
        var users = new InMemoryUserRepository();
        users.Add(user);
        var sessions = new InMemorySessionRepository();
        var workspaces = new InMemoryWorkspaceRepository();
        session = sessions.Add(new() { Id = Guid.NewGuid(), UserId = user.Id, DeviceId = Guid.NewGuid(),
            WorkspaceId = Guid.NewGuid(), Status = SessionStatus.Active, AuthenticatedAt = DateTimeOffset.UtcNow });
        workspace = workspaces.Add(new() { Id = session.WorkspaceId, UserId = user.Id,
            ControllerDeviceId = session.DeviceId, ControllerGrantedAt = session.AuthenticatedAt,
            ControllerLeaseExpiresAt = session.AuthenticatedAt.AddHours(1) });
        builder.Services.AddSingleton<IUserRepository>(users);
        builder.Services.AddSingleton<ISessionRepository>(sessions);
        builder.Services.AddSingleton<IWorkspaceRepository>(workspaces);
        builder.Services.AddSingleton<SessionValidityService>();
        builder.Services.AddSingleton<IServerModeResolver>(new ProgressTestMode());
        builder.Services.AddScoped<ObservationScopeFactory>();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>(
            "test", settings => settings.ClaimsIssuer = user.Id.ToString("D"));
        builder.Services.AddAuthorization(options => AuthenticationServiceRegistration.AddWorkspacePolicies(options,
            (p, writing) => validity.HasWorkspaceAccess(p, writing) && (!writing || control == null || control())));
        builder.Services.AddSingleton<IUserExecutionContextResolver>(new ArchiveContexts(new UserExecutionContext(
            user.Id, new(HostPlatformKind.Windows, "fixture", "fixture", Path.GetTempPath()))));
    }

    internal void Use(WebApplication app)
    {
        validity = app.Services.GetRequiredService<SessionValidityService>();
        app.UseAuthentication();
        app.Use(async (http, next) =>
        {
            if (http.User.Identity is ClaimsIdentity { IsAuthenticated: true } identity)
            {
                identity.AddClaims([new("sid", session.Id.ToString()), new("device_id", session.DeviceId.ToString()),
                    new("workspace_id", session.WorkspaceId.ToString()), new("security_version", "0"),
                    new("amr", "system"), new("auth_time", session.AuthenticatedAt.ToUnixTimeSeconds().ToString())]);
                if (ambiguous) identity.AddClaim(new(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()));
            }
            request = http;
            try { await next(); }
            finally { request = null; }
        });
        app.UseAuthorization();
    }

    public class Agent : DispatchProxy
    {
        public int Calls;
        public Action? OnDispatch;
        public Func<IReadOnlyList<GuardianLogEntryDto>>? Logs;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            Calls++;
            OnDispatch?.Invoke();
            return method!.Name switch
            {
                nameof(IProcessGuardianService.ListLogsAsync) => Task.FromResult(Logs!()),
                nameof(IProcessGuardianService.GetStatusAsync) => Task.FromResult(new GuardianStatusDto(true, true, "", "private-version")),
                nameof(IProcessGuardianService.SubmitScriptAsync) => Task.FromResult(new GuardianAgentResponse(true, "")),
                _ => throw new InvalidOperationException(method.Name)
            };
        }
    }

    private sealed class Approval(Action run) : IRunAsAuthorizationService
    {
        public RunAsAuthorizationResult Authorize(string requester, string? requestedRunAs, RunAsAdministratorApproval? approval)
        {
            run();
            return new(true, "", requester, "fixture");
        }
    }

    private static async Task CheckLogHubAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var login = new GuardianAccessChecks(builder);
        builder.Services.AddSignalR();
        var service = DispatchProxy.Create<IProcessGuardianService, Agent>();
        var agent = (Agent)service;
        agent.Logs = () =>
        {
            if (agent.Calls == 3) login.session.Status = SessionStatus.Expired;
            return [new(DateTimeOffset.UnixEpoch, "out", "line" + agent.Calls)];
        };
        builder.Services.AddSingleton(service);
        builder.Services.AddSingleton<GuardianLogSubscriptionRegistry>();
        builder.Services.AddHostedService<GuardianLogBroadcastService>();
        await using var app = builder.Build();
        login.Use(app);
        app.MapHub<GuardianLogsHub>(RelaxKonOsEndpoints.GuardianLogsHubPath);
        await app.StartAsync(ct);
        await using var client = new HubConnectionBuilder().WithUrl(app.Urls.Single() + RelaxKonOsEndpoints.GuardianLogsHubPath,
            options => options.Headers["X-Test-Role"] = "observer").Build();
        var ended = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var messages = new System.Collections.Concurrent.ConcurrentQueue<string>();
        client.On<string>(GuardianLogsHubEvents.OnLogAccessEnded, id => { ended.TrySetResult(id); });
        client.On<string, GuardianLogEntryDto[]>(GuardianLogsHubEvents.OnLogSnapshot,
            (id, rows) => messages.Enqueue(id + ":" + rows.Single().Message));
        await client.StartAsync(ct);
        var initial = await client.InvokeAsync<GuardianLogEntryDto[]>(GuardianLogsHubMethods.Subscribe, "job", ct);
        if (initial.Single().Message != "line1" || await ended.Task.WaitAsync(ct) != "job" ||
            !messages.SequenceEqual(["job:line2"]) || client.State != HubConnectionState.Connected ||
            app.Services.GetRequiredService<GuardianLogSubscriptionRegistry>().WorkloadIds.Count != 0)
            throw new Exception("Guardian delivered output after session loss or failed to notify the open client.");
        try
        {
            await client.InvokeAsync<GuardianLogEntryDto[]>(GuardianLogsHubMethods.Subscribe, "job", ct);
            throw new Exception("Expired Guardian connection resubscribed.");
        }
        catch (Microsoft.AspNetCore.SignalR.HubException) { }
        if (agent.Calls != 3) throw new Exception("Expired Guardian subscription reached Agent.");
        Console.WriteLine("PASS Guardian production SignalR hub delivered initial and changed snapshots, revoked during IPC, no stale push or resubscribe on open transport.");
    }

    internal static async Task RunAsync()
    {
        await CheckLogHubAsync();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var login = new GuardianAccessChecks(builder);
        var service = DispatchProxy.Create<IProcessGuardianService, Agent>();
        var agent = (Agent)service;
        var revoke = false;
        builder.Services.AddSingleton(service);
        builder.Services.AddSingleton<IRunAsAuthorizationService>(new Approval(() =>
        {
            if (revoke) login.workspace.ControllerDeviceId = Guid.NewGuid();
        }));
        builder.Services.AddSingleton<INativeServiceAdapter>(_ => throw new NotSupportedException());
        builder.Services.AddSingleton<IGuardianAgentInstaller>(_ => throw new NotSupportedException());
        builder.Services.AddSingleton<IHostElevationSessionStore>(_ => throw new NotSupportedException());
        await using var app = builder.Build();
        login.Use(app);
        app.MapProcessGuardianEndpoints();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        async Task Check(bool write, HttpStatusCode expected, int calls)
        {
            using var response = write ? await client.PostAsJsonAsync(ProcessGuardianApiRoutes.Scripts,
                new SubmitScriptTaskRequest("fixture", [], "fixture", new Dictionary<string,string>(), 30, null))
                : await client.GetAsync(ProcessGuardianApiRoutes.Status);
            var body = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != expected || agent.Calls != calls ||
                expected == HttpStatusCode.Forbidden && body.Contains("private-version") ||
                expected == HttpStatusCode.OK && response.Headers.CacheControl?.NoStore != true)
                throw new Exception($"Unexpected Guardian reply {response.StatusCode} after {agent.Calls} dispatches.");
        }
        client.DefaultRequestHeaders.Add("X-Test-Role", "observer");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        await Check(false, HttpStatusCode.OK, 1);
        await Check(true, HttpStatusCode.Forbidden, 1);
        login.ambiguous = true;
        await Check(false, HttpStatusCode.Forbidden, 1);
        login.ambiguous = false;
        agent.OnDispatch = () => login.request!.User = new ClaimsPrincipal(login.request.User);
        await Check(false, HttpStatusCode.Forbidden, 2);
        agent.OnDispatch = () => login.validity.ExpireSession(login.request!.User);
        await Check(false, HttpStatusCode.Forbidden, 3);
        await Check(false, HttpStatusCode.Forbidden, 3);
        login.session.Status = SessionStatus.Active;
        client.DefaultRequestHeaders.Remove("X-Test-Role");
        client.DefaultRequestHeaders.Add("X-Test-Role", "controller");
        revoke = true;
        await Check(true, HttpStatusCode.Forbidden, 3);
        revoke = false;
        login.workspace.ControllerDeviceId = login.session.DeviceId;
        agent.OnDispatch = () => login.workspace.ControllerDeviceId = Guid.NewGuid();
        await Check(true, HttpStatusCode.Forbidden, 4);
        await Check(true, HttpStatusCode.Forbidden, 4);
        agent.OnDispatch = null;
        login.workspace.ControllerDeviceId = login.session.DeviceId;
        await Check(true, HttpStatusCode.OK, 5);
        agent.OnDispatch = () => ((ClaimsIdentity)login.request!.User.Identity!).AddClaim(
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()));
        await Check(false, HttpStatusCode.Forbidden, 6);
        Console.WriteLine("PASS Guardian HTTP no-store, observer, conflicting subject, principal replacement, logout and controller handoff before and after script dispatch.");
    }
}

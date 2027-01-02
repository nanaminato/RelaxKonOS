using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.ServerModule.Git.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Git;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.UserExecution;

internal static class GitWorktreeReferenceChecks
{
    private sealed class Clock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan time) => _ticks += time.Ticks;
    }

    private sealed class Resolver(Guid user) : IUserExecutionContextResolver
    {
        public UserExecutionContext Resolve(ClaimsPrincipal principal) =>
            new(user, new(default, "os-id", "account", "home"));
    }

    private sealed class Transport : IUserExecutionTransport
    {
        internal int Calls;
        public Task<UserExecutionResult> ExecuteAsync(UserExecutionRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new UserExecutionResult(false));
        }
    }

    private sealed class Accessor : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; }
    }

    private static async Task CheckHelperDispatchAsync(IServiceProvider services, ClaimsPrincipal principal)
    {
        var transport = new Transport();
        var context = new DefaultHttpContext { User = principal };
        context.SetEndpoint(new Endpoint(null, EndpointMetadataCollection.Empty, "Git"));
        var host = new HostGitRepositoryAccess(services.GetRequiredService<IServiceScopeFactory>(), transport,
            new UploadSessionChecks.SystemMode(), new UserExecutionBackendSelection(UserExecutionBackend.Helper),
            new Accessor { HttpContext = context });
        var root = Path.GetTempPath();
        Task Command() => host.ExecuteHelperAsync(root, ["--version"], null, default);
        async Task Denied(Func<Task> action)
        {
            var count = transport.Calls;
            try { await action(); throw new Exception("Missing dispatch denial."); }
            catch (GitWorktreeEndpoints.DispatchDeniedException) { Check(transport.Calls == count); }
        }
        await Denied(Command);
        var current = true;
        context.Features.Set(new GitWorktreeEndpoints.RequestGuard(() => Task.FromResult(current)));
        await Command();
        Check(transport.Calls == 1);
        current = false;
        await Denied(Command);
        current = true;
        await Denied(() => host.DirectoryIdentityAsync(root, default));
        await Denied(() => host.WriteConflictAsync(root, "file", "YQ==", new string('A', 64), default));
        await Denied(() => host.AcquireWriteAsync("common", "root", "admin", default));
        context.Features.Set(new GitWorktreeEndpoints.RequestGuard(() => Task.FromResult(true)));
        using var next = await host.AcquireWriteAsync("common", "root", "admin", default);
        Check(next != null && transport.Calls == 1);
        Console.WriteLine("PASS: Git System host requires a routed guard, stops Helper commands and file operations on revocation and releases denied leases.");
    }

    public static async Task RunAsync()
    {
        var users = new InMemoryUserRepository();
        var sessions = new InMemorySessionRepository();
        var user = users.Add(new() { Id = Guid.NewGuid(), SecurityVersion = 1 });
        var login = sessions.Add(new() { Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), WorkspaceId = Guid.NewGuid(), UserId = user.Id,
            AuthenticationMethod = "system", Status = SessionStatus.Active });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IUserExecutionContextResolver>(new Resolver(user.Id));
        services.AddSingleton<IUserRepository>(users);
        services.AddSingleton<ISessionRepository>(sessions);
        services.AddAuthorization(o => o.AddPolicy(FileAuthorizationPolicies.Read, p => p.RequireClaim("read")));
        using var provider = services.BuildServiceProvider();
        var validity = new SessionValidityService(provider.GetRequiredService<IServiceScopeFactory>());
        var auth = new GitWorktreeAuthorization(new ObservationScopeFactory(provider.GetRequiredService<IAuthorizationService>(),
            new UploadSessionChecks.SystemMode(), validity, new Resolver(user.Id)), validity);
        var identity = new ClaimsIdentity("test");
        identity.AddClaims([new("sub", user.Id.ToString()), new("workspace_id", login.WorkspaceId.ToString()),
            new("device_id", login.DeviceId.ToString()), new("security_version", "1"), new("auth_time", "1"),
            new("sid", login.Id.ToString()), new("amr", "system"), new("read", "true")]);
        var principal = new ClaimsPrincipal(identity);
        await CheckHelperDispatchAsync(provider, principal);
        Task<ObservationScope?> Authorize(CancellationToken ct) => auth.CaptureAsync(principal, ct);
        var scope = await Authorize(default) ?? throw new Exception("Missing live login");
        var clock = new Clock();
        using var refs = new GitWorktreeReferences(validity, clock);
        var target = new GitWorktreeTarget(user.Id, Path.GetFullPath("fixture"), "root", "admin", "common");
        var reads = 0;
        Task<GitWorktreeTarget?> Inspect(ObservationScope caller, string path, CancellationToken ct)
        {
            ++reads;
            Check(caller == scope && path == target.Root);
            return Task.FromResult<GitWorktreeTarget?>(target);
        }
        string Issue() => refs.Issue(scope, target) ?? throw new Exception("Failed to issue reference");
        Task<GitWorktreeTarget?> Open(string key) => refs.ResolveAsync(key, Authorize, Inspect, default);
        var key = Issue();
        Check(key != Issue() && key.StartsWith("wt_", StringComparison.Ordinal));
        Check(await Open(Guid.NewGuid().ToString()) == null);
        Check(refs.Issue(scope with { SessionId = null }, target) == null);
        var otherUser = Guid.NewGuid();
        foreach (var other in new[] {
            scope with { SessionId = Guid.NewGuid() }, scope with { WorkspaceId = Guid.NewGuid() },
            scope with { DeviceId = Guid.NewGuid() }, scope with { HostId = "another-host" },
            scope with { AppId = "another-app" }, scope with { Policy = ObservationPolicy.ListFiles },
            scope with { SubjectId = otherUser, Execution = scope.Execution! with { RelaxKonOsUserId = otherUser } },
            scope with { Execution = scope.Execution! with { Identity = scope.Execution.Identity with { StableIdentity = "other" } } } })
            Check(await refs.ResolveAsync(key, _ => Task.FromResult<ObservationScope?>(other), Inspect, default) == null);
        Check(reads == 0 && await Open(key) == target);
        using (var reboot = new GitWorktreeReferences(validity, clock))
            Check(await reboot.ResolveAsync(key, Authorize, Inspect, default) == null);
        foreach (var other in new[] { target with { RootId = "changed" }, target with { AdminId = "changed" },
                     target with { CommonId = "changed" }, target with { Root = target.Root + "-changed" } })
        {
            var stale = Issue();
            Check(await refs.ResolveAsync(stale, Authorize, (_, _, _) => Task.FromResult<GitWorktreeTarget?>(other), default) == null);
            Check(await Open(stale) == null);
        }
        var denied = Issue();
        Check(await refs.ResolveAsync(denied, Authorize, (caller, path, ct) =>
        {
            identity.RemoveClaim(identity.FindFirst("read")!);
            return Inspect(caller, path, ct);
        }, default) == null);
        identity.AddClaim(new Claim("read", "true"));
        Check(await Open(denied) == null);
        var idle = Issue();
        var active = Issue();
        clock.Advance(TimeSpan.FromMinutes(20));
        Check(await Open(active) == target);
        clock.Advance(TimeSpan.FromMinutes(10));
        Check(await Open(idle) == null && await Open(active) == target);
        while (clock.GetTimestamp() < GitWorktreeReferences.Lifetime.Ticks)
        {
            clock.Advance(TimeSpan.FromMinutes(10));
            Check((await Open(active) != null) == (clock.GetTimestamp() < GitWorktreeReferences.Lifetime.Ticks));
        }
        var oldest = Issue();
        clock.Advance(TimeSpan.FromSeconds(1));
        for (var i = 0; i < GitWorktreeReferences.SessionLimit; i++) Issue();
        Check(await Open(oldest) == null);
        var logout = Issue();
        validity.ExpireSession(principal);
        Check(await Authorize(default) == null);
        Check(await refs.ResolveAsync(logout, _ => Task.FromResult<ObservationScope?>(scope), Inspect, default) == null);
        Console.WriteLine("PASS: Git reference scope, live login, entity change, revocation, idle/absolute expiry and eviction.");
    }

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new Exception($"Git worktree reference check failed at {line}.");
    }
}

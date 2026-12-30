using RelaxKonOS.ServerModule.Terminal;
using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Server.Hubs;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Terminal;
using RelaxKonOS.Server.UserExecution;
using RoyalTerminal.Terminal;

internal static class TerminalAdministratorAuthorizationChecks
{
    internal static async Task RunAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging(); services.AddSignalR();
        services.AddScoped<RelaxKonOS.Server.Storage.IWorkspaceRepository, RelaxKonOS.Server.Storage.InMemoryWorkspaceRepository>();
        using var provider = services.BuildServiceProvider();
        var factory = new PassiveFactory();
        var context = provider.GetRequiredService<IHubContext<TerminalHub, ITerminalHubClient>>();
        var leases = new TerminalTestLeases();
        var manager = new TerminalSessionManager(factory, context, null!, provider.GetRequiredService<IServiceScopeFactory>(), leases, Microsoft.Extensions.Logging.Abstractions.NullLogger<TerminalSessionManager>.Instance);
        var privileges = new TestHostAccountPrivilegeService { Level = HostAccountPrivilege.StandardUser };
        var caller = new Caller();
        var resolver = new Resolver();
        var hub = new TerminalHub(manager, privileges, resolver) { Context = caller };
        await CheckLogoutAsync(hub, caller);
        var other = new Caller();
        await CheckLogoutAsync(new ObservationHub { Context = other }, other);
        if (!OperatingSystem.IsWindows()) { await manager.StopAsync(default); return; }
        var request = new StartTerminalRequest(80, 24, 0, 0, null, null);
        await Denied(() => hub.StartAdministrator(request, null));
        TestAssert.Assert(factory.Calls == 0, "An ordinary user reached the administrator PTY factory.");
        privileges.Level = HostAccountPrivilege.HostAdministrator;
        caller.Principal = Principal("alias");
        await Denied(() => hub.StartAdministrator(request, null));
        TestAssert.Assert(factory.Calls == 0, "An alias password authorized an administrator terminal.");

        var pty = new PassivePty();
        var session = new TerminalSession("elevated", "test-user", pty, context, _ => { }, await leases.AcquireAsync("relaxkonos.terminal")) { IsAdministrator = true };
        session.FinishStart();
        // Seed a real persistent session without starting a privileged OS process in the test runner.
        var sessions = (ConcurrentDictionary<string, TerminalSession>)typeof(TerminalSessionManager)
            .GetField("_sessions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(manager)!;
        sessions[session.SessionId] = session;
        await Denied(() => hub.AttachExisting(session.SessionId));
        await Denied(() => hub.Start(request, session.SessionId));
        caller.Principal = Principal("system");
        resolver.Owner = Original with { Identity = Original.Identity with { StableIdentity = "replacement" } };
        try { await hub.AttachExisting(session.SessionId); throw new Exception("New OS account inherited terminal"); }
        catch (HubException error) when (error.Message == "terminal.session_not_found") { }
        TestAssert.Assert((await hub.ListSessions()).Count == 0, "Different OS account saw the terminal.");
        resolver.Owner = Original;
        await hub.AttachExisting(session.SessionId);
        await hub.Input([1]);
        TestAssert.Assert(pty.Writes == 1, "A verified administrator could not use its terminal.");
        privileges.Level = HostAccountPrivilege.StandardUser;
        await Denied(() => hub.Input([2]));
        await Denied(() => hub.Resize(100, 30, 0, 0));
        await Denied(() => hub.CloseSession(session.SessionId));
        TestAssert.Assert((await hub.ListSessions()).Count == 0, "A downgraded caller saw an administrator session.");
        await Denied(() => hub.AttachExisting(session.SessionId));
        TestAssert.Assert(pty.Writes == 1, "Revoked administrator privileges reached the existing shell.");
        await manager.StopAsync(default);
        Console.WriteLine("Administrator terminal ordinary/alias denial and permission revocation checks passed.");
    }
    private sealed class ObservationHub : Hub { }

    private static async Task CheckLogoutAsync(Hub hub, Caller caller)
    {
        var sessions = new RelaxKonOS.Server.Storage.InMemorySessionRepository();
        var users = new RelaxKonOS.Server.Storage.InMemoryUserRepository();
        var user = users.Add(new RelaxKonOS.Server.Domain.User { Id = Guid.NewGuid(), Username = "terminal-fixture" });
        ClaimsPrincipal Login()
        {
            var session = sessions.Add(new RelaxKonOS.Server.Domain.Session
            {
                Id = Guid.NewGuid(), UserId = user.Id, Status = RelaxKonOS.Protocol.Workspace.SessionStatus.Active
            });
            return new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", user.Id.ToString()),
                new Claim("sid", session.Id.ToString()), new Claim("security_version", "0"), new Claim("amr", "system"),
                new Claim("auth_time", "1")], "fixture"));
        }
        using var services = new ServiceCollection()
            .AddSingleton<RelaxKonOS.Server.Storage.IUserRepository>(users)
            .AddSingleton<RelaxKonOS.Server.Storage.ISessionRepository>(sessions).BuildServiceProvider();
        var validity = new RelaxKonOS.Server.Identity.SessionValidityService(services.GetRequiredService<IServiceScopeFactory>());
        var filter = new RelaxKonOS.Server.Identity.SessionValidityHubFilter(validity, new RelaxKonOS.Server.Identity.AuthSessionStore());
        var original = caller.Principal;
        caller.Principal = Login();
        var lifetime = new HubLifetimeContext(caller, services, hub);
        var connected = 0;
        Task Next(HubLifetimeContext _) { connected++; return Task.CompletedTask; }
        await filter.OnConnectedAsync(lifetime, Next);
        validity.ExpireSession(Login());
        TestAssert.Assert(connected == 1 && caller.Aborts == 0, "Another login interrupted this connection.");
        validity.ExpireSession(caller.Principal);
        TestAssert.Assert(caller.Aborts == 1, "Logout did not abort the attached connection.");
        await filter.OnDisconnectedAsync(lifetime, null, (_, _) => Task.CompletedTask);
        await filter.OnConnectedAsync(lifetime, Next);
        TestAssert.Assert(connected == 1 && caller.Aborts == 2, "An expired login reattached to the hub.");
        caller.Principal = original;
        Console.WriteLine($"PASS {hub.GetType().Name} logout isolates concurrent login sessions and refuses expired reattachment.");
    }

    private static async Task Denied(Func<Task> operation)
    {
        try { await operation(); }
        catch (HubException exception) when (exception.Message.StartsWith("terminal.administrator_required:")) { return; }
        throw new Exception("Expected administrator terminal authorization denial.");
    }
    private static ClaimsPrincipal Principal(string method) => new(new ClaimsIdentity([
        new Claim("sub", "test-user"), new Claim("amr", method)], "test"));
    private sealed class Caller : HubCallerContext
    {
        internal ClaimsPrincipal Principal = TerminalAdministratorAuthorizationChecks.Principal("system");
        public override string ConnectionId => "test-connection";
        public override string UserIdentifier => "test-user";
        public override ClaimsPrincipal User => Principal;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override Microsoft.AspNetCore.Http.Features.IFeatureCollection Features { get; } = new Microsoft.AspNetCore.Http.Features.FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        internal int Aborts;
        public override void Abort() => Aborts++;
    }
    private sealed class PassiveFactory : IUserTerminalPtyFactory
    {
        public int Calls;
        public IPty Create(RelaxKonOS.Server.UserExecution.UserExecutionContext execution, bool administrator) { Calls++; return new PassivePty(); }
    }
    private static readonly UserExecutionContext Original = new(Guid.NewGuid(),
        new(HostPlatformKind.Windows, "fixture", "test-user", "home"));
    private sealed class Resolver : IUserExecutionContextResolver
    {
        public UserExecutionContext Owner = Original;
        public UserExecutionContext Resolve(ClaimsPrincipal principal) => Owner;
    }
    private sealed class PassivePty : IPty, ITerminalPtyLifetime, ITerminalExecutionOwner
    {
        public UserExecutionContext ExecutionOwner => Original;
        public int Writes;
        public bool IsRunning { get; set; } = true;
        public int ChildPid { get; set; }
        public event Action<byte[], int>? DataReceived { add { } remove { } }
        public event Action<int>? ProcessExited { add { } remove { } }
        public void Start(string? shell, int columns, int rows, string? workingDirectory,
            Dictionary<string, string>? environment, IReadOnlyList<string>? arguments) { }
        public void Write(byte[] data, int offset, int count) { Writes++; }
        public void Write(string text) { Writes++; }
        public void Resize(int columns, int rows) { }
        public void Resize(int columns, int rows, int widthPixels, int heightPixels) { }
        public void Stop() { IsRunning = false; }
        public Task StopAsync() { Stop(); return Task.CompletedTask; }
        public void Dispose() => Stop();
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.ServerModule.Git.Contracts;

internal static partial class ModuleBackgroundWorkChecks
{
    private static async Task VerifyGitBuildAccessAsync(Action<bool, string> check)
    {
        await using var fixture = new Fixture();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection();
        builder.Configuration["Jwt:Secret"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.AddServerAuthentication();
        var users = new InMemoryUserRepository();
        var user = users.Add(new User { Id = Guid.NewGuid(), Username = "fixture", SecurityVersion = 1 });
        var sessions = new InMemorySessionRepository();
        var workspace = new Workspace { Id = Guid.NewGuid(), UserId = user.Id };
        var workspaces = new InMemoryWorkspaceRepository();
        workspaces.Add(workspace);
        var device = new Device { Id = Guid.NewGuid() };
        builder.Services.AddSingleton<IWorkspaceRepository>(workspaces)
            .AddSingleton<IUserRepository>(users).AddSingleton<ISessionRepository>(sessions)
            .AddSingleton(fixture.Proxy);
        await using var app = builder.Build();
        var jwt = app.Services.GetRequiredService<JwtTokenService>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGitBuildEndpoints();
        await app.StartAsync();
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            { BaseAddress = new Uri(app.Urls.Single()) };

        (string Token, Session Login) Issue(bool control)
        {
            var login = sessions.Add(new Session { Id = Guid.NewGuid(), UserId = user.Id, Status = SessionStatus.Active,
                WorkspaceId = workspace.Id, DeviceId = device.Id, AuthenticationMethod = "system", AuthenticatedAt = DateTimeOffset.UtcNow });
            if (control)
            {
                workspace.ControllerDeviceId = device.Id;
                workspace.ControllerGrantedAt = login.AuthenticatedAt;
                workspace.ControllerLeaseExpiresAt = login.AuthenticatedAt.AddMinutes(5);
                workspaces.Update(workspace);
            }
            return (jwt.Issue(user, workspace, device, control ? DeviceRole.Controller : DeviceRole.Observer,
                login.Id, login.AuthenticationMethod, login.AuthenticatedAt, user.SecurityVersion).AccessToken, login);
        }

        async Task<string> Send(string bearer, string route, HttpStatusCode status, object? body = null)
        {
            using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, GitApiRoutes.Builds + route);
            if (body != null) request.Content = JsonContent.Create(body);
            request.Headers.Authorization = new("Bearer", bearer);
            using var response = await client.SendAsync(request);
            if (response.StatusCode != status) throw new Exception($"Git build {route}: expected {status}, got {response.StatusCode}");
            if (status == HttpStatusCode.OK && (response.Headers.CacheControl?.NoStore != true ||
                !response.Headers.GetValues("Referrer-Policy").Contains("no-referrer"))) throw new Exception("Cacheable Git build response.");
            return await response.Content.ReadAsStringAsync();
        }

        var (controller, _) = Issue(true);
        var (observer, _) = Issue(false);
        var secret = new GitBuildCredentialRequest("selected", "fixture-secret");
        await Send(observer, "/credentials", HttpStatusCode.Forbidden, secret);
        await Send(controller, "/credentials", HttpStatusCode.OK, secret);
        await Send(observer, "/credentials", HttpStatusCode.Forbidden);
        await Send(observer, "/refs", HttpStatusCode.Forbidden,
            new GitBuildResolveRequest("https://github.com/example/project.git", "refs/heads/main"));
        var names = await Send(controller, "/credentials", HttpStatusCode.OK);
        await Send(observer, "", HttpStatusCode.Forbidden);
        var (replacement, active) = Issue(true);
        await Send(controller, "", HttpStatusCode.Forbidden);
        await Send(controller, "/credentials", HttpStatusCode.Forbidden, new GitBuildCredentialRequest("stale", "unused"));
        await Send(replacement, "", HttpStatusCode.OK);
        check(names.Contains("selected") && !names.Contains(secret.Token) && fixture.Proxy.Credentials(user.Id).Length == 1,
            "Git build HTTP signed observer and former controller denied, current controller receives redacted private responses.");

        fixture.Runner.HoldRef = true;
        var pending = Send(replacement, "/refs", HttpStatusCode.Forbidden,
            new GitBuildResolveRequest("https://github.com/example/project.git", "refs/heads/main"));
        try
        {
            await Task.WhenAny(pending, fixture.Runner.RefEntered.Task).WaitAsync(TimeSpan.FromSeconds(5));
            if (pending.IsCompleted) throw new Exception("Lookup finished before the simulated handoff: " + pending.Status, pending.Exception);
            active.Status = SessionStatus.Expired;
            sessions.Update(active);
        }
        finally { fixture.Runner.ReleaseRef.TrySetResult(); }
        var withheld = await pending;
        await Send(replacement, "", HttpStatusCode.Unauthorized);
        check(!withheld.Contains("refs/heads/main"), "Git build HTTP logout during lookup suppresses the response and refuses the old token.");

        var before = File.ReadAllBytes(fixture.Ledger);
        var staged = false;
        try
        {
            fixture.Proxy.SetCredential(user.Id, new("late", "test"), () => !(staged |= File.Exists(fixture.Ledger + ".tmp")));
            throw new Exception("Accepted stale credential.");
        }
        catch (GitBuildProblem error) when (error.Status == 403) { }
        check(staged && File.ReadAllBytes(fixture.Ledger).SequenceEqual(before) && !File.Exists(fixture.Ledger + ".tmp"),
            "Git credential creation rechecks after flush, preserves ledger and removes unapproved staging.");

        bool ReplaceLedger()
        {
            if (File.Exists(fixture.Ledger + ".tmp")) File.AppendAllText(fixture.Ledger, " ");
            return true;
        }
        try
        {
            fixture.Proxy.SetCredential(user.Id, new("drift", "test"), ReplaceLedger);
            throw new Exception("Overwrote an externally changed Git ledger.");
        }
        catch (GitBuildProblem error) when (error.Status == 503 && error.Code == "git-build.store-unavailable") { }
        check(File.ReadAllBytes(fixture.Ledger).SequenceEqual(before.Append((byte)' ')) && !File.Exists(fixture.Ledger + ".tmp"),
            "Git credential ledger drift is reported as storage failure and preserves the external change.");
    }
}

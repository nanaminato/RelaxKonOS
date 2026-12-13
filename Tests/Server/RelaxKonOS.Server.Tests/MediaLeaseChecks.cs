using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Capabilities;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.UserExecution;
using Microsoft.Extensions.Options;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Storage;

internal static class MediaLeaseChecks
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal static async Task CheckHttpAsync()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        var users = new InMemoryUserRepository();
        var user = users.Add(new User { Id = Guid.NewGuid(), Username = "fixture" });
        var sessions = new InMemorySessionRepository();
        var session = sessions.Add(new Session { Id = Guid.NewGuid(), UserId = user.Id, Status = SessionStatus.Active,
            DeviceId = Guid.NewGuid(), WorkspaceId = Guid.NewGuid() });
        var mode = new EditorHttpChecks.HostModeFixture();
        var files = new LocalFileService(mode);
        builder.Services.AddSingleton<IUserRepository>(users).AddSingleton<ISessionRepository>(sessions)
            .AddSingleton<SessionValidityService>().AddSingleton<AuthSessionStore>().AddSingleton<JwtTokenService>()
            .AddSingleton<MediaLeaseStore>().AddSingleton<IFileService>(files)
            .AddSingleton<IUserExecutionContextResolver>(new EditorHttpChecks.CurrentUser(user.Id))
            .AddSingleton(new MediaLeaseFileReader(files, new DisabledUserExecutionTransport(), mode));
        builder.Services.AddAuthentication("fixture").AddCookie("fixture");
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        app.UseAuthentication();
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Headers["X-Test"] != secret) { ctx.Response.StatusCode = 401; return; }
            if (!ctx.Request.Headers.ContainsKey("X-Playback"))
                ctx.User = new ClaimsPrincipal(new ClaimsIdentity([
                    new Claim("sub", user.Id.ToString()), new Claim("workspace_id", session.WorkspaceId.ToString()),
                    new Claim("device_id", session.DeviceId.ToString()), new Claim("sid", session.Id.ToString()),
                    new Claim("amr", "system"), new Claim("security_version", "0")], "fixture"));
            await next(ctx);
        });
        app.UseAuthorization();
        app.MapAppCapabilityEndpoints();
        await app.StartAsync();
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            { BaseAddress = new Uri(app.Urls.Single()) };
        client.DefaultRequestHeaders.Add("X-Test", secret);
        var directory = OperatingSystem.IsWindows() ? Directory.CreateTempSubdirectory("rk-media-")
            : Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".rk-media-" + Guid.NewGuid().ToString("N")));
        try
        {
            var path = Path.Combine(directory.FullName, "fixture.bin");
            await File.WriteAllBytesAsync(path, [1, 2, 3, 4]);
            using var response = await client.PostAsJsonAsync(AppCapabilityRoutes.MediaLeases, new CreateMediaLeaseRequest("fixture", path));
            if (!response.IsSuccessStatusCode) throw new Exception($"Media issuance failed: {response.StatusCode}");
            var dto = (await response.Content.ReadFromJsonAsync<MediaLeaseDto>())!;
            async Task Check(HttpMethod verb, bool range, HttpStatusCode status)
            {
                using var request = new HttpRequestMessage(verb, AppCapabilityRoutes.MediaStream(dto.LeaseId));
                request.Headers.Add("X-Playback", "1");
                if (range) request.Headers.Range = new(1, 2);
                using var result = await client.SendAsync(request);
                if (result.StatusCode != status) throw new Exception($"Media {verb} expected {status}, got {result.StatusCode}");
                if (status == HttpStatusCode.PartialContent && !(await result.Content.ReadAsByteArrayAsync()).AsSpan()
                    .SequenceEqual(new byte[] { 2, 3 })) throw new Exception("Incorrect range");
            }
            await Check(HttpMethod.Head, false, HttpStatusCode.OK);
            await Check(HttpMethod.Get, true, HttpStatusCode.PartialContent);
            app.Services.GetRequiredService<SessionValidityService>().ExpireSession(new ClaimsPrincipal(new ClaimsIdentity([
                new Claim("sub", user.Id.ToString()), new Claim("sid", session.Id.ToString())], "fixture")));
            await Check(HttpMethod.Get, false, HttpStatusCode.NotFound);
            await Check(HttpMethod.Head, false, HttpStatusCode.NotFound);
            await Check(HttpMethod.Get, true, HttpStatusCode.NotFound);
            Console.WriteLine("PASS media HTTP: logout invalidates GET, HEAD and range reads");
        }
        finally
        {
            await app.StopAsync();
            directory.Delete(recursive: true);
        }
    }

    private sealed class PendingResponse : IResult
    {
        public Task ExecuteAsync(HttpContext context) => Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
    }

    private sealed class Transfer : Microsoft.AspNetCore.Http.Features.IHttpRequestLifetimeFeature, IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        public CancellationToken RequestAborted { get => _cts.Token; set => throw new NotSupportedException(); }
        public void Abort() => _cts.Cancel();
        public void Dispose() => _cts.Dispose();
    }

    internal static async Task RunAsync()
    {
        var clock = new Clock();
        var sessions = new InMemorySessionRepository();
        var users = new InMemoryUserRepository();
        var user = users.Add(new User { Id = Guid.NewGuid(), Username = "fixture", SecurityVersion = 7 });
        var session = sessions.Add(new Session
        {
            Id = Guid.NewGuid(), UserId = user.Id, WorkspaceId = Guid.NewGuid(), DeviceId = Guid.NewGuid(),
            AuthenticationMethod = "system", Status = SessionStatus.Active
        });
        var owner = new MediaLeaseOwner(user.Id, session.WorkspaceId, session.DeviceId, session.Id,
            session.AuthenticationMethod, user.SecurityVersion);
        using var services = new ServiceCollection().AddSingleton<IUserRepository>(users)
            .AddSingleton<ISessionRepository>(sessions).BuildServiceProvider();
        var store = new MediaLeaseStore(Options.Create(new JwtOptions
        {
            MediaLeaseTtl = TimeSpan.FromMinutes(2), MediaLeaseMaximumLifetime = TimeSpan.FromMinutes(3)
        }), new SessionValidityService(services.GetRequiredService<IServiceScopeFactory>()), clock);
        MediaLease Issue() => store.Create(owner, "fixture", "/fixture", new UserExecutionIdentity(
            HostPlatformKind.Linux, "1000", "fixture", "/home/fixture"), null);
        var lease = Issue();
        foreach (var foreign in new[] { owner with { SessionId = Guid.NewGuid() }, owner with { UserId = Guid.NewGuid() },
            owner with { DeviceId = Guid.NewGuid() }, owner with { WorkspaceId = Guid.NewGuid() },
            owner with { Method = "alias" }, owner with { SecurityVersion = 8 } })
        {
            if (store.TryRenew(lease.Id, foreign, out _)) throw new Exception("Foreign lease renewal accepted");
            store.Revoke(lease.Id, foreign);
            if (!store.TryGetActive(lease.Id, out _)) throw new Exception("Foreign revoke succeeded");
        }
        clock.Now += TimeSpan.FromSeconds(90);
        if (!store.TryRenew(lease.Id, owner, out var renewed) || renewed.ExpiresAt != lease.MaximumExpiresAt)
            throw new Exception("Renewal did not respect hard limit");
        clock.Now = renewed.ExpiresAt;
        if (store.TryGetActive(lease.Id, out _)) throw new Exception("Expired lease survived");
        lease = Issue();
        using var transfer = new Transfer();
        var http = new DefaultHttpContext();
        http.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpRequestLifetimeFeature>(transfer);
        var sending = new MediaLeaseResponse(store, lease.Id, new PendingResponse()).ExecuteAsync(http);
        if (sending.IsCompleted) throw new Exception("Response stopped while lease active");
        session.Status = SessionStatus.Expired;
        sessions.Update(session);
        await sending.WaitAsync(TimeSpan.FromSeconds(5));
        if (!transfer.RequestAborted.IsCancellationRequested) throw new Exception("Expired stream still active");
        if (store.TryGetActive(lease.Id, out _) || store.TryRenew(lease.Id, owner, out _))
            throw new Exception("Logged-out lease survived");
        try { Issue(); throw new Exception("Expired session issued a lease"); }
        catch (UnauthorizedAccessException) { }
        session.Status = SessionStatus.Active;
        sessions.Update(session);
        if (store.TryGetActive(lease.Id, out _)) throw new Exception("Invalidated lease revived");
        lease = Issue();
        Parallel.Invoke(() => store.TryRenew(lease.Id, owner, out _), () => store.Revoke(lease.Id, owner));
        if (store.TryGetActive(lease.Id, out _)) throw new Exception("Revocation lost to a renewal");
        lease = Issue();
        user.SecurityVersion++;
        users.Update(user);
        if (store.TryGetActive(lease.Id, out _)) throw new Exception("Revoked user retained playback");
        Console.WriteLine("PASS media lease session ownership, revocation, security version and lifetime");
    }
}

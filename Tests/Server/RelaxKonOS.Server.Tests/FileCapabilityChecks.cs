using System.Net.Http.Headers;
using Microsoft.AspNetCore.DataProtection;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Capabilities;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Identity;
using System.Reflection;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.UserExecution;

internal static class FileCapabilityChecks
{
    internal static async Task RunAsync()
    {
        var directory = OperatingSystem.IsLinux()
            ? Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".rk-file-capability-" + Guid.NewGuid().ToString("N")))
            : Directory.CreateTempSubdirectory("rk-file-capability-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "file-probe.txt"), "file-probe");
            await CheckHttpAsync(directory.FullName);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static async Task CheckHttpAsync(string directory)
    {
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
        builder.Services.AddSingleton<IWorkspaceRepository>(workspaces);
        var device = new Device { Id = Guid.NewGuid() };
        var mode = new EditorHttpChecks.HostModeFixture();
        var files = DispatchProxy.Create<IFileService, FileProbe>();
        var probe = (FileProbe)files;
        var ordinary = false;
        var accessor = new HttpContextAccessor();
        var contexts = new EditorHttpChecks.CurrentUser(user.Id);
        probe.Local = new UserExecutionFileService(new LocalFileService(mode), contexts,
            new DisabledUserExecutionTransport(), mode, accessor, new TestHostFileAuthorizationService(), null!);
        probe.OnRead = () =>
        {
            var http = accessor.HttpContext!;
            TestAssert.Assert(http.User.FindFirstValue("app_id") == (ordinary ? null : "fixture.files"), "App binding lost.");
            void Expire()
            {
                var login = sessions.FindById(Guid.Parse(http.User.FindFirstValue("sid")!))!;
                login.Status = SessionStatus.Expired;
                sessions.Update(login);
            }
            if (http.Request.Headers.ContainsKey("X-End-Login")) Expire();
            if (http.Request.Headers.ContainsKey("X-End-On-Start"))
                http.Response.OnStarting(() => { Expire(); return Task.CompletedTask; });
        };
        builder.Services.AddSingleton<IHttpContextAccessor>(accessor);
        // The file route group also maps write and privilege endpoints, which must not be dispatched.
        builder.Services.AddSingleton<IHostFileAuthorizationService>(new TestHostFileAuthorizationService())
            .AddSingleton<IPrivilegedFileService>(DispatchProxy.Create<IPrivilegedFileService, RejectProxy>())
            .AddSingleton<IHostAdministratorAuthenticator>(_ => throw new NotSupportedException())
            .AddSingleton<IFileElevationSessionStore>(_ => throw new NotSupportedException())
            .AddSingleton<IIdentityProvider>(_ => throw new NotSupportedException())
            .AddSingleton<IUserExecutionTransport, DisabledUserExecutionTransport>()
            .AddSingleton<FileOperationService>()
            .AddSingleton(new UploadSessionOptions { RootDirectory = Path.Combine(directory, "upload-index"), StagingVolumeReserveBytes = 0 })
            .AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider())
            .AddSingleton<UploadSessionStore>().AddSingleton<UploadSessionConcurrency>().AddScoped<UploadSessionService>();
        builder.Services.AddSingleton<IUserRepository>(users).AddSingleton<ISessionRepository>(sessions)
            .AddSingleton<RelaxKonOS.Server.HostMode.IServerModeResolver>(mode)
            .AddSingleton<MediaLeaseStore>().AddSingleton<IFileService>(files)
            .AddSingleton<IUserExecutionContextResolver>(contexts)
            .AddSingleton(new MediaLeaseFileReader(new LocalFileService(mode), new DisabledUserExecutionTransport(), mode));
        await using var app = builder.Build();
        var jwt = app.Services.GetRequiredService<JwtTokenService>();
        var validity = app.Services.GetRequiredService<SessionValidityService>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.Use(async (context, next) =>
        {
            if (context.Request.Path != FileApiRoutes.Upload)
            {
                await next(context);
                return;
            }
            using var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body);
            using var delayed = new UploadSessionChecks.HandoffStream(body.ToArray(),
                () => workspace.ControllerDeviceId = Guid.Empty);
            context.Request.Body = delayed;
            await next(context);
        });
        app.MapAppCapabilityEndpoints();
        app.MapFileEndpoints();
        app.MapPost("/logout", (ClaimsPrincipal principal) => { validity.ExpireSession(principal); return Results.NoContent(); })
            .RequireAuthorization();
        await app.StartAsync();
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            { BaseAddress = new Uri(app.Urls.Single()) };
        string Login() => SignIn(false);
        string SignIn(bool control)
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
            return jwt.Issue(user, workspace, device, control ? DeviceRole.Controller : DeviceRole.Observer, login.Id, login.AuthenticationMethod,
                login.AuthenticatedAt, user.SecurityVersion).AccessToken;
        }
        async Task<string> Send(string bearer, string path, HttpStatusCode expected, bool expire = false, bool includeRead = false)
        {
            var issue = path == AppCapabilityRoutes.FileToken;
            using var request = new HttpRequestMessage(issue || path == "/logout" ? HttpMethod.Post : HttpMethod.Get, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            if (issue) request.Content = JsonContent.Create(new IssueFileCapabilityRequest("fixture.files", includeRead ? [FileCapabilityScopes.List, FileCapabilityScopes.Read] : [FileCapabilityScopes.List]));
            if (expire) request.Headers.Add("X-End-Login", "1");
            using var response = await http.SendAsync(request);
            TestAssert.Assert(response.StatusCode == expected, $"{path} expected {expected}, got {response.StatusCode}");
            if (expected != HttpStatusCode.OK)
            {
                if (expire) TestAssert.Assert((await response.Content.ReadAsByteArrayAsync()).Length == 0, "Revoked body exposed.");
                return "";
            }
            TestAssert.Assert(response.Headers.CacheControl?.NoStore == true, "Capability or observation was cacheable.");
            if (issue) return (await response.Content.ReadFromJsonAsync<FileCapabilityTokenDto>())!.AccessToken;
            var body = await response.Content.ReadAsStringAsync();
            TestAssert.Assert(path.StartsWith(FileApiRoutes.List + "?") ? body.Contains("file-probe.txt") : body == "file-probe", "Unexpected file response.");
            return "";
        }
        var list = FileApiRoutes.List + "?path=" + Uri.EscapeDataString(directory);
        var download = FileApiRoutes.Download + "?path=" + Uri.EscapeDataString(Path.Combine(directory, "file-probe.txt"));
        await CheckJobsAsync(http, () => SignIn(true), directory, workspace);
        var first = Login();
        var peer = Login();
        var a = await Send(first, AppCapabilityRoutes.FileToken, HttpStatusCode.OK);
        var b = await Send(peer, AppCapabilityRoutes.FileToken, HttpStatusCode.OK);
        await Send(a, list, HttpStatusCode.OK);
        await Send(a, download, HttpStatusCode.Forbidden);
        await Send(a, AppCapabilityRoutes.FileToken, HttpStatusCode.Unauthorized);
        await Send(a, "/logout", HttpStatusCode.Unauthorized);
        await Send(first, "/logout", HttpStatusCode.NoContent);
        await Send(a, list, HttpStatusCode.Unauthorized);
        await Send(first, AppCapabilityRoutes.FileToken, HttpStatusCode.Unauthorized);
        await Send(b, list, HttpStatusCode.OK);
        TestAssert.Assert(probe.Reads == 2, "Unauthorized credential reached the provider.");
        Console.WriteLine("PASS signed list-only file JWT refused read, issuance and logout. Revocation blocked the first login only on the same user, device and workspace.");
        await Send(b, list, HttpStatusCode.Forbidden, expire: true);
        await Send(b, list, HttpStatusCode.Unauthorized);
        TestAssert.Assert(probe.Reads == 3, "Late revocation did not stop subsequent reads.");
        Console.WriteLine("PASS expiry during provider I/O withheld the response and rejected the next request before dispatch.");
        var reader = await Send(Login(), AppCapabilityRoutes.FileToken, HttpStatusCode.OK, includeRead: true);
        await Send(reader, download, HttpStatusCode.OK);
        await Send(reader, download, HttpStatusCode.Forbidden, expire: true);
        TestAssert.Assert(probe.Stream is { CanRead: false } && probe.Reads == 5, "Withheld download stream was not closed.");
        Console.WriteLine("PASS production list and download endpoints, no-store, late expiry suppressed the file and disposed the unexecuted stream.");
        ordinary = true;
        var explorer = Login();
        await Send(explorer, list, HttpStatusCode.OK);
        await Send(explorer, download, HttpStatusCode.OK);
        await Send(explorer, download, HttpStatusCode.Forbidden, expire: true);
        TestAssert.Assert(probe.Stream is { CanRead: false } && probe.Reads == 8, "User stream was not closed.");
        Console.WriteLine("PASS UserExecutionFileService User mode LocalFileService temporary directory listing and exact bytes with signed user and file tokens, both withheld streams closed.");

        using (var large = File.Create(Path.Combine(directory, "large.bin")))
            large.SetLength(2 * UserExecutionFileReads.MaximumChunkBytes);
        var largePath = FileApiRoutes.Download + "?path=" + Uri.EscapeDataString(Path.Combine(directory, "large.bin"));
        foreach (var isUser in new[] { true, false })
        {
            ordinary = isUser;
            var bearer = isUser ? Login() : await Send(Login(), AppCapabilityRoutes.FileToken, HttpStatusCode.OK, includeRead: true);
            using var request = new HttpRequestMessage(HttpMethod.Get, largePath);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            request.Headers.Add("X-End-On-Start", "1");
            try
            {
                using var response = await http.SendAsync(request);
                throw new InvalidOperationException($"Revoked download completed with {response.StatusCode}.");
            }
            catch (HttpRequestException) { } // Kestrel aborts an already started response.
            await Send(bearer, list, HttpStatusCode.Unauthorized);
            TestAssert.Assert(probe.Stream is UserExecutionReadStream { CanRead: false, Position: > 0 and < UserExecutionFileReads.MaximumChunkBytes },
                "Revocation did not stop consumption of the first buffered chunk.");
        }
        Console.WriteLine("PASS user and capability downloads aborted after headers, before consuming the first buffered MiB. New requests returned 401.");
    }

    private static async Task CheckJobsAsync(HttpClient http, Func<string> createLogin, string directory, Workspace workspace)
    {
        var login = createLogin();
        var route = FileApiRoutes.Operations;
        async Task<T?> Call<T>(string bearer, string path, HttpStatusCode expected, object? body = null)
        {
            using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            if (body is not null) request.Content = JsonContent.Create(body, options: RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default);
            using var response = await http.SendAsync(request);
            TestAssert.Assert(response.StatusCode == expected, $"Job {path}: expected {expected}, got {response.StatusCode}");
            if (!response.IsSuccessStatusCode) return default;
            TestAssert.Assert(response.Headers.CacheControl?.NoStore == true, "Cacheable job receipt.");
            return await response.Content.ReadFromJsonAsync<T>(RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default);
        }
        async Task<string> Issue(string app, string scope = FileCapabilityScopes.Manage) =>
            (await Call<FileCapabilityTokenDto>(login, AppCapabilityRoutes.FileToken, HttpStatusCode.OK,
                new IssueFileCapabilityRequest(app, [scope])))!.AccessToken;
        var first = await Issue("files.first");
        var peer = await Issue("files.peer");
        var list = await Issue("files.first", FileCapabilityScopes.List);
        await Call<object>(list, route, HttpStatusCode.Forbidden);
        var source = Path.Combine(directory, "file-probe.txt");
        var destination = Path.Combine(directory, "job-copy.txt");
        await File.WriteAllTextAsync(destination, "old");
        var start = new StartFileOperationRequest(Guid.NewGuid(), FileOperationKind.Copy, [new(source, destination)]);
        await Call<object>(first, route, HttpStatusCode.Forbidden,
            start with { Kind = FileOperationKind.CloudDownload, Cloud = new(Guid.NewGuid(), "fixture") });
        var job = (await Call<FileOperationDto>(first, route, HttpStatusCode.OK, start))!;
        var item = $"{route}/{job.Id}";
        var renewed = await Issue("files.first");
        TestAssert.Assert((await Call<FileOperationDto>(renewed, route, HttpStatusCode.OK, start))!.Id == job.Id,
            "Refreshed file capability duplicated a task.");
        async Task<FileOperationDto> Wait(bool completed)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            while (true)
            {
                var current = (await Call<FileOperationDto>(renewed, item, HttpStatusCode.OK))!;
                if (completed ? current.IsTerminal : current.Issue is not null) return current;
                await Task.Delay(20, timeout.Token);
            }
        }
        var issue = (await Wait(false)).Issue!;
        var decision = new FileOperationDecisionRequest(issue.Id, FileOperationDecision.Replace);
        foreach (var other in new[] { peer, login })
        {
            TestAssert.Assert((await Call<FileOperationDto[]>(other, route, HttpStatusCode.OK))!.Length == 0, "Foreign task listed.");
            await Call<object>(other, item, HttpStatusCode.NotFound);
            await Call<object>(other, item + "/cancel", HttpStatusCode.NotFound, new { });
            await Call<object>(other, item + "/decision", HttpStatusCode.NotFound, decision);
        }
        TestAssert.Assert(await File.ReadAllTextAsync(destination) == "old", "Foreign decision overwrote the file.");
        workspace.ControllerDeviceId = Guid.NewGuid();
        await Call<object>(login, AppCapabilityRoutes.FileToken, HttpStatusCode.Forbidden,
            new IssueFileCapabilityRequest("files.first", [FileCapabilityScopes.Write]));
        await Call<object>(renewed, route, HttpStatusCode.Forbidden, start);
        await Call<object>(renewed, item + "/decision", HttpStatusCode.Forbidden, decision);
        await Call<object>(renewed, item + "/cancel", HttpStatusCode.Forbidden, new { });
        await Call<object>(login, route, HttpStatusCode.Forbidden, start);
        await Call<object>(renewed, FileApiRoutes.Copy, HttpStatusCode.Forbidden, new CopyRequest(source, destination, true));
        TestAssert.Assert((await Wait(false)).Issue?.Id == issue.Id && await File.ReadAllTextAsync(destination) == "old",
            "Controller handoff changed a pending task.");
        Console.WriteLine("PASS live controller handoff denied token issuance, ordinary and delegated submission, copy, decision and cancel. Read remained available.");
        using (var logout = new HttpRequestMessage(HttpMethod.Post, "/logout"))
        {
            logout.Headers.Authorization = new AuthenticationHeaderValue("Bearer", login);
            using var response = await http.SendAsync(logout);
            TestAssert.Assert(response.StatusCode == HttpStatusCode.NoContent, "Logout failed.");
        }
        await Call<object>(renewed, item + "/decision", HttpStatusCode.Unauthorized, decision);
        login = createLogin();
        renewed = await Issue("files.first");
        TestAssert.Assert((await Wait(false)).Issue?.Id == issue.Id, "Pending issue lost during login replacement.");
        await Call<FileOperationDto>(renewed, item + "/decision", HttpStatusCode.OK, decision);
        TestAssert.Assert((await Wait(true)).State == FileOperationState.Completed &&
            await File.ReadAllTextAsync(destination) == "file-probe", "Owner failed to finish its task.");
        Console.WriteLine("PASS file job HTTP: sibling app and ordinary login isolated at list/detail/cancel/decision, manage-only cloud denied, logout invalidated old token, new login resumed one pending copy.");
        await CheckUploadsAsync(http, login, createLogin, directory);
    }

    private static async Task CheckUploadsAsync(HttpClient http, string login, Func<string> createLogin, string directory)
    {
        async Task<HttpResponseMessage> Send(string bearer, HttpMethod method, string path, HttpStatusCode status,
            HttpContent? body = null, long? offset = null)
        {
            using var request = new HttpRequestMessage(method, path) { Content = body };
            request.Headers.Authorization = new("Bearer", bearer);
            if (path == FileApiRoutes.Uploads) request.Headers.Add(FileUploadProtocol.IdempotencyKeyHeader, "same-key");
            if (offset.HasValue) request.Headers.Add(FileUploadProtocol.OffsetHeader, offset.Value.ToString());
            var response = await http.SendAsync(request);
            TestAssert.Assert(response.StatusCode == status, $"Upload {method}: expected {status}, got {response.StatusCode}.");
            TestAssert.Assert(response.Headers.CacheControl?.NoStore == true, "Upload result was cacheable.");
            return response;
        }
        async Task<string> Issue(string name)
        {
            using var result = await Send(login, HttpMethod.Post, AppCapabilityRoutes.FileToken, HttpStatusCode.OK,
                JsonContent.Create(new IssueFileCapabilityRequest(name, [FileCapabilityScopes.List, FileCapabilityScopes.Write])));
            return (await result.Content.ReadFromJsonAsync<FileCapabilityTokenDto>())!.AccessToken;
        }
        async Task<UploadSessionDto> Open(string bearer)
        {
            using var result = await Send(bearer, HttpMethod.Post, FileApiRoutes.Uploads, HttpStatusCode.Created,
                JsonContent.Create(new CreateUploadRequest(directory, "http-resume.bin", 4)));
            return (await result.Content.ReadFromJsonAsync<UploadSessionDto>())!;
        }

        var token = await Issue("transfer.one");
        var peer = await Issue("transfer.two");
        var owner = await Open(token);
        var sibling = await Open(peer);
        TestAssert.Assert(owner.UploadId != sibling.UploadId, "Sibling acquired the original idempotent upload.");
        var item = $"{FileApiRoutes.Uploads}/{owner.UploadId}";
        (await Send(token, HttpMethod.Patch, item, HttpStatusCode.NoContent, new ByteArrayContent([1, 2]), 0)).Dispose();
        foreach (var foreign in new[] { peer, login })
        {
            (await Send(foreign, HttpMethod.Get, item, HttpStatusCode.NotFound)).Dispose();
            (await Send(foreign, HttpMethod.Patch, item, HttpStatusCode.NotFound, new ByteArrayContent([9, 9]), 2)).Dispose();
            (await Send(foreign, HttpMethod.Post, item + "/commit", HttpStatusCode.NotFound, JsonContent.Create(new CommitUploadRequest()))).Dispose();
            (await Send(foreign, HttpMethod.Delete, item, HttpStatusCode.NoContent)).Dispose();
        }
        (await Send(peer, HttpMethod.Delete, $"{FileApiRoutes.Uploads}/{sibling.UploadId}", HttpStatusCode.NoContent)).Dispose();
        login = createLogin();
        using var denied = await Send(token, HttpMethod.Patch, item, HttpStatusCode.Forbidden, new ByteArrayContent([9, 9]), 2);
        var problem = await denied.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        TestAssert.Assert(problem.GetProperty("problemCode").GetString() == FileUploadProblemCodes.ControlRequired,
            "A handoff must identify control loss without requesting elevation.");
        (await Send(token, HttpMethod.Delete, item, HttpStatusCode.Forbidden)).Dispose();
        var resumed = await Issue("transfer.one");
        var pending = await Open(resumed);
        TestAssert.Assert(pending.UploadId == owner.UploadId && pending.Offset == 2, "Upload was lost at controller replacement.");
        using var lookup = await Send(resumed, HttpMethod.Get, item, HttpStatusCode.OK);
        TestAssert.Assert((await lookup.Content.ReadFromJsonAsync<UploadSessionDto>())?.Offset == 2, "Wrong offset.");
        (await Send(resumed, HttpMethod.Patch, item, HttpStatusCode.NoContent, new ByteArrayContent([3, 4]), 2)).Dispose();
        (await Send(resumed, HttpMethod.Post, item + "/commit", HttpStatusCode.Created, JsonContent.Create(new CommitUploadRequest()))).Dispose();
        (await Send(resumed, HttpMethod.Get, item, HttpStatusCode.NotFound)).Dispose();
        TestAssert.Assert(File.ReadAllBytes(Path.Combine(directory, "http-resume.bin")).SequenceEqual(new byte[] { 1, 2, 3, 4 }),
            "Wrong uploaded bytes after login replacement.");
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new ByteArrayContent([1, 2]), "file", "handoff.bin");
        using var lost = await Send(resumed, HttpMethod.Post, FileApiRoutes.Upload + "?path=" + Uri.EscapeDataString(directory),
            HttpStatusCode.Forbidden, multipart);
        TestAssert.Assert((await lost.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>())
            .GetProperty("problemCode").GetString() == FileUploadProblemCodes.ControlRequired &&
            !File.Exists(Path.Combine(directory, "handoff.bin")), "Lost control during multipart parsing.");
        Console.WriteLine("PASS signed upload HTTP: multipart control handoff before publication denied.");
        Console.WriteLine("PASS signed upload HTTP: per-app key, sibling and user GET/PATCH/commit denied, silent foreign DELETE, stale control rejected with file-control-required, same device resumed exact bytes.");
    }

    public class FileProbe : DispatchProxy
    {
        internal Action OnRead = null!;
        internal int Reads;
        internal IFileService Local = null!;
        internal Stream? Stream;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name is nameof(IFileService.CreateStagingFile) or nameof(IFileService.AppendStagingAsync)
                or nameof(IFileService.StagingLength) or nameof(IFileService.DeleteStagingFile) or nameof(IFileService.CommitStagingFile))
                return targetMethod.Invoke(Local, args);
            Interlocked.Increment(ref Reads);
            switch (targetMethod?.Name)
            {
                case nameof(IFileService.GetDirectory):
                    var listing = Local.GetDirectory((string?)args![0]);
                    OnRead();
                    return listing;
                case nameof(IFileService.OpenRead):
                    var opened = Local.OpenRead((string)args![0]!) ?? throw new FileNotFoundException();
                    Stream = opened.Stream;
                    OnRead();
                    return opened;
                default: throw new NotSupportedException();
            }
        }
    }
}

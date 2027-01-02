using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.UserExecution;

internal static class EditorHttpChecks
{
    internal sealed class HostModeFixture : IServerModeResolver
    {
        public ServerMode Mode => ServerMode.User;
        public ServerCapabilitiesDto Describe() => throw new NotSupportedException();
        public bool Supports(ServerHostFeature feature) => true;
    }

    internal sealed class CurrentUser(Guid id) : IUserExecutionContextResolver
    {
        private readonly UserExecutionContext _context = new(id,
            new(OperatingSystem.IsWindows() ? HostPlatformKind.Windows : HostPlatformKind.Linux,
                ServerProcessIdentity.CurrentStableIdentity() ?? throw new InvalidOperationException("Missing process identity"),
                Environment.UserName, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));

        public UserExecutionContext Resolve(ClaimsPrincipal principal) =>
            principal.Identity?.IsAuthenticated == true ? _context : throw new UnauthorizedAccessException();
    }

    public static async Task RunAsync(string? packageDirectory = null)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        var mode = new HostModeFixture();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<IFileService>(sp => new UserExecutionFileService(new LocalFileService(mode),
            new CurrentUser(Guid.NewGuid()), new DisabledUserExecutionTransport(), mode, sp.GetRequiredService<IHttpContextAccessor>(),
            new TestHostFileAuthorizationService(), null!));
        builder.Services.AddAuthentication("fixture").AddCookie("fixture");
        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy(FileAuthorizationPolicies.Read, p => p.RequireAuthenticatedUser());
            options.AddPolicy(FileAuthorizationPolicies.Write, p => p.RequireClaim("write", "yes"));
        });
        await using var app = builder.Build();
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        app.UseAuthentication();
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Headers["X-Test"] != secret)
            {
                ctx.Response.StatusCode = 401;
                return;
            }
            var write = ctx.Request.Headers.ContainsKey("X-ReadOnly") ? "no" : "yes";
            ctx.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("write", write)], "fixture"));
            await next(ctx);
        });
        app.UseAuthorization();
        var installed = packageDirectory is null ? null : new InstalledEditorHttpChecks();
        if (installed is null) FileEndpoints.MapEditorContent(app);
        else FileEndpoints.MapEditorContent(app.MapGroup("").AddEndpointFilter(installed));
        await app.StartAsync();
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(app.Urls.Single())
        };
        client.DefaultRequestHeaders.Add("X-Test", secret);
        var root = OperatingSystem.IsWindows() ? Directory.CreateTempSubdirectory("rk-editor-http-")
            : Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".rk-editor-http-" + Guid.NewGuid().ToString("N")));
        try
        {
            if (installed is not null)
            {
                await installed.RunAsync(packageDirectory!, root, client.BaseAddress.Port, secret);
                return;
            }
            var path = Path.Combine(root.FullName, "test.txt");
            var url = FileApiRoutes.Content + "?path=" + Uri.EscapeDataString(path);
            async Task<string?> Put(byte[] bytes, string? version, HttpStatusCode expected)
            {
                using var response = await client.PutAsJsonAsync(FileApiRoutes.ConditionalContent,
                    new ConditionalFileWriteRequest(path, bytes, version));
                if (response.StatusCode != expected)
                    throw new InvalidOperationException($"Editor HTTP {bytes.Length} expected {expected}, got {response.StatusCode}");
                if (expected == HttpStatusCode.Conflict && !(await response.Content.ReadAsStringAsync()).Contains("text-file-changed"))
                    throw new InvalidOperationException("Missing typed editor conflict");
                if (expected != HttpStatusCode.OK) return null;
                var result = await response.Content.ReadFromJsonAsync<ConditionalFileWriteResult>();
                if (result?.Version != GitTextFileWrite.Version(bytes)) throw new InvalidOperationException("Wrong receipt");
                return result.Version;
            }

            client.DefaultRequestHeaders.Add("X-ReadOnly", "1");
            await Put([], null, HttpStatusCode.Forbidden);
            if (File.Exists(path)) throw new InvalidOperationException("Unauthorized creation");
            client.DefaultRequestHeaders.Remove("X-ReadOnly");
            async Task<byte?> Race(byte value, string? baseline)
            {
                using var response = await client.PutAsJsonAsync(FileApiRoutes.ConditionalContent,
                    new ConditionalFileWriteRequest(path, [value], baseline));
                if (response.StatusCode == HttpStatusCode.Conflict &&
                    (await response.Content.ReadAsStringAsync()).Contains("text-file-changed")) return null;
                response.EnsureSuccessStatusCode();
                var receipt = await response.Content.ReadFromJsonAsync<ConditionalFileWriteResult>();
                if (receipt?.Version != GitTextFileWrite.Version([value]))
                    throw new InvalidOperationException("Racing writer got the wrong receipt");
                return value;
            }
            async Task<string> RacePair(byte first, byte second, string? baseline)
            {
                var results = await Task.WhenAll(Race(first, baseline), Race(second, baseline));
                if (results.Single(value => value.HasValue) is not { } winner
                    || !File.ReadAllBytes(path).SequenceEqual(new byte[] { winner })
                    || root.GetFiles().Length != 1)
                    throw new InvalidOperationException("Missing winner, wrong bytes or abandoned staging file");
                return GitTextFileWrite.Version([winner]);
            }
            for (var round = 0; round < 32; round++)
            {
                await RacePair(1, 2, null);
                File.Delete(path);
            }
            Console.WriteLine("PASS 32 concurrent create pairs, each with one committed receipt, one conflict and no staging file.");
            var created = await RacePair(1, 2, null);
            var replaced = await RacePair(3, 4, created);
            if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
            {
                using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    await Put([9], replaced, HttpStatusCode.Conflict);
                    if (GitTextFileWrite.ReplaceIfVersion(path, [9], replaced))
                        throw new InvalidOperationException("Git editor accepted a busy target");
                }
                if (GitTextFileWrite.Version(File.ReadAllBytes(path)) != replaced)
                    throw new InvalidOperationException("Busy target changed");
                Console.WriteLine("PASS busy target rejected before HTTP and Git editor writes");
            }
            var outside = Path.Combine(root.FullName, "outside.tmp");
            File.WriteAllBytes(outside, [7, 8]);
            File.Move(outside, path, overwrite: true);
            await Put([9], replaced, HttpStatusCode.Conflict);
            if (!File.ReadAllBytes(path).SequenceEqual(new byte[] { 7, 8 }))
                throw new InvalidOperationException("External replacement was overwritten");
            File.Delete(path);
            await Put([9], replaced, HttpStatusCode.NotFound);
            if (File.Exists(path)) throw new InvalidOperationException("Stale save recreated a deleted file");
            Console.WriteLine("PASS editor create and replace races, external replacement and deletion");
            var initial = await Put([], null, HttpStatusCode.OK);
            await Put([1], null, HttpStatusCode.Conflict);
            var version = initial;
            foreach (var size in new[] { 262145, 1048576, ConditionalFileWrite.MaximumBytes })
            {
                var bytes = new byte[size];
                bytes[^1] = 7;
                version = await Put(bytes, version, HttpStatusCode.OK);
                await Put([1], initial, HttpStatusCode.Conflict);
                if (!(await client.GetByteArrayAsync(url)).AsSpan().SequenceEqual(bytes))
                    throw new InvalidOperationException("Stale request changed disk content");
            }
            await Put(new byte[ConditionalFileWrite.MaximumBytes + 1], version, HttpStatusCode.UnprocessableEntity);
            using var tooLarge = new ByteArrayContent(new byte[ConditionalFileWrite.MaximumRequestBytes + 1]);
            tooLarge.Headers.ContentType = new("application/json");
            tooLarge.Headers.ContentLength = ConditionalFileWrite.MaximumRequestBytes + 1;
            // Let Kestrel reject Content-Length before the client writes a body to a closed connection.
            using var limitRequest = new HttpRequestMessage(HttpMethod.Put, FileApiRoutes.ConditionalContent) { Content = tooLarge };
            limitRequest.Headers.ExpectContinue = true;
            using var oversized = await client.SendAsync(limitRequest);
            if (oversized.StatusCode != HttpStatusCode.RequestEntityTooLarge)
                throw new InvalidOperationException($"Expected request limit, got {oversized.StatusCode}");
            if (GitTextFileWrite.Version(await File.ReadAllBytesAsync(path)) != version || root.GetFiles().Length != 1)
                throw new InvalidOperationException("Rejection changed data or left staging files");
            using var ordinary = await client.PutAsync(url, new ByteArrayContent(new byte[ConditionalFileWrite.MaximumBytes]));
            ordinary.EnsureSuccessStatusCode();
            using var excess = await client.PutAsync(url, new ByteArrayContent(new byte[ConditionalFileWrite.MaximumBytes + 1]));
            if (excess.StatusCode != HttpStatusCode.InternalServerError ||
                new FileInfo(path).Length != ConditionalFileWrite.MaximumBytes)
                throw new InvalidOperationException($"Ordinary PUT boundary changed: {excess.StatusCode}");
            Console.WriteLine("PASS editor user-mode loopback: permissions, create, replace, conflicts, 12 MiB, 422, 413, ordinary PUT boundary");
        }
        finally
        {
            await app.StopAsync();
            root.Delete(recursive: true);
        }
    }
}

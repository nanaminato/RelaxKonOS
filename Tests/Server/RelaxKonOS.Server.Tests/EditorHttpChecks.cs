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

    public static async Task RunAsync()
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
        FileEndpoints.MapEditorContent(app);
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
            using var oversized = await client.PutAsync(FileApiRoutes.ConditionalContent, tooLarge);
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

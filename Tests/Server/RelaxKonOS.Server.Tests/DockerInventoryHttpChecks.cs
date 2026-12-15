using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Startup;

internal static class DockerInventoryHttpChecks
{
    internal static async Task RunAsync(ObservationScopeFactory factory, ClaimsPrincipal principal)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        builder.Services.AddAuthorization(AuthenticationServiceRegistration.AddDockerObservationPolicy);
        builder.Services.AddSingleton(factory);
        await using var app = builder.Build();
        app.UseAuthentication();
        app.Use((context, next) =>
        {
            if (context.User.IsInRole("observer")) context.User = principal;
            return next(context);
        });
        app.UseAuthorization();
        bool selected = false, rotate = false;
        var generation = Guid.NewGuid();
        var calls = 0;
        app.MapDockerInventory((scope, _) => Task.FromResult(selected
            ? new DockerReadGrant(scope, generation, "local", "engine") : null), async (grant, ct) =>
        {
            calls++;
            var result = await new DockerEngineObservation(new Reader(), TimeProvider.System).ObserveAsync(grant, ct);
            if (rotate) generation = Guid.NewGuid();
            return result;
        });
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        async Task<HttpResponseMessage> Read(string? role)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, DockerApiRoutes.Inventory);
            if (role != null) request.Headers.Add("X-Test-Role", role);
            return await http.SendAsync(request);
        }
        using var anonymous = await Read(null);
        using var denied = await Read("unknown");
        using var missing = await Read("observer");
        TestAssert.Assert(anonymous.StatusCode == HttpStatusCode.Unauthorized && denied.StatusCode == HttpStatusCode.Forbidden &&
            missing.StatusCode == HttpStatusCode.Forbidden && calls == 0, "Unselected Engine or unauthorized inventory reached reader");
        selected = true;
        using var ok = await Read("observer");
        var result = await ok.Content.ReadFromJsonAsync<DockerInventorySnapshot>(RelaxKonOsJsonOptions.Default);
        var key = result!.Resources.Items.Single().ResourceKey;
        TestAssert.Assert(ok.IsSuccessStatusCode && result.Projects.Items.Single().Value.Members.Single().ContainerRef == key &&
            result.Resources.Summary.Outcome == ObservationOutcome.Partial && result.Projects.Summary.Outcome == ObservationOutcome.Complete,
            "Inventory HTTP projection lost members or collapsed source coverage");
        var json = await ok.Content.ReadAsStringAsync();
        TestAssert.Assert(!json.Contains("private"), "Source path escaped HTTP");
        try
        {
            JsonSerializer.Deserialize<DockerInventorySnapshot>(json.Replace("\"containerRef\":\"" + key, "\"containerRef\":\"other"),
                RelaxKonOsJsonOptions.Default);
            throw new Exception("Broken project association accepted");
        }
        catch (JsonException) { }
        rotate = true;
        using var stale = await Read("observer");
        TestAssert.Assert(stale.StatusCode == HttpStatusCode.Forbidden && calls == 2, "Late Engine response escaped scope");
        Console.WriteLine("PASS Docker inventory HTTP authorization, mixed coverage, membership integrity and late target switch.");
    }

    private sealed class Reader : IDockerInventoryReader
    {
        public Task<string> EngineIdAsync(DockerReadGrant grant, CancellationToken ct) => Task.FromResult("engine");

        public Task<IReadOnlyList<EngineFact>> ReadAsync(DockerReadGrant grant, EngineResourceKind kind, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<EngineFact>>(kind switch
            {
                EngineResourceKind.Container => [new(kind, "api", new string('a', 64), "running", Mounts: [],
                    Compose: new("team", "/private", "private.yml", "api"), ImageId: "sha256:" + new string('b', 64), Ports: [])],
                EngineResourceKind.Volume => throw new DockerReadException("private"),
                _ => []
            });
    }
}

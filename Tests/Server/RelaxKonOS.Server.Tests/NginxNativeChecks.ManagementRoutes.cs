using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using RelaxKonOS.Server.HostMode;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.WebServer;

internal static partial class NginxNativeChecks
{
    internal static async Task ManagementRoutesAsync()
    {
        var builder = WebApplication.CreateBuilder();
        // Materialize the actual endpoints without opening a host ledger or launching Nginx.
        void Register<T>() where T : class =>
            builder.Services.AddSingleton<T>(_ => throw new InvalidOperationException("Unexpected service resolution."));
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var sessions = new DeploymentLogChecks();
        sessions.Configure(builder.Services);
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy(WebServerEndpoints.ReadPolicy, policy => policy.RequireRole("reader"));
            options.AddPolicy(WebServerEndpoints.ManagePolicy, policy => policy.RequireRole("controller"));
        });
        builder.Services.AddSingleton<IServerModeResolver>(new UploadSessionChecks.SystemMode());
        var provider = new FakeWebServerProvider();
        builder.Services.AddSingleton<IWebServerManager>(new WebServerManager([provider]));
        Register<NginxWebServerManager>();
        Register<WebServerMetadataRepository>();
        Register<WebServerOperationStore>();
        Register<IHostElevationSessionStore>();
        await using var app = builder.Build();
        app.UseAuthentication();
        sessions.Attach(app);
        app.UseAuthorization();
        app.MapWebServerEndpoints();
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().ToArray();
        TestAssert.Assert(!endpoints.Any(e => e.RoutePattern.RawText == WebServerApiRoutes.WebServers + "/discover"),
            "Retired Web Server discovery route was registered.");
        var protectedActions = 0;
        foreach (var endpoint in endpoints)
        {
            var path = endpoint.RoutePattern.RawText;
            var method = endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods.Single();
            // Inventory and receipts expose controller-scoped removal evidence.
            var retained = path == WebServerApiRoutes.RetainedInventory
                || path == WebServerApiRoutes.WebServers + WebServerApiRoutes.RetainedReceipt;
            var readOnly = method == "GET" && !retained;
            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).ToArray();
            TestAssert.Assert(endpoint.Metadata.GetMetadata<IAllowAnonymous>() == null
                && policies.Contains(WebServerEndpoints.ReadPolicy)
                && policies.Contains(WebServerEndpoints.ManagePolicy) == !readOnly,
                $"Unexpected workspace policy for {method} {path}.");
            if (!readOnly) protectedActions++;
        }
        TestAssert.Assert(protectedActions == 13 && endpoints.Length == 21,
            "Review authorization for the new Web Server management route set.");

        await app.StartAsync();
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            { BaseAddress = new Uri(app.Urls.Single()) };
        client.DefaultRequestHeaders.Add("X-Test-Role", "reader");
        var calls = 0;
        provider.DuringDiscovery = () => calls++;
        using var retired = await client.PostAsync(WebServerApiRoutes.WebServers + "/discover", null);
        TestAssert.Assert(retired.StatusCode == HttpStatusCode.MethodNotAllowed && calls == 0,
            "Removed management discovery POST reached a provider.");
        using var inventory = await client.GetAsync(WebServerApiRoutes.WebServers);
        TestAssert.Assert(inventory.StatusCode == HttpStatusCode.OK && inventory.Headers.CacheControl?.NoStore == true &&
            (await inventory.Content.ReadFromJsonAsync<WebServerDto[]>(RelaxKonOsJsonOptions.Default))?.Single().Id == provider.Instance.Id &&
            calls == 1, "GET must observe the provider once without caching.");
        provider.DuringDiscovery = sessions.RevokeRegular;
        using var stale = await client.GetAsync(WebServerApiRoutes.WebServers);
        TestAssert.Assert(stale.StatusCode == HttpStatusCode.Forbidden &&
            !(await stale.Content.ReadAsStringAsync()).Contains(provider.Instance.Id, StringComparison.Ordinal),
            "The inventory escaped after revocation during enumeration.");
        Console.WriteLine("PASS Web Server collection GET 200 no-store, retired POST 405 with zero provider calls, revoked inventory 403.");
    }
}

using Microsoft.AspNetCore.Authorization;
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
        Register<IWebServerManager>();
        Register<NginxWebServerManager>();
        Register<WebServerMetadataRepository>();
        Register<WebServerOperationStore>();
        Register<IHostElevationSessionStore>();
        await using var app = builder.Build();
        app.MapWebServerEndpoints();
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().ToArray();
        var protectedActions = 0;
        foreach (var endpoint in endpoints)
        {
            var path = endpoint.RoutePattern.RawText;
            var method = endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods.Single();
            // Inventory and receipts expose controller-scoped removal evidence.
            var retained = path == WebServerApiRoutes.RetainedInventory
                || path == WebServerApiRoutes.WebServers + WebServerApiRoutes.RetainedReceipt;
            var readOnly = method == "GET" && !retained || method == "POST" && path == WebServerApiRoutes.Discover;
            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).ToArray();
            TestAssert.Assert(endpoint.Metadata.GetMetadata<IAllowAnonymous>() == null
                && policies.Contains(WebServerEndpoints.ReadPolicy)
                && policies.Contains(WebServerEndpoints.ManagePolicy) == !readOnly,
                $"Unexpected workspace policy for {method} {path}.");
            if (!readOnly) protectedActions++;
        }
        TestAssert.Assert(protectedActions == 13 && endpoints.Length == 22,
            "Review authorization for the new Web Server management route set.");
    }
}

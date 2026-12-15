using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    private sealed class FixtureAuthority(NginxReviewContext context) : INginxReviewAuthority
    {
        internal int Calls;
        internal bool Drift;
        public Task<NginxReviewContext?> AuthorizeAsync(ObservationScope scope, string instanceRef,
            SiteChangeIntent intent, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<NginxReviewContext?>(Drift ? context with { PlanStamp = Guid.NewGuid().ToString() } : context);
        }
    }

    private static async Task HttpAsync(NginxReadSession api, ClaimsPrincipal user, string reference, string root,
        NginxPreviewSession preview, FixtureAuthority authority)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IServerModeResolver>(new UploadSessionChecks.SystemMode());
        builder.Services.AddSingleton(api);
        builder.Services.AddSingleton(preview);
        await using var app = builder.Build();
        app.Use(async (context, next) => { context.User = user; await next(); });
        app.UseAuthorization();
        app.MapNginxReads();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var json = RelaxKonOsJsonOptions.Default;
        using var discovered = await client.PostAsync(WebServerApiRoutes.Discover, null);
        discovered.EnsureSuccessStatusCode();
        var raw = await discovered.Content.ReadAsStringAsync();
        var inventory = JsonSerializer.Deserialize<Observation<WebServerInstanceItem>>(raw, json)!;
        var list = await client.GetFromJsonAsync<Observation<WebServerInstanceItem>>(WebServerApiRoutes.WebServers, json);
        var detail = await client.GetFromJsonAsync<Observation<WebServerInstanceItem>>(
            WebServerApiRoutes.ById.Replace("{id}", reference), json);
        TestAssert.Assert(!raw.Contains(Path.GetFileName(root), StringComparison.Ordinal)
            && inventory.Items.Single().InstanceRef == reference && list!.Items.Single().InstanceRef == reference
            && detail!.Items.Single().InstanceRef == reference, "HTTP discovery, list and detail use the same private reference.");
        var sitesRoute = WebServerApiRoutes.Sites.Replace("{id}", reference);
        var sites = await client.GetFromJsonAsync<Observation<WebServerSiteItem>>(sitesRoute, json);
        TestAssert.Assert(sites!.Summary.Outcome == ObservationOutcome.Complete
            && sites.Items.Single().Listeners.Single().Value == "8000", "HTTP finds native listeners without platform metadata.");
        using var obsolete = await client.GetAsync(WebServerApiRoutes.Sites.Replace("{id}", new string('a', 32)));
        using var write = await client.PostAsync(sitesRoute, null);
        TestAssert.Assert(obsolete.StatusCode == HttpStatusCode.NotFound && write.StatusCode == HttpStatusCode.MethodNotAllowed,
            "Old executable identifiers and unreviewed writes cannot enter the isolated reader.");
        var identity = (ClaimsIdentity)user.Identity!;
        var row = sites.Items.Single();
        var intent = new SiteChangeIntent(SiteChangeKind.Update, row.Revision, row.SiteRef,
            Changes: [new(row.Listeners.Single().FieldRef, SiteFieldKind.ListenPort, Port: 8010)]);
        TestAssert.Assert(await preview.PreviewAsync(reference, intent, user, default)
            is Microsoft.AspNetCore.Http.HttpResults.ForbidHttpResult && authority.Calls == 0,
            "Read-only access never reaches the host-wide inventory.");
        var writeClaim = new Claim("write", "true");
        identity.AddClaim(writeClaim);
        var route = WebServerApiRoutes.SitePreview.Replace("{id}", reference);
        using var response = await client.PostAsJsonAsync(route, intent, json);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<SiteChangePreview>(json);
        TestAssert.Assert(result?.Differences is [{ Before: "8000", After: "8010" }] && authority.Calls == 2,
            "HTTP preview reauthorizes the complete plan.");
        authority.Drift = true;
        using var drift = await client.PostAsJsonAsync(route, intent, json);
        identity.RemoveClaim(identity.FindFirst("write")!);
        TestAssert.Assert(drift.StatusCode == HttpStatusCode.Conflict
            && await File.ReadAllTextAsync(Path.Combine(root, "conf", "nginx.conf")) == "http { server { listen 8000; } }",
            "A changed authorization plan invalidates preview without changing the entry.");
        var workspace = identity.FindFirst("workspace_id")!;
        identity.RemoveClaim(workspace);
        identity.AddClaim(new("workspace_id", Guid.NewGuid().ToString()));
        try
        {
            using var other = await client.GetAsync(sitesRoute);
            TestAssert.Assert(other.StatusCode == HttpStatusCode.NotFound, "The HTTP reader never reuses another workspace's reference.");
        }
        finally
        {
            identity.RemoveClaim(identity.FindFirst("workspace_id")!);
            identity.AddClaim(workspace);
        }
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Tunnels;

internal static class FrpcHttpChecks
{
    internal static async Task RunAsync(ObservationScopeFactory scopes, ClaimsPrincipal principal)
    {
        var scope = await scopes.CreateAsync(principal, ObservationPolicy.Tunnels, default)
            ?? throw new Exception("Missing test scope");
        var target = new FrpcTarget(FrpcOwner.ServerChild, Guid.NewGuid().ToString("N"));
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        builder.Services.AddAuthorization(options => AuthenticationServiceRegistration.AddWorkspacePolicies(options, (_, _) => true));
        builder.Services.AddSingleton(scopes);
        builder.Services.AddSingleton(new FrpcObserver(new FrpcObservationChecks()));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddScoped<FrpcAccessStore>();
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        builder.Services.AddDbContext<RelaxKonOsDbContext>(options => options.UseSqlite(connection));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.Use((context, next) =>
        {
            if (context.User.IsInRole("observer")) context.User = principal;
            else if (context.User.IsInRole("controller"))
            {
                var identity = new ClaimsIdentity(principal.Identity!);
                identity.AddClaim(new("role", "controller"));
                context.User = new ClaimsPrincipal(identity);
            }
            return next(context);
        });
        app.UseAuthorization();
        app.MapFrpcObservation();
        await using var setup = app.Services.CreateAsyncScope();
        var db = setup.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>();
        await db.Database.EnsureCreatedAsync();
        var store = setup.ServiceProvider.GetRequiredService<FrpcAccessStore>();
        await store.ProvisionAsync(default);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        async Task<string> Send(string route, HttpStatusCode status, string? role = "observer", object? payload = null)
        {
            using var message = new HttpRequestMessage(payload == null ? HttpMethod.Get : HttpMethod.Post, route);
            if (role != null) message.Headers.Add("X-Test-Role", role);
            if (payload != null) message.Content = JsonContent.Create(payload, options: RelaxKonOsJsonOptions.Default);
            using var response = await client.SendAsync(message);
            var body = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != status || response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore != true ||
                body.Contains(target.Service) || body.Contains("private") || body.Contains("example.test"))
                throw new Exception($"Unexpected frpc response {response.StatusCode}, expected {status}");
            return body;
        }
        async Task<Observation<FrpcInstanceDto>> List(string role = "observer") =>
            JsonSerializer.Deserialize<Observation<FrpcInstanceDto>>(await Send(TunnelApiRoutes.Instances,
                HttpStatusCode.OK, role), RelaxKonOsJsonOptions.Default)!;

        await Send(TunnelApiRoutes.Instances, HttpStatusCode.Unauthorized, null);
        await Send(TunnelApiRoutes.Instances, HttpStatusCode.Forbidden, "guest");
        await Send(TunnelApiRoutes.Instances + "?service=private", HttpStatusCode.BadRequest);
        if ((await List()).Items.Count != 0) throw new Exception("Unassigned services disclosed");
        var generation = await store.AssignAsync(scope, new(scope, target, FrpcAccess.Read | FrpcAccess.Bind,
            DateTimeOffset.UtcNow.AddHours(1)), (_, _, _) => Task.FromResult(true), default)
            ?? throw new Exception("Missing grant");
        var item = (await List()).Items.Single();
        if (item.Bind.Availability != ActionAvailability.Denied || item.Binding != null ||
            (await List("controller")).Items.Single().Bind.Availability != ActionAvailability.RequiresConfirmation)
            throw new Exception("FRP action permission mismatch");
        var detail = TunnelApiRoutes.InstanceProxies.Replace("{instanceRef}", item.InstanceRef);
        var view = JsonSerializer.Deserialize<FrpcProxyView>(await Send(detail, HttpStatusCode.OK), RelaxKonOsJsonOptions.Default);
        if (view?.ServerPort != 7000 || view.InstanceRef != item.InstanceRef) throw new Exception("Missing proxy details");
        if (await Send(TunnelApiRoutes.Drafts, HttpStatusCode.OK) != "[]") throw new Exception("Synthetic draft");
        var draft = new TunnelServerProfile { Id = Guid.NewGuid(), UserId = scope.SubjectId.ToString("D"),
            Name = "edge", Revision = 1, Host = "private.example.test", ExternalExecutablePath = "/private" };
        db.TunnelServerProfiles.AddRange(draft, new TunnelServerProfile { Id = Guid.NewGuid(), UserId = "other", Name = "private" });
        await db.SaveChangesAsync();
        var drafts = JsonSerializer.Deserialize<FrpcDraftDto[]>(await Send(TunnelApiRoutes.Drafts, HttpStatusCode.OK),
            RelaxKonOsJsonOptions.Default)!;
        if (drafts.Single().Id != draft.Id) throw new Exception("Draft ownership mismatch");
        var bind = new BindFrpcProfileRequest(item.InstanceRef, item.Revision, draft.Id, draft.Revision);
        await Send(TunnelApiRoutes.Bind, HttpStatusCode.Forbidden, "observer", bind);
        await Send(TunnelApiRoutes.Bind, HttpStatusCode.BadRequest, "controller", new { bind, token = "private" });
        await Send(TunnelApiRoutes.Bind, HttpStatusCode.Conflict, "controller", bind with { ProfileRevision = 2 });
        var receipt = JsonSerializer.Deserialize<FrpcBindingReceipt>(await Send(TunnelApiRoutes.Bind, HttpStatusCode.OK,
            "controller", bind), RelaxKonOsJsonOptions.Default)!;
        if (receipt.InstanceRef != item.InstanceRef || receipt.Removed || receipt.ProfileId != draft.Id ||
            receipt.ProfileRevision != draft.Revision) throw new Exception("Wrong binding receipt");
        var linked = new FrpcBindingDto(receipt.BindingId, draft.Id, draft.Revision);
        if ((await List()).Items.Single().Binding != linked ||
            (await List("controller")).Items.Single().Unbind.Availability != ActionAvailability.RequiresConfirmation)
            throw new Exception("Missing binding");
        var forged = item.InstanceRef[..^1] + (item.InstanceRef[^1] == '0' ? '1' : '0');
        await Send(TunnelApiRoutes.Unbind, HttpStatusCode.Forbidden, "controller", new UnbindFrpcProfileRequest(forged, linked.Id));
        if ((await List()).Items.Single().Binding != linked) throw new Exception("Tampered reference removed binding");
        var removed = JsonSerializer.Deserialize<FrpcBindingReceipt>(await Send(TunnelApiRoutes.Unbind, HttpStatusCode.OK,
            "controller", new UnbindFrpcProfileRequest(item.InstanceRef, linked.Id)), RelaxKonOsJsonOptions.Default);
        if (removed != new FrpcBindingReceipt(item.InstanceRef, linked.Id, true, null, null)) throw new Exception("Wrong unlink receipt");
        if ((await List()).Items.Single().Binding != null) throw new Exception("Binding not removed");
        if (!await store.RevokeAsync(scope, scope, target, generation, (_, _, _, _) => Task.FromResult(true), default))
            throw new Exception("Revoke failed");
        await Send(detail, HttpStatusCode.Forbidden);
        if ((await List()).Items.Count != 0) throw new Exception("Revoked target visible");
        Console.WriteLine("PASS frpc HTTP empty drafts, scoped inventory, detail, explicit bind/unbind, withdrawal and privacy.");
    }
}

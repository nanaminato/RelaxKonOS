using System.Text;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    private sealed class ReviewClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal static async Task ReviewAsync()
    {
        var clock = new ReviewClock();
        var presenter = new NginxSiteObservation(clock);
        var planner = new NginxChangePlanner(presenter, clock);
        var source = new Fixtures();
        var user = Guid.NewGuid();
        var scope = new ObservationScope("machine", user, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null,
            ObservationPolicy.Nginx, new(user, new(default, "uid", "name", "home")));
        var instance = new NginxInstance("service", source.Resolve("."), source.Resolve("nginx.conf"), [], false);
        const string file = "http {\nserver { listen 80; server_name one.example; }\nserver { listen 80; server_name two.example; }\n}";
        source.Files["nginx.conf"] = file;
        var graph = await new NginxConfigurationReader(source, clock).ReadGraphAsync(instance.Stamp, instance.Entry, default);
        var rows = presenter.Project(scope, instance, graph, default).Items;
        var row = rows[0];
        var folder = Directory.CreateTempSubdirectory("review-root-");
        try
        {
            var grant = new NginxEditGrant("plan", new HashSet<string> { "nginx.conf" },
                id => id == "approved" ? folder.FullName : null, _ => false, _ => true);
            Task<NginxPlannedChange> Plan(SiteChangeIntent intent, string? token = null) =>
                planner.PlanAsync(scope, instance, source, grant, intent, token, default);
            var update = new SiteChangeIntent(SiteChangeKind.Update, row.Revision, row.SiteRef, Changes:
                [new(row.Names[0].FieldRef, SiteFieldKind.ServerName, Name: "new.example")]);
            var json = RelaxKonOsJsonOptions.Default;
            var wire = JsonSerializer.Serialize(update, json);
            var preview = await Plan(JsonSerializer.Deserialize<SiteChangeIntent>(wire, json)!);
            var token = preview.Preview.ReviewId;
            var replay = await Plan(update, token);
            TestAssert.Assert(preview.Preview is { FirstLine: 2, LastLine: 2 }
                && preview.Patch.Candidate.Span.SequenceEqual(replay.Patch.Candidate.Span)
                && !JsonSerializer.Serialize(preview.Preview, json).Contains("one.example")
                && source.Files["nginx.conf"] == file, "Review is redacted, replayable and side-effect free.");
            async Task Reject(SiteChangeIntent intent, string? review = null)
            {
                try { await Plan(intent, review); }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException or UnauthorizedAccessException) { return; }
                throw new Exception("A changed or unauthorized review was accepted.");
            }
            await Reject(update with { Changes = [new(rows[1].Names[0].FieldRef, SiteFieldKind.ServerName, Name: "other.example")] });
            await Reject(update with { Changes = [new(row.Names[0].FieldRef, SiteFieldKind.ServerName, Name: "two.example")] });
            await Reject(update with { Changes = [new(row.Listeners[0].FieldRef, SiteFieldKind.ListenPort, Port: 8080)] }, token);
            await Reject(update with { Changes = [update.Changes![0], update.Changes[0]] });
            grant = grant with { Stamp = "different" };
            await Reject(update, token);
            grant = grant with { Stamp = "plan" };
            var deletion = new SiteChangeIntent(SiteChangeKind.Delete, row.Revision, row.SiteRef);
            var deleted = await Plan(deletion);
            TestAssert.Assert(!Encoding.UTF8.GetString(deleted.Patch.Candidate.Span).Contains("one.example"),
                "Delete preview removes the exact site only.");
            grant = grant with { MayDelete = _ => false };
            await Reject(deletion);
            var creation = new SiteChangeIntent(SiteChangeKind.Create, row.Revision,
                CreateTargetRef: presenter.CreateTarget(scope, instance, graph.Revision!),
                NewSite: new("three.example", 8080, "approved"));
            TestAssert.Assert((await Plan(creation)).Patch.Parsed.Directives.Single().Block!.Count == 3,
                "Creation requires a unique target and server-resolved directory.");
            await Reject(creation with { NewSite = new("three.example", 8080, folder.FullName) });
            source.Files["nginx.conf"] += " # drift";
            await Reject(update, token);
            source.Files["nginx.conf"] = file;
            clock.Now = clock.Now.AddMinutes(5);
            await Reject(update, token);
        }
        finally { folder.Delete(); }
    }
}

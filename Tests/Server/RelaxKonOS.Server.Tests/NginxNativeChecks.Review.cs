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
        var process = new NginxLaunch(NginxEvidenceKind.MasterProcess, "unit", "1", source.Resolve("nginx"),
            null, source.Resolve("."), source.Resolve("nginx.conf"), []);
        var instance = new NginxInstance("service", source.Resolve("."), source.Resolve("nginx.conf"), [process], false);
        const string file = "http {\nserver { listen 80; server_name one.example; }\nserver { listen 80; server_name two.example; }\n}";
        source.Files["nginx.conf"] = file;
        var graph = await new NginxConfigurationReader(source, clock).ReadGraphAsync(instance.Stamp, instance.Entry, default);
        var rows = presenter.Project(scope, instance, graph, default).Items;
        var row = rows[0];
        var folder = Directory.CreateTempSubdirectory("review-root-");
        try
        {
            var inventory = new Observation<NginxInstance>(ObservationSummary.Create(clock.GetUtcNow(),
                [new("nginx.instances", ObservationSourceStatus.Succeeded, [])]), [instance]);
            var graphs = new Dictionary<string, NginxGraph> { [instance.Stamp] = graph };
            var coverage = NginxFileCoverage.Build(inventory, graphs, instance, default)!;
            var check = new NginxRouteCheck("one.example", 80, "/", "127.0.0.1", false,
                new(200, new string('a', 64), null), new(404, new string('b', 64), null));
            var directoryRef = "nd_" + new string('a', 64);
            var grant = new NginxEditGrant("plan", coverage, true, [check],
                new Dictionary<string, NginxDirectoryBinding>
                {
                    [directoryRef] = new(folder.FullName, "identity", clock.Now.AddMinutes(10))
                }, _ => false, _ => true);
            Task<NginxPlannedChange> Plan(SiteChangeIntent intent, string? token = null) =>
                planner.PlanAsync(scope, instance, source, grant, intent, token, default);
            var update = new SiteChangeIntent(SiteChangeKind.Update, row.Revision, row.SiteRef, Changes:
                [new(row.Names[0].FieldRef, SiteFieldKind.ServerName, Name: "new.example")]);
            var json = RelaxKonOsJsonOptions.Default;
            var wire = JsonSerializer.Serialize(update, json);
            var preview = await Plan(JsonSerializer.Deserialize<SiteChangeIntent>(wire, json)!);
            var token = preview.Preview.ReviewId;
            var replay = await Plan(update, token);
            await TransactionsAsync(presenter.InstanceRef(scope, instance), update, preview, id => Plan(update, id));
            TestAssert.Assert(preview.Preview is { FirstLine: 2, LastLine: 2 }
                && preview.Patch.Candidate.Span.SequenceEqual(replay.Patch.Candidate.Span)
                && preview.Preview.RequiresReload
                && preview.Preview.Differences is [{ Before: "one.example", After: "new.example", Redacted: false }]
                && !JsonSerializer.Serialize(preview.Preview, json).Contains("nginx.conf")
                && source.Files["nginx.conf"] == file, "Review is redacted, replayable and side-effect free.");
            async Task Reject(SiteChangeIntent intent, string? review = null)
            {
                try { await Plan(intent, review); }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException or UnauthorizedAccessException) { return; }
                throw new Exception("A changed or unauthorized review was accepted.");
            }
            var tlsFile = """
                http { server { listen 127.0.0.1:18443 ssl; server_name one.example;
                    ssl_certificate "/tls/primary.pem"; # preserve this comment
                    ssl_certificate_key '/tls/primary.key';
                    root /www;
                } }
                """;
            source.Files["nginx.conf"] = tlsFile;
            var secure = await new NginxConfigurationReader(source, clock).ReadGraphAsync(instance.Stamp, instance.Entry, default);
            var writer = new NginxSiteWriter(presenter.Session(scope), clock);
            var tls = writer.Project(instance, secure, default).Items.Single();
            var certificate = new SiteFieldPatch(writer.CertificateRef(tls.SiteRef, grant.Stamp),
                SiteFieldKind.Certificate, CertificateSlot: "alternate");
            var change = new SiteChangeIntent(SiteChangeKind.Update, tls.Revision, tls.SiteRef, Changes: [certificate]);
            var saved = grant;
            var route = check with { CertificateOnly = true, Port = 18443,
                Before = check.Before with { CertificateHash = new string('1',64) },
                After = check.Before with { CertificateHash = new string('2',64) } };
            grant = grant with { VerifiedTlsRevision = secure.Revision, Checks = [route],
                Coverage = NginxFileCoverage.Build(inventory, new Dictionary<string,NginxGraph> { [instance.Stamp] = secure }, instance, default)! };
            await Reject(change);
            var hostPatch = new SiteFieldPatch(tls.Names.Single().FieldRef, SiteFieldKind.ServerName, Name: "next.example");
            var portPatch = new SiteFieldPatch(tls.Listeners.Single().FieldRef, SiteFieldKind.ListenPort, Port: 18444);
            var combined = change with { Changes = [hostPatch, portPatch] };
            TestAssert.Assert(combined.IsStaticUpdate() && !(combined with { Changes = [portPatch, hostPatch] }).IsStaticUpdate()
                && !(combined with { Changes = [hostPatch, certificate] }).IsStaticUpdate()
                && !(combined with { Changes = [hostPatch, portPatch, certificate] }).IsStaticUpdate(),
                "Only ordered name and port pairs are reviewable together.");
            var certGrant = grant;
            var oldRoute = route with { CertificateOnly = false, After = route.After with { BodyHash = new string('9', 64) } };
            grant = grant with { Checks = [oldRoute, oldRoute with { Host = "next.example", Port = 18444,
                Before = oldRoute.After, After = oldRoute.Before }] };
            var pair = await Plan(combined);
            TestAssert.Assert(pair.Preview.Differences is [{ Field: "ServerName", After: "next.example" },
                { Field: "ListenPort", After: "127.0.0.1:18444" }] &&
                Encoding.UTF8.GetString(pair.Patch.Candidate.Span) == tlsFile.Replace("one.example", "next.example").Replace("18443", "18444"),
                "Joint TLS review changed unrelated bytes.");
            await Reject(combined with { Changes = [hostPatch] }, pair.Preview.ReviewId);
            await Reject(combined with { Changes = [hostPatch, portPatch with { Port = 18445 }] }, pair.Preview.ReviewId);
            await Reject(combined with { Changes = [portPatch, hostPatch] });
            Console.WriteLine("PASS TLS name and port review binds both edits to one token and preserves all unrelated bytes.");
            grant = certGrant;
            grant = grant with { Certificate = new(tls.SiteRef, "primary", "alternate",
                "/tls/primary.pem", "/tls/primary.key", "/tls/alternate.pem", "/tls/alternate.key") };
            var reviewed = await Plan(change);
            var reviewedWire = JsonSerializer.Serialize(reviewed.Preview, json);
            TestAssert.Assert(!reviewedWire.Contains("/tls/") && JsonSerializer.Deserialize<SiteChangePreview>(reviewedWire, json)!
                .Differences is [{ Field: "Certificate", Before: "primary", After: "alternate" }] &&
                Encoding.UTF8.GetString(reviewed.Patch.Candidate.Span) == tlsFile.Replace("/tls/primary.", "/tls/alternate."),
                "TLS review must replace exactly both tokens and show only the local slots.");
            await Plan(change, reviewed.Preview.ReviewId);
            await Reject(change with { Changes = [certificate with { CertificateSlot = "primary" }] });
            await Reject(change with { Changes = [certificate with { FieldRef = tls.Listeners.Single().FieldRef }] });
            await Reject(change with { Changes = [certificate with { CertificateSlot = "/tls/alternate.key" }] });
            await Reject(change with { Changes = [certificate with { Name = "other.example" }] });
            grant = grant with { Stamp = "different" };
            await Reject(change, reviewed.Preview.ReviewId);
            source.Files["nginx.conf"] = file;
            grant = saved;
            await Reject(update with { Changes = [new(rows[1].Names[0].FieldRef, SiteFieldKind.ServerName, Name: "other.example")] });
            await Reject(update with { Changes = [new(row.Names[0].FieldRef, SiteFieldKind.ServerName, Name: "two.example")] });
            await Reject(update with { Changes = [new(row.Listeners[0].FieldRef, SiteFieldKind.ListenPort, Port: 8080)] }, token);
            await Reject(update with { Changes = [update.Changes![0], update.Changes[0]] });
            grant = grant with { Checks = [] };
            await Reject(update);
            grant = grant with { Checks = [check with { Port = 9000 }] };
            await Reject(update, token);
            grant = grant with { RequiresReload = false, Checks = [] };
            await Reject(update);
            instance = instance with { Evidence = [] };
            await Reject(update);
            instance = instance with { Evidence = [process with { Kind = NginxEvidenceKind.StoppedService }] };
            await TransactionsAsync(presenter.InstanceRef(scope, instance), update, await Plan(update), id => Plan(update, id));
            await Reject(update, token);
            instance = instance with { Evidence = [process] };
            var second = instance with { Stamp = "second" };
            var both = inventory with { Items = [instance, second] };
            TestAssert.Assert(NginxFileCoverage.Build(both, graphs, instance, default) == null,
                "Missing graphs prevent exclusive access.");
            graphs.Add(second.Stamp, await new NginxConfigurationReader(source, clock)
                .ReadGraphAsync(second.Stamp, second.Entry, default));
            grant = grant with { RequiresReload = true, Checks = [check], Coverage = NginxFileCoverage.Build(both, graphs, instance, default)! };
            await Reject(update);
            grant = grant with { Coverage = coverage, Stamp = "different" };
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
                NewSite: new("three.example", 8080, directoryRef));
            var created = await Plan(creation);
            TestAssert.Assert(created.Patch.Parsed.Directives.Single().Block!.Count == 3
                && created.Preview.Differences.Last() is { Redacted: true, After: null }
                && !JsonSerializer.Serialize(created.Preview, json).Contains(folder.Name),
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

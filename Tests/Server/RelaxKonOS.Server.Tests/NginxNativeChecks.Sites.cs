using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    private static void ReceiptStages()
    {
        var id = Guid.NewGuid();
        var count = 0;
        void Check(SiteChangeOutcome outcome, string stage, bool? switched, bool? valid, bool? reload, bool? probe)
        {
            var expected = new SiteChangeResult(id, outcome, stage, switched, valid, reload, probe,
                outcome != SiteChangeOutcome.InProgress);
            SiteChangeResult? Decode(SiteChangeResult row) =>
                JsonSerializer.Deserialize<SiteChangeResult>(JsonSerializer.Serialize(row));
            TestAssert.Assert(Decode(expected) == expected, "Valid site checkpoint rejected.");
            foreach (var wrong in new[] { expected with { Stage = "Unknown" }, expected with { RefreshRequired = !expected.RefreshRequired },
                         expected with { ProbePassed = probe == true ? false : true } })
            {
                try { Decode(wrong); throw new Exception("Contradictory site checkpoint accepted."); }
                catch (JsonException) { }
            }
            count++;
        }
        Check(SiteChangeOutcome.Verified, "Verified", true, true, true, true);
        Check(SiteChangeOutcome.DiskVerified, "DiskVerified", true, true, null, null);
        Check(SiteChangeOutcome.Rejected, "Rejected", null, null, null, null);
        Check(SiteChangeOutcome.Rejected, "Rejected", false, null, null, null);
        Check(SiteChangeOutcome.Conflict, "Conflict", false, null, null, null);
        Check(SiteChangeOutcome.ValidationFailed, "ValidationFailed", false, false, null, null);
        Check(SiteChangeOutcome.Unconfirmed, "Unconfirmed", null, null, null, null);
        Check(SiteChangeOutcome.RecoveryRequired, "RecoveryRequired", null, null, null, null);
        Check(SiteChangeOutcome.InProgress, "Preparing", null, null, null, null);
        void Checkpoint(string stage, bool? switched, bool? valid, bool? reload, bool? probe)
        {
            Check(SiteChangeOutcome.InProgress, stage, switched, valid, reload, probe);
            Check(stage is "Switching" or "Reloading" or "RestoringService"
                ? SiteChangeOutcome.Unconfirmed : SiteChangeOutcome.RecoveryRequired, stage, switched, valid, reload, probe);
        }
        Checkpoint("Switching", null, null, null, null);
        Checkpoint("Switched", true, null, null, null);
        Checkpoint("Reloading", true, true, null, null);
        Checkpoint("Reloaded", true, true, true, null);
        foreach (var (valid, reload, probe) in new (bool, bool?, bool?)[] { (false, null, null), (true, false, null), (true, true, false) })
        {
            Check(SiteChangeOutcome.Restored, "Restored", true, valid, reload, probe);
            foreach (var stage in new[] { "Restoring", "RestoredDisk", "RestoringService" })
                Checkpoint(stage, true, valid, reload, probe);
        }
        Console.WriteLine($"PASS {count} native site checkpoints, invalid stage, refresh and probe evidence refused for each.");
    }

    internal static async Task SitesAsync()
    {
        ReceiptStages();
        foreach (var outcome in new[] { SiteChangeOutcome.ReconciledCandidate, SiteChangeOutcome.ReconciledOriginal })
        {
            var receipt = new SiteChangeResult(Guid.NewGuid(), outcome, outcome.ToString(), null, true, null, true, true);
            SiteChangeResult? Roundtrip(SiteChangeResult value) =>
                JsonSerializer.Deserialize<SiteChangeResult>(JsonSerializer.Serialize(value));
            TestAssert.Assert(Roundtrip(receipt) == receipt && Roundtrip(receipt with { ProbePassed = null })?.Outcome == outcome,
                "Online and stopped reconciliation evidence must survive the wire.");
            foreach (var invalid in new[] { receipt with { Stage = "Verified" }, receipt with { Switched = false },
                receipt with { ReloadConfirmed = true }, receipt with { ValidationPassed = null },
                receipt with { ProbePassed = false }, receipt with { RefreshRequired = false } })
            {
                try
                {
                    Roundtrip(invalid);
                    throw new InvalidOperationException("Reconciliation accepted an unsupported historical claim.");
                }
                catch (JsonException) { }
            }
        }
        var source = new Fixtures();
        source.Files["nginx.conf"] = """
            stream { server { listen 123; } }
            mail { server { listen 456; } }
            http {
                upstream backend { server 127.0.0.1:9090; }
                root /inherited;
                include sites.conf;
                server { listen 8080; root /own; location / { proxy_pass http://backend; } }
                server { listen 443 ssl; server_name ~^foo; location ~ abc { return 404; } }
            }
            """;
        source.Files["sites.conf"] = """
            server { server_name duplicate.example a.example; include tls.conf; }
            server { server_name duplicate.example; include tls.conf; }
            """;
        source.Files["tls.conf"] = "listen [::]:443 ssl; listen 443 ssl;";
        var reader = new NginxConfigurationReader(source, TimeProvider.System);
        async Task<NginxSiteProjection> Project() =>
            NginxSiteProjection.From(await reader.ReadGraphAsync("fixture", source.Resolve("nginx.conf"), default), default);
        var view = await Project();
        TestAssert.Assert(view.Outcome == ObservationOutcome.Complete && view.Sites.Count == 4,
            "Only server blocks directly under http are sites.");
        var first = view.Sites[0];
        TestAssert.Assert(first.Names.Single().Directive.Arguments.Count == 2 && first.Listeners.Count == 2
            && first.Listeners[0].Directive.Arguments[0].Value == "[::]:443" && first.ExplicitTls
            && first.InheritedRoots.Single().Origin.Identity == "nginx.conf"
            && first.Listeners[0].Origin.Identity == "tls.conf" && first.ReadOnlyReasons.Contains("nginx.included_fields"),
            "Listeners and names are independent, with TLS and inheritance provenance.");
        TestAssert.Assert(view.Sites[2] is { Names.Count: 0, Locations.Count: 1, InheritedRoots.Count: 0, ReadOnlyReasons.Count: 0 }
            && view.Sites[3].ReadOnlyReasons.Contains("nginx.complex_location")
            && view.Sites[3].ReadOnlyReasons.Contains("nginx.complex_name"),
            "Unnamed literal sites and complex read-only sites stay distinct.");
        const string tls = """
            http { server { listen 127.0.0.1:8443 ssl; server_name a.example; root /site;
              ssl_certificate /etc/nginx/tls/site.pem; ssl_certificate_key /etc/nginx/tls/site.key; } }
            """;
        source.Files["nginx.conf"] = tls;
        async Task<NginxHttpSite> Approved() => NginxSiteProjection.From(
            await reader.ReadGraphAsync("fixture", source.Resolve("nginx.conf"), default), default,
            allowStaticTls: true).Sites.Single();
        TestAssert.Assert((await Project()).Sites.Single().ReadOnlyReasons.Count > 0, "TLS requires separate authority.");
        var approved = await Approved();
        var words = approved.Listeners.Single().Directive.Arguments;
        var patch = NginxDocumentPatch.Update(approved, [NginxDocumentPatch.ChangePort(words[0], 9443)], default);
        TestAssert.Assert(System.Text.Encoding.UTF8.GetString(patch.Candidate.Span) == tls.Replace(":8443", ":9443"),
            "TLS port patch changed more than the address.");
        foreach (var denied in new[] { words[1] }.Concat(approved.Block.Children!
                     .Where(n => n.Directive.Name.Value.StartsWith("ssl_")).Select(n => n.Directive.Arguments.Single())))
        {
            try
            {
                NginxDocumentPatch.Update(approved, [new(denied, "forbidden")], default);
                throw new InvalidOperationException("TLS material or listener flag was editable.");
            }
            catch (InvalidDataException) { }
        }
        foreach (var invalid in new[] { tls.Replace(" ssl;", " ssl default_server;"), tls.Replace(" ssl;", ";"),
                     tls.Replace("site.pem", "$name.pem"), tls.Replace("ssl_certificate_key", "other"),
                     tls.Replace("root /site;", "ssl_certificate /second;"), tls.Replace(" ssl;", " ssl; listen 443;") })
        {
            source.Files["nginx.conf"] = invalid;
            TestAssert.Assert((await Approved()).ReadOnlyReasons.Count > 0, "Ambiguous TLS syntax was editable.");
        }
        source.Files["nginx.conf"] = "http { include a; include a; }";
        source.Files["a"] = "server { listen 8080; }";
        var shared = await Project();
        TestAssert.Assert(shared.Sites.Count == 2 && shared.Sites.All(s => s.ReadOnlyReasons.Contains("nginx.shared_source")),
            "Two occurrences of the same block cannot be edited separately.");
        source.Files["nginx.conf"] = "http { include missing; include a; }";
        var incomplete = await Project();
        TestAssert.Assert(incomplete.Outcome == ObservationOutcome.Partial
            && incomplete.Sites.Single().ReadOnlyReasons.Contains("nginx.incomplete"), "Incomplete graph forbids site writes.");
    }
}

using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    internal static async Task PublicationRecordsAsync()
    {
        var sandbox = Directory.CreateTempSubdirectory("publication-config-");
        try
        {
            var entry = Path.Combine(sandbox.FullName, "nginx.conf");
            var parent = sandbox.CreateSubdirectory("conf.d");
            var directory = parent.CreateSubdirectory("relaxkonos.d").FullName;
            var anchor = Path.Combine(parent.FullName, "managed.conf");
            var file = Path.Combine(directory, "owned.conf");
            var original = "# owned\nserver { listen 8080; server_name a.example; root /srv; }";
            await File.WriteAllTextAsync(entry, "http { include conf.d/*.conf; }");
            await File.WriteAllTextAsync(anchor, "include conf.d/relaxkonos.d/*.conf;");
            await File.WriteAllTextAsync(file, original);
            var reader = new NginxConfigurationReader(new NginxDirectorySource([sandbox.FullName]), TimeProvider.System);
            var expected = new Dictionary<string, string> { [file] = original };
            async Task<bool> Matches() => NginxWebServerManager.PublicationGraphMatches(
                await reader.ReadGraphAsync("instance", entry, default), directory, anchor, expected, false, default);
            TestAssert.Assert(await Matches(), "Reachable, byte-identical sites can be reviewed.");
            await File.AppendAllTextAsync(file, "\n# operator note");
            TestAssert.Assert(!await Matches(), "Preserve external edits even with a valid ownership marker.");
            await File.WriteAllTextAsync(file, original);
            var unknown = Path.Combine(directory, "other.conf");
            await File.WriteAllTextAsync(unknown, "server { listen 8000; }");
            TestAssert.Assert(!await Matches(), "An unmanaged file in the generated directory blocks a rewrite.");
            File.Delete(unknown);
            await File.WriteAllTextAsync(entry, "http { include conf.d/relaxkonos.d/*.conf; }");
            TestAssert.Assert(!await Matches(), "A disconnected anchor cannot authorize publication.");
            File.Delete(file);
            await File.WriteAllTextAsync(entry, "http { include conf.d/*.conf; }");
            TestAssert.Assert(!await Matches(), "A missing native site cannot be recreated from the record.");
            var request = new UpsertWebServerSiteRequest("owned", "site", [new("demo.example", 80)], "/srv");
            var intent = new NginxPublicationIntent(new string('a', 64), request, null, null);
            var key = new byte[32];
            NginxPublicationReview Sign(NginxPublicationIntent i, string id = "instance", long expires = 100) =>
                NginxPublicationApi.Sign(key, id, i, "owned", "site", expires);
            var signed = Sign(intent);
            TestAssert.Assert(NginxPublicationApi.Valid(intent) && !NginxPublicationApi.Valid(intent with { WithdrawId = "owned" })
                && !NginxPublicationApi.Valid(intent with { ExpectedRevision = null })
                && signed != Sign(intent with { Definition = request with { GrantNginxReadAccess = true } })
                && signed != Sign(intent with { ExpectedRevision = new string('b', 64) })
                && signed != Sign(intent, "other") && signed != Sign(intent, expires: 101),
                "Publication review binds the complete action, target, revision and expiry.");
            key[0] = 1;
            TestAssert.Assert(signed != Sign(intent), "Changing login invalidates review.");
        }
        finally { sandbox.Delete(recursive: true); }
    }
}

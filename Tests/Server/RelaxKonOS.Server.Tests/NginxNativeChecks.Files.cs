using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    internal static async Task FilesAsync()
    {
        var sandbox = Directory.CreateTempSubdirectory("native-config-");
        try
        {
            var root = sandbox.CreateSubdirectory("授权范围").FullName;
            var entry = Path.Combine(root, "nginx.conf");
            var directory = Directory.CreateDirectory(Path.Combine(root, "conf.d")).FullName;
            var snippet = Path.Combine(directory, "one.conf");
            var declaration = "http { include conf.d/*.conf; }";
            await File.WriteAllTextAsync(entry, declaration);
            await File.WriteAllTextAsync(snippet, "server { listen 8443; }");
            var source = new NginxDirectorySource([root]);
            var reader = new NginxConfigurationReader(source, TimeProvider.System);
            await VaultAsync(sandbox, root, entry, source, await reader.ReadGraphAsync("instance", entry, default));
            Task<NginxGraph> Read() => reader.ReadGraphAsync("instance", entry, default);
            async Task<string?> Bootstrap(string? temporary = null) =>
                NginxBootstrapBoundary.Verify(await Read(), directory, temporary, default);
            TestAssert.Assert(await Bootstrap() == null && await Bootstrap(snippet) != null,
                "Native external sites block first-site preparation even without metadata.");
            File.Move(snippet, snippet + ".off");
            var emptyRevision = await Bootstrap();
            TestAssert.Assert(emptyRevision != null, "A complete empty HTTP insertion point can be reviewed.");
            await File.WriteAllTextAsync(entry, "stream { include conf.d/*.conf; } http {}");
            TestAssert.Assert(await Bootstrap() == null, "A stream include cannot accept a first website.");
            await File.WriteAllTextAsync(entry, "http { include conf.d/*.conf; include missing; }");
            TestAssert.Assert(await Bootstrap() == null, "Unresolved dependencies never count as empty.");
            await File.WriteAllTextAsync(entry, declaration + " # revised");
            TestAssert.Assert(await Bootstrap() is { } revised && revised != emptyRevision,
                "An unchanged projection cannot hide a different bootstrap revision.");
            await File.WriteAllTextAsync(entry, declaration);
            File.Move(snippet + ".off", snippet);
            var initial = await Read();
            TestAssert.Assert(initial.Outcome == ObservationOutcome.Complete
                && NginxSiteProjection.From(initial, default).Sites.Count == 1
                && initial.Revision == (await Read()).Revision
                && Directory.GetFileSystemEntries(root).Length == 2 && Directory.GetFileSystemEntries(directory).Length == 1
                && await File.ReadAllTextAsync(entry) == declaration && await File.ReadAllTextAsync(snippet) == "server { listen 8443; }",
                "Authorized native inspection only reads the two original configuration files.");
            File.Move(snippet, snippet + ".old");
            File.Copy(snippet + ".old", snippet);
            var replaced = await Read();
            TestAssert.Assert(replaced.Outcome == ObservationOutcome.Complete && replaced.Revision != initial.Revision,
                "Byte-identical replacement changes physical graph evidence.");
            var outside = Path.Combine(sandbox.FullName, "external.conf");
            await File.WriteAllTextAsync(outside, "server { listen 9999; }");
            await File.WriteAllTextAsync(entry, "http { include ../external.conf; include conf.d/*.conf; }");
            var bounded = await Read();
            TestAssert.Assert(bounded.Outcome == ObservationOutcome.Partial && bounded.Revision == null
                && NginxSiteProjection.From(bounded, default).Sites.Count == 1, "Unauthorized includes cannot supply sites.");
            if (OperatingSystem.IsLinux())
            {
                File.CreateSymbolicLink(Path.Combine(directory, "alias.conf"), outside);
                await File.WriteAllTextAsync(entry, declaration);
                var linked = await Read();
                TestAssert.Assert(linked.Outcome == ObservationOutcome.Partial
                    && NginxSiteProjection.From(linked, default).Sites.Count == 1, "No link traversal.");
            }
            Directory.Move(root, root + ".previous");
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(entry, "http { server {} }");
            TestAssert.Assert((await Read()).Outcome == ObservationOutcome.Unavailable,
                "Replacing the authorized directory does not transfer authority.");
        }
        finally { sandbox.Delete(true); }
    }
}

using System.Text;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    internal static async Task PatchAsync()
    {
        const string first = "server { listen 80; server_name 'old.example'; location / { proxy_pass http://localhost:8080; } }";
        const string prefix = "# 中文\r\nhttp {\r\n    # retained\r\n    ";
        const string suffix = " # after\r\n    server { listen 8090; server_name other.example; }\r\n}\r\n";
        var source = new Fixtures();
        source.Files["nginx.conf"] = prefix + first + suffix;
        var graph = await new NginxConfigurationReader(source, TimeProvider.System)
            .ReadGraphAsync("instance", source.Resolve("nginx.conf"), default);
        var view = NginxSiteProjection.From(graph, default);
        var site = view.Sites[0];
        var listener = site.Listeners.Single().Directive.Arguments.Single();
        var name = site.Names.Single().Directive.Arguments.Single();
        var upstream = site.Locations.Single().Children!.Single().Directive.Arguments.Single();
        var patch = NginxDocumentPatch.Update(site,
            [new(upstream, NginxDocumentPatch.Upstream("http://localhost:9000/")),
             new(name, NginxDocumentPatch.Domain("new-name.example")), new(listener, NginxDocumentPatch.Port(8081))], default);
        const string expected = "server { listen 8081; server_name 'new-name.example'; location / { proxy_pass http://localhost:9000/; } }";
        TestAssert.Assert(patch.Candidate.Span.SequenceEqual(Encoding.UTF8.GetBytes(prefix + expected + suffix))
            && patch.Parsed.Directives.Single().Block!.Count == 2,
            "Patch preserves exact UTF-8, CRLF, quotes, comments, trailing slash and neighboring site.");
        var deletion = NginxDocumentPatch.Delete(site, default);
        TestAssert.Assert(deletion.Candidate.Span.SequenceEqual(Encoding.UTF8.GetBytes(prefix + suffix)),
            "Deletion removes only the selected block.");
        static void Reject(Action action)
        {
            try { action(); } catch (InvalidDataException) { return; }
            throw new Exception("Unsafe native edit accepted.");
        }
        Reject(() => NginxDocumentPatch.Update(site, [new(name, "x"), new(name, "y")], default));
        Reject(() => NginxDocumentPatch.Update(site, [new(view.Sites[1].Listeners[0].Directive.Arguments[0], "8083")], default));
        Reject(() => NginxDocumentPatch.Update(site, [new(name, "x;include")], default));
        Reject(() => NginxDocumentPatch.Upstream("https://name:secret@example.test"));
        Reject(() => NginxDocumentPatch.Port(65536));
        Reject(() => NginxDocumentPatch.Domain("bad$host"));
        foreach (var host in new[] { "127.0.0.1", "[::1]", "10.87.3.1", "172.31.5.2", "192.168.2.3", "[fd87:3::1]" })
        {
            var text = $"http {{ server {{ listen {host}:8080; }} }}";
            source.Files["nginx.conf"] = text;
            var local = await new NginxConfigurationReader(source, TimeProvider.System)
                .ReadGraphAsync("local", source.Resolve("nginx.conf"), default);
            if (host is not ("127.0.0.1" or "[::1]"))
            {
                foreach (var wrong in new[] { null, "10.87.3.2" })
                    TestAssert.Assert(NginxSiteProjection.From(local, default, authorizedAddress: wrong)
                        .Sites.Single().ReadOnlyReasons.Contains("nginx.complex_listen"), "Unapproved private listener editable.");
            }
            var selected = NginxSiteProjection.From(local, default, authorizedAddress: host.Trim('[', ']')).Sites.Single();
            TestAssert.Assert(selected.ReadOnlyReasons.Count == 0, "Authorized listener remained read-only.");
            var address = selected.Listeners.Single().Directive.Arguments.Single();
            var changed = NginxDocumentPatch.Update(selected, [NginxDocumentPatch.ChangePort(address, 8090)], default);
            TestAssert.Assert(Encoding.UTF8.GetString(changed.Candidate.Span) == text.Replace("8080", "8090"),
                "Editing a port must preserve the bind address.");
            Reject(() => NginxDocumentPatch.Update(selected, [new(address, "8090")], default));
            Reject(() => NginxDocumentPatch.Update(selected, [new(address, "10.87.3.2:8090")], default));
        }
        source.Files["nginx.conf"] = prefix + first + suffix;
        var directory = Directory.CreateTempSubdirectory("nginx-root-");
        try
        {
            var insertion = NginxDocumentPatch.Create(graph.Nodes.Single(), "new.example", 3000, directory.FullName, default);
            TestAssert.Assert(insertion.Parsed.Directives.Single().Block!.Count == 3
                && source.Files["nginx.conf"] == prefix + first + suffix && !directory.EnumerateFileSystemInfos().Any(),
                "In-memory creation changes neither source nor web root.");
        }
        finally { directory.Delete(); }
    }
}

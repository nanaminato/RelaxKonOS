using System.Text;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    private sealed class Fixtures : INginxSource
    {
        private readonly string _root = Path.GetFullPath("isolated-nginx");
        internal string Resolve(string path) => Path.GetFullPath(path, _root);
        internal Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);
        internal List<string> Matches { get; } = [];
        internal bool ChangeGlob;
        private int _calls;

        public ValueTask<NginxFile> ReadAsync(string path, int remainingBytes, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var key = Path.GetRelativePath(_root, path).Replace('\\', '/');
            if (!Files.TryGetValue(key, out var value)) throw new FileNotFoundException();
            var bytes = Encoding.UTF8.GetBytes(value);
            if (bytes.Length > remainingBytes) throw new IOException();
            return ValueTask.FromResult(new NginxFile(key, path, bytes));
        }

        public ValueTask<NginxMatches> MatchAsync(string pattern, int remainingEntries, CancellationToken ct)
        {
            if (pattern != Resolve("conf.d/*.conf")) throw new IOException();
            var paths = Matches.Select(Resolve).ToList();
            if (ChangeGlob && ++_calls == 2) paths.Add(Resolve("conf.d/late.conf"));
            return ValueTask.FromResult(new NginxMatches("directory", paths, paths.Count));
        }
    }

    internal static async Task GraphAsync()
    {
        var source = new Fixtures();
        var reader = new NginxConfigurationReader(source, TimeProvider.System);
        Task<NginxGraph> Read() => reader.ReadGraphAsync("instance", source.Resolve("nginx.conf"), default);
        var absent = await Read();
        TestAssert.Assert(absent.Outcome == ObservationOutcome.Unavailable && absent.Revision == null,
            "An absent entry never reports complete empty.");
        source.Files["nginx.conf"] = "http { include conf.d/*.conf; }";
        var empty = await Read();
        TestAssert.Assert(empty.Outcome == ObservationOutcome.Complete && empty.Edges.Single().Matches.Count == 0,
            "Zero matches are recorded, not confused with a missing file.");
        source.Matches.AddRange(["conf.d/a.conf", "conf.d/b.conf"]);
        source.Files["conf.d/a.conf"] = "server { include snippets/tls.conf; } server { include snippets/tls.conf; }";
        source.Files["snippets/tls.conf"] = "listen [::]:443 ssl;";
        source.Files["conf.d/b.conf"] = "server {}";
        var graph = await Read();
        var sites = graph.Nodes.Single().Children!;
        TestAssert.Assert(graph.Outcome == ObservationOutcome.Complete && graph.Revision is { Length: 64 }
            && graph.Revision != empty.Revision && graph.Revision == (await Read()).Revision && sites.Count == 3
            && sites[0].Children!.Single().Origin.Expansion != sites[1].Children!.Single().Origin.Expansion
            && sites[0].Children!.Single().Origin.Identity == "snippets/tls.conf",
            "Repeated fragments keep distinct call sites and resolve from the main prefix.");
        source.Matches.Reverse();
        TestAssert.Assert(graph.Revision != (await Read()).Revision, "Include ordering is part of the revision.");
        source.Matches.Reverse();
        source.Files["conf.d/a.conf"] += " # comment";
        TestAssert.Assert(graph.Revision != (await Read()).Revision, "Trivia changes invalidate the byte revision.");
        source.Files["conf.d/a.conf"] += "\ninclude nginx.conf; include missing; include $variable;";
        var partial = await Read();
        TestAssert.Assert(partial.Outcome == ObservationOutcome.Partial && partial.Revision == null
            && partial.Nodes.Single().Children!.Count == 3 && partial.Issues.Contains("nginx.cycle")
            && partial.Issues.Contains("nginx.unreadable") && partial.Issues.Contains("nginx.include_unsupported"),
            "A cycle, missing file and unresolved include cannot authorize writes.");
        source.ChangeGlob = true;
        var changed = await Read();
        TestAssert.Assert(changed.Outcome == ObservationOutcome.Unavailable && changed.Nodes.Count == 0
            && changed.Issues is ["nginx.changed"], "A changed glob discards the mixed snapshot.");
    }
}

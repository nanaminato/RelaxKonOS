using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Server.WebServer.Native;

// An instance-scoped reader must authorize paths and open handles under the effective identity.
// Its stamps include physical identity and resolved link evidence. Never construct one from HTTP paths.
internal interface INginxSource
{
    ValueTask<NginxFile> ReadAsync(string path, int remainingBytes, CancellationToken ct);
    ValueTask<NginxMatches> MatchAsync(string pattern, int remainingEntries, CancellationToken ct);
}

internal sealed record NginxFile(string Identity, string PathStamp, ReadOnlyMemory<byte> Bytes);
internal sealed record NginxMatches(string DirectoryStamp, IReadOnlyList<string> Paths, int Examined);
internal sealed record NginxOrigin(string Path, string Identity, int Expansion, NginxSyntax Syntax);
internal sealed record NginxNode(NginxOrigin Origin, NginxDirective Directive, IReadOnlyList<NginxNode>? Children);
internal sealed record NginxInclude(int Parent, int Offset, bool InHttp, string Pattern, string? DirectoryStamp, IReadOnlyList<string> Matches);
internal sealed record NginxGraph(ObservationOutcome Outcome, string? Revision, IReadOnlyList<NginxNode> Nodes,
    IReadOnlyList<NginxInclude> Edges, IReadOnlyList<string> Issues)
{
    internal IReadOnlyList<string> FileIdentities { get; init; } = [];
}

internal sealed class NginxConfigurationReader(INginxSource source, TimeProvider clock)
{
    public async Task<NginxGraph> ReadGraphAsync(string instanceStamp, string entry, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(instanceStamp) || !Path.IsPathFullyQualified(entry))
            throw new ArgumentException("An authorized instance and absolute entry are required.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5), clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            var snapshot = new Snapshot(source, Path.GetDirectoryName(entry)!, linked.Token);
            var result = await snapshot.BuildAsync(instanceStamp, entry);
            linked.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            return new(ObservationOutcome.Unavailable, null, [], [], ["nginx.timeout"]);
        }
    }

    private sealed class Snapshot(INginxSource source, string baseDirectory, CancellationToken ct)
    {
        private const int MaxBytes = 16 * 1024 * 1024;
        private const int MaxEntries = 16384;
        private readonly HashSet<string> _issues = new(StringComparer.Ordinal);
        private readonly HashSet<string> _active = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (NginxFile File, string Digest)> _files = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (string Digest, NginxSyntax Syntax)> _parsed = new(StringComparer.Ordinal);
        private readonly List<NginxInclude> _edges = [];
        private int _expansions, _bytes, _expandedBytes, _entries, _nodes;
        private bool _changed, _exhausted;

        private static string Digest(NginxFile file) => Convert.ToHexStringLower(SHA256.HashData(file.Bytes.Span));

        internal async Task<NginxGraph> BuildAsync(string instanceStamp, string entry)
        {
            List<NginxNode> nodes = [];
            await ExpandAsync(entry, 0, nodes);
            ct.ThrowIfCancellationRequested();
            if (!_changed && !await StableAsync()) _changed = true;
            if (_changed) return new(ObservationOutcome.Unavailable, null, [], [], ["nginx.changed"]);
            if (_parsed.Count == 0) return new(ObservationOutcome.Unavailable, null, [], [], _issues.ToArray());
            return new(_issues.Count == 0 ? ObservationOutcome.Complete : ObservationOutcome.Partial,
                _issues.Count == 0 ? Revision(instanceStamp, entry) : null, nodes, _edges, _issues.ToArray())
            {
                FileIdentities = _files.Values.Select(item => item.File.Identity).ToArray()
            };
        }

        private string Revision(string instanceStamp, string entry)
        {
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes, Encoding.UTF8, true);
            writer.Write("nginx.graph.1");
            writer.Write(instanceStamp);
            writer.Write(entry);
            writer.Write(_files.Count);
            foreach (var (path, item) in _files.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                writer.Write(path);
                writer.Write(item.File.Identity);
                writer.Write(item.File.PathStamp);
                writer.Write(item.Digest);
            }
            writer.Write(_edges.Count);
            foreach (var edge in _edges)
            {
                writer.Write(edge.Parent);
                writer.Write(edge.Offset);
                writer.Write(edge.InHttp);
                writer.Write(edge.Pattern);
                writer.Write(edge.DirectoryStamp ?? "");
                writer.Write(edge.Matches.Count);
                foreach (var path in edge.Matches) writer.Write(path);
            }
            writer.Flush();
            return Convert.ToHexStringLower(SHA256.HashData(bytes.GetBuffer().AsSpan(0, (int)bytes.Length)));
        }

        private static bool IsGap(Exception e) => e is IOException or UnauthorizedAccessException
            or InvalidDataException or ArgumentException or NotSupportedException;

        private async Task<bool> StableAsync()
        {
            try
            {
                foreach (var (path, item) in _files)
                {
                    ct.ThrowIfCancellationRequested();
                    var current = await source.ReadAsync(path, item.File.Bytes.Length, ct);
                    if (current.Identity != item.File.Identity || current.PathStamp != item.File.PathStamp
                        || Digest(current) != item.Digest) return false;
                }
                var remaining = MaxEntries;
                foreach (var edge in _edges)
                {
                    if (edge.DirectoryStamp == null) continue;
                    ct.ThrowIfCancellationRequested();
                    var matches = await source.MatchAsync(edge.Pattern, remaining, ct);
                    remaining -= matches.Examined;
                    if (remaining < 0 || edge.DirectoryStamp != matches.DirectoryStamp
                        || !edge.Matches.SequenceEqual(matches.Paths, StringComparer.Ordinal)) return false;
                }
                return true;
            }
            catch (Exception e) when (IsGap(e)) { return false; }
        }

        private void Exhaust()
        {
            _exhausted = true;
            _issues.Add("nginx.budget");
        }

        private async Task ExpandAsync(string path, int depth, List<NginxNode> output, int nesting = 0, bool inHttp = false)
        {
            ct.ThrowIfCancellationRequested();
            if (_exhausted || _changed) return;
            if (depth > 32) { _issues.Add("nginx.depth"); return; }
            if (++_expansions > 2049) { Exhaust(); return; }
            try
            {
                if (!_files.TryGetValue(path, out var item))
                {
                    if (_files.Count >= 512) { Exhaust(); return; }
                    var file = await source.ReadAsync(path, MaxBytes - _bytes, ct);
                    if (file.Bytes.Length > MaxBytes - _bytes) { Exhaust(); return; }
                    _bytes += file.Bytes.Length;
                    item = (file, Digest(file));
                    _files.Add(path, item);
                }
                if (item.File.Bytes.Length > MaxBytes - _expandedBytes) { Exhaust(); return; }
                _expandedBytes += item.File.Bytes.Length;
                var id = item.File.Identity;
                if (!_active.Add(id)) { _issues.Add("nginx.cycle"); return; }
                try
                {
                    if (!_parsed.TryGetValue(id, out var parsed))
                    {
                        parsed = (item.Digest, NginxSyntax.Parse(item.File.Bytes, ct));
                        _parsed.Add(id, parsed);
                    }
                    if (parsed.Digest != item.Digest) { _changed = true; return; }
                    var origin = new NginxOrigin(path, id, _expansions, parsed.Syntax);
                    await WalkAsync(origin, parsed.Syntax.Directives, depth, output, nesting, inHttp);
                }
                finally { _active.Remove(id); }
            }
            catch (Exception e) when (IsGap(e))
            {
                _issues.Add(e is InvalidDataException ? "nginx.syntax" : "nginx.unreadable");
            }
        }

        private async Task WalkAsync(NginxOrigin origin, IReadOnlyList<NginxDirective> directives,
            int depth, List<NginxNode> output, int nesting, bool inHttp)
        {
            if (nesting > 64) { _issues.Add("nginx.depth"); return; }
            foreach (var directive in directives)
            {
                ct.ThrowIfCancellationRequested();
                if (_exhausted || _changed) return;
                if (++_nodes > 131072) { Exhaust(); return; }
                if (directive.Name.Value == "include")
                {
                    if (_edges.Count >= 2048) { Exhaust(); return; }
                    if (directive.Block != null || directive.Arguments is not [{ IsLiteral: true } arg]
                        || string.IsNullOrWhiteSpace(arg.Value) || arg.Value.Any(char.IsControl))
                    {
                        _issues.Add("nginx.include_unsupported");
                        continue;
                    }
                    try
                    {
                        var pattern = Path.GetFullPath(arg.Value, baseDirectory);
                        var glob = pattern.IndexOfAny(['*', '?', '[']) >= 0;
                        var matches = glob ? await source.MatchAsync(pattern, MaxEntries - _entries, ct)
                            : new NginxMatches("", [pattern], 0);
                        if (matches.Examined > MaxEntries - _entries || matches.Paths.Count > 2049 - _expansions)
                        {
                            Exhaust();
                            return;
                        }
                        _entries += matches.Examined;
                        _edges.Add(new(origin.Expansion, directive.Name.Start, inHttp, pattern,
                            glob ? matches.DirectoryStamp : null, matches.Paths.ToArray()));
                        foreach (var child in matches.Paths)
                        {
                            await ExpandAsync(child, depth + 1, output, nesting, inHttp);
                            if (_exhausted || _changed) return;
                        }
                    }
                    catch (Exception e) when (IsGap(e)) { _issues.Add("nginx.include_unavailable"); }
                    continue;
                }
                List<NginxNode>? children = directive.Block == null ? null : [];
                output.Add(new(origin, directive, children));
                if (directive.Block != null)
                    await WalkAsync(origin, directive.Block, depth, children!, nesting + 1,
                        nesting == 0 && directive.Name.Value == "http");
            }
        }
    }
}

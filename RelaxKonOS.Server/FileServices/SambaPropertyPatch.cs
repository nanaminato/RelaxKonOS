using System.Security.Cryptography;
using System.Text;

namespace RelaxKonOS.Server.FileServices;

// Pure candidate construction. No disk writes, service calls, or ownership inference.
internal sealed record SambaPropertyPatch(int Expansion, string GraphRevision, string BeforeHash,
    string AfterHash, ReadOnlyMemory<byte> Candidate)
{
    private static readonly UTF8Encoding Strict = new(false, true);

    // Every include must start independently. A following directive can otherwise
    // move into a different section when the last definition in a file disappears.
    private static int RemovalSource(SambaSourceGraph graph, string section, CancellationToken ct)
    {
        if (graph.Files is not [{ Location: "/etc/samba/smb.conf" } entry, _, ..]) return -1;
        var child = 0;
        var expansion = -1;
        var reset = true;
        foreach (var line in entry.Document.Lines)
        {
            ct.ThrowIfCancellationRequested();
            if (line.Continued) return -1;
            if (line.Kind == SambaLineKind.Trivia) continue;
            if (line is { Kind: SambaLineKind.Section, Value: "global" })
            {
                reset = true;
                continue;
            }
            if (!reset || line.Kind != SambaLineKind.Assignment) return -1;
            if (line.Parameter != "include")
            {
                if (child != 0) return -1;
                continue;
            }
            reset = false;
            if (++child >= graph.Files.Count ||
                graph.Files[child] is not { Parent: 0, Dedicated: false, InitialSection: "global" } file ||
                file.Include != line) return -1;
            var inShare = false;
            foreach (var item in file.Document.Lines)
            {
                ct.ThrowIfCancellationRequested();
                if (item.Continued) return -1;
                if (item.Kind == SambaLineKind.Section)
                {
                    if (item.Value.Equals("global", StringComparison.OrdinalIgnoreCase)) return -1;
                    inShare = true;
                    if (item.Value == section) expansion = child;
                }
                if (item.Kind == SambaLineKind.Assignment && (!inShare || item.Parameter == "include")) return -1;
            }
        }
        return !reset && child == graph.Files.Count - 1 ? expansion : -1;
    }

    // Preserve every comment, blank line and UTF-8 signature.
    internal static SambaPropertyPatch? Remove(SambaSourceGraph graph, string section, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (graph.Gaps.Count != 0 || !graph.Sections.Contains(section, StringComparer.Ordinal) ||
            new SambaFields(graph).Ownership(section) != RelaxKonOS.Protocol.FileServices.ShareOwnershipEvidence.NoRecord)
            return null;
        var expansion = RemovalSource(graph, section, ct);
        if (expansion < 1) return null;
        var target = graph.Files[expansion];
        var original = target.Document.Original.Span;
        using var output = new MemoryStream();
        if (original.StartsWith(Encoding.UTF8.Preamble)) output.Write(Encoding.UTF8.Preamble);
        string? current = null;
        foreach (var line in target.Document.Lines)
        {
            ct.ThrowIfCancellationRequested();
            if (line.Kind == SambaLineKind.Section) current = line.Value;
            if (line.Kind == SambaLineKind.Trivia || current != section)
                output.Write(original[line.Start..line.End]);
        }
        var candidate = output.ToArray();
        return new(expansion, graph.Revision(), Convert.ToHexString(SHA256.HashData(original)),
            Convert.ToHexString(SHA256.HashData(candidate)), candidate);
    }

    internal static SambaPropertyPatch? Plan(SambaSourceGraph graph, string expectedRevision,
        string section, string? description, bool? readOnly, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (graph.Gaps.Count != 0 || section.EndsWith('$') || !graph.Sections.Contains(section, StringComparer.Ordinal)
            || description == null && readOnly == null || graph.Revision() != expectedRevision) return null;
        if (description != null && (description.Length > 255 || description.Trim() != description ||
            description.Any(c => char.IsControl(c) || c is '\\' or '%' or '"' or ';' or '#' or '\u2028' or '\u2029'))) return null;

        var fields = new SambaFields(graph);
        if (fields.Ownership(section) != RelaxKonOS.Protocol.FileServices.ShareOwnershipEvidence.NoRecord) return null;
        var browse = fields.Get(section, SambaField.Browseable);
        if ((browse.Local.Count > 0 || browse.Global.Count > 0) && browse.ConfiguredFlag != true) return null;
        if (fields.Get(section, SambaField.Path) is not { Local.Count: 1, Resolved.Line.Value: var path } ||
            !path.StartsWith('/')) return null;
        var changes = new List<(SambaAssignment Target, string Value)>();
        if (description != null)
        {
            var target = fields.UniqueProperty(section, SambaField.Comment);
            if (target == null || target.Line.Value == description ||
                target.Line.Value.IndexOfAny([';', '#', '"', '\\']) >= 0) return null;
            changes.Add((target, description));
        }
        if (readOnly is { } requested)
        {
            var target = fields.UniqueProperty(section, SambaField.ReadOnly);
            if (target == null || fields.Get(section, SambaField.ReadOnly).ConfiguredFlag == requested) return null;
            var inverse = target.Line.Parameter is "writable" or "writeable" or "writeok";
            changes.Add((target, requested != inverse ? "yes" : "no"));
        }
        var index = changes[0].Target.Expansion;
        if (changes.Any(x => x.Target.Expansion != index)) return null;

        var document = graph.Files[index].Document;
        var original = document.Original.Span;
        using var output = new MemoryStream();
        var cursor = 0;
        foreach (var (target, value) in changes.OrderBy(x => x.Target.Line.ValueStart))
        {
            var line = target.Line;
            if (line.ValueStart < cursor || line.ValueEnd < line.ValueStart || line.ValueEnd > original.Length ||
                Strict.GetString(original[line.ValueStart..line.ValueEnd]) != line.Value) return null;
            output.Write(original[cursor..line.ValueStart]);
            try { output.Write(Strict.GetBytes(value)); }
            catch (EncoderFallbackException) { return null; }
            cursor = line.ValueEnd;
        }
        output.Write(original[cursor..]);
        if (graph.Files.Sum(x => x.Document.Original.Length) + output.Length - original.Length > 16 * 1024 * 1024)
            return null;
        var candidate = output.ToArray();
        SambaDocument parsed;
        try { parsed = SambaDocument.Parse(candidate, ct); }
        catch (InvalidDataException) { return null; }
        if (parsed.Lines.Count != document.Lines.Count) return null;
        var expected = changes.ToDictionary(x => x.Target.Line.Start, x => x.Value);
        for (var i = 0; i < parsed.Lines.Count; i++)
        {
            var old = document.Lines[i];
            var current = parsed.Lines[i];
            if (current.Kind != old.Kind || current.Key != old.Key || current.Continued != old.Continued ||
                current.Value != expected.GetValueOrDefault(old.Start, old.Value)) return null;
        }
        return new(index, expectedRevision, Convert.ToHexString(SHA256.HashData(original)),
            Convert.ToHexString(SHA256.HashData(candidate)), candidate);
    }
}

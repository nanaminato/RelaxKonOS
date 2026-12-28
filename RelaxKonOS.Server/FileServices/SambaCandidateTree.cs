using System.Text;

namespace RelaxKonOS.Server.FileServices;

// This type stays inside the trusted reader. No source bytes or paths go on the wire.
internal sealed class SambaCandidateTree
{
    internal SambaPropertyPatch Patch { get; }
    internal SambaSourceGraph Candidate { get; }
    internal SambaSourceGraph Original { get; }
    internal SambaServiceEntry Service { get; }

    private SambaCandidateTree(SambaPropertyPatch patch, SambaSourceGraph candidate,
        SambaSourceGraph original, SambaServiceEntry service)
    {
        Original = original;
        Service = service;
        Patch = patch;
        Candidate = candidate;
    }

    internal static SambaCandidateTree? Plan(SambaSourceGraph original, SambaServiceEntry service,
        string section, string? description, bool? readOnly, CancellationToken ct, bool removeDefinition = false)
    {
        ct.ThrowIfCancellationRequested();
        if (original.Gaps.Count != 0 || original.Files.Count == 0 ||
            original.Files[0].Location != service.Configuration ||
            original.Files.Any(f => !SambaDiskSource.Allowed(f.Location)) ||
            original.Files.DistinctBy(f => f.Input.Identity, StringComparer.Ordinal).Count() != original.Files.Count ||
            original.Files.DistinctBy(f => f.Location, StringComparer.Ordinal).Count() != original.Files.Count)
            return null;
        var patch = removeDefinition
            ? description == null && readOnly == null ? SambaPropertyPatch.Remove(original, section, ct) : null
            : SambaPropertyPatch.Plan(original, original.Revision(), section, description, readOnly, ct);
        if (patch == null) return null;

        // Re-expand the main entry from captured bytes only. Do not consult live includes.
        var inputs = original.Files.ToDictionary(f => f.Location, f => f.Input, StringComparer.Ordinal);
        var target = original.Files[patch.Expansion];
        inputs[target.Location] = target.Input with { Bytes = patch.Candidate, Revision = patch.AfterHash };
        var candidate = SambaSourceGraph.Read(new Snapshot(inputs), service.Configuration, ct);
        if (removeDefinition)
        {
            // Offsets shift after removing a section. All surviving assignments must
            // still resolve to the same source and section in their original order.
            static (int, string, string, string, bool) Fields(SambaAssignment a) =>
                (a.Expansion, a.Section, a.Line.Key, a.Line.Value, a.Line.Continued);
            if (candidate.Gaps.Count != 0 || candidate.Files.Count != original.Files.Count ||
                !candidate.Files.Select(f => (f.Location, f.Parent, f.InitialSection, f.Input.Identity))
                    .SequenceEqual(original.Files.Select(f => (f.Location, f.Parent, f.InitialSection, f.Input.Identity))) ||
                !candidate.Sections.SequenceEqual(original.Sections.Where(s => s != section)) ||
                !candidate.Assignments.Select(Fields).SequenceEqual(
                    original.Assignments.Where(a => a.Section != section).Select(Fields))) return null;
            return new(patch, candidate, original, service);
        }
        if (!SameStructure(original, candidate)) return null;
        var fields = new SambaFields(candidate);
        if (description != null && fields.Get(section, SambaField.Comment).Resolved?.Line.Value != description ||
            readOnly != null && fields.Get(section, SambaField.ReadOnly).ConfiguredFlag != readOnly) return null;
        return new(patch, candidate, original, service);
    }

    // Only the isolated validation copies contain redirected include values. The bytes
    // eligible for publication always come from Patch.Candidate, never from this view.
    internal static string ValidationDirectory(Guid nonce) => $"/tmp/rkos-samba-{nonce:N}";

    internal IReadOnlyDictionary<string, SambaInput>? ValidationView(Guid nonce, CancellationToken ct) =>
        ValidationView(Candidate, nonce, ct);

    internal static IReadOnlyDictionary<string, SambaInput>? ValidationView(SambaSourceGraph graph, Guid nonce, CancellationToken ct)
    {
        if (nonce == Guid.Empty || graph.Files.Count == 0 || graph.Gaps.Count != 0) return null;
        string Name(int index) => $"{ValidationDirectory(nonce)}/{index:D4}.conf";
        var files = new Dictionary<string, SambaInput>(StringComparer.Ordinal);
        var children = graph.Files.Select((file, index) => (file, index)).ToLookup(x => x.file.Parent);
        for (var i = 0; i < graph.Files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var file = graph.Files[i];
            var original = file.Document.Original.Span;
            using var output = new MemoryStream();
            var cursor = 0;
            foreach (var (child, index) in children[i])
            {
                var line = child.Include;
                if (line == null || line.Continued || line.ValueStart < cursor || line.ValueEnd > original.Length ||
                    !original[line.ValueStart..line.ValueEnd].SequenceEqual(Encoding.UTF8.GetBytes(child.Location)))
                    return null;
                output.Write(original[cursor..line.ValueStart]);
                output.Write(Encoding.UTF8.GetBytes(Name(index)));
                cursor = line.ValueEnd;
            }
            output.Write(original[cursor..]);
            files.Add(Name(i), file.Input with { Bytes = output.ToArray() });
        }
        var isolated = SambaSourceGraph.Read(new Snapshot(files), Name(0), ct);
        if (!SameStructure(graph, isolated)) return null;
        for (var i = 0; i < isolated.Assignments.Count; i++)
        {
            var before = graph.Assignments[i].Line;
            var after = isolated.Assignments[i].Line;
            if (before.Parameter != "include" && before.Value != after.Value) return null;
        }
        return files;
    }

    private static bool SameStructure(SambaSourceGraph expected, SambaSourceGraph actual)
    {
        if (actual.Gaps.Count != 0 || !actual.Sections.SequenceEqual(expected.Sections) ||
            expected.Files.Count != actual.Files.Count || expected.Assignments.Count != actual.Assignments.Count)
            return false;
        for (var i = 0; i < expected.Files.Count; i++)
        {
            var a = expected.Files[i];
            var b = actual.Files[i];
            if (a.Input.Identity != b.Input.Identity || a.Parent != b.Parent || a.InitialSection != b.InitialSection)
                return false;
        }
        for (var i = 0; i < expected.Assignments.Count; i++)
        {
            var a = expected.Assignments[i];
            var b = actual.Assignments[i];
            if (a.Expansion != b.Expansion || a.Section != b.Section || a.Line.Key != b.Line.Key ||
                a.Line.Continued != b.Line.Continued) return false;
        }
        return true;
    }

    private sealed class Snapshot(IReadOnlyDictionary<string, SambaInput> files) : ISambaSource
    {
        public SambaInput? Read(SambaInput? parent, string location, int remainingBytes, CancellationToken ct) =>
            files.GetValueOrDefault(location);
        public bool Unchanged(SambaInput file, CancellationToken ct) => true;
    }
}

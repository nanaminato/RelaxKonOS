using RelaxKonOS.Protocol.FileServices;

namespace RelaxKonOS.Server.FileServices;

internal enum SambaField { Path, Comment, ReadOnly, Guest, ValidUsers, InvalidUsers, ReadList, WriteList, Browseable, Available }

internal sealed record SambaFieldSource(IReadOnlyList<SambaAssignment> Local,
    IReadOnlyList<SambaAssignment> Global, SambaAssignment? Resolved)
{
    // These flags describe configuration only. They cannot establish an account's access.
    internal bool? ConfiguredFlag
    {
        get
        {
            if (Resolved is not { Line: var line } ||
                SambaFields.Classify(line.Parameter) is not (SambaField.ReadOnly or SambaField.Guest or SambaField.Browseable or SambaField.Available))
                return null;
            bool? flag = line.Value.ToLowerInvariant() switch
            {
                "yes" or "true" or "1" => true,
                "no" or "false" or "0" => false,
                _ => null
            };
            return line.Parameter is "writable" or "writeable" or "writeok" ? !flag : flag;
        }
    }
}

// Keep every assignment in expansion order. Never turn an absent field into a platform default.
internal sealed class SambaFields
{
    private readonly ILookup<(string, SambaField?), SambaAssignment> fields;
    private readonly Dictionary<SambaField, SambaAssignment[]> globals = [];
    private readonly HashSet<string> sections;
    private readonly HashSet<string> repeatedFiles;
    private readonly SambaSourceGraph graph;
    private readonly HashSet<string> dedicated = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> external = new(StringComparer.OrdinalIgnoreCase);

    // Source location is not proof that this installation created the share.
    internal ShareOwnershipEvidence Ownership(string name)
    {
        if (graph.Gaps.Count != 0 || !sections.Contains(name)) return ShareOwnershipEvidence.Unknown;
        if (dedicated.Contains(name)) return external.Contains(name)
            ? ShareOwnershipEvidence.Unknown : ShareOwnershipEvidence.DedicatedFile;
        return external.Contains(name) ? ShareOwnershipEvidence.NoRecord : ShareOwnershipEvidence.Unknown;
    }

    internal SambaFields(SambaSourceGraph graph)
    {
        this.graph = graph;
        foreach (var file in graph.Files)
            foreach (var line in file.Document.Lines)
                if (line.Kind == SambaLineKind.Section)
                    (file.Dedicated ? dedicated : external).Add(line.Value);
        foreach (var assignment in graph.Assignments)
            (graph.Files[assignment.Expansion].Dedicated ? dedicated : external).Add(assignment.Section);
        sections = graph.Sections.ToHashSet(StringComparer.OrdinalIgnoreCase);
        fields = graph.Assignments.ToLookup(x => (x.Section.ToUpperInvariant(), Classify(x.Line.Parameter)));
        repeatedFiles = graph.Files.GroupBy(x => x.Input.Identity, StringComparer.Ordinal)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
    }

    internal SambaFieldSource Get(string section, SambaField field)
    {
        if (!sections.Contains(section)) return new([], [], null);
        var local = fields[(section.ToUpperInvariant(), field)].ToArray();
        if (!globals.TryGetValue(field, out var global)) globals[field] = global = fields[("GLOBAL", field)].ToArray();
        var selected = local.Length == 0 ? global : local;
        var resolved = graph.Gaps.Count == 0 && selected.Length == 1 && !selected[0].Line.Continued
            ? selected[0] : null;
        return new(local, global, resolved);
    }

    // Structural eligibility only. Host identity, permissions, ownership and review are separate checks.
    internal SambaAssignment? UniqueProperty(string section, SambaField field)
    {
        if (field is not (SambaField.Comment or SambaField.ReadOnly) || section.EndsWith('$')) return null;
        var value = Get(section, field);
        if (value.Local.Count != 1 || value.Resolved is not { } target ||
            repeatedFiles.Contains(graph.Files[target.Expansion].Input.Identity) ||
            field == SambaField.ReadOnly && value.ConfiguredFlag is null) return null;
        return target;
    }

    internal static SambaField? Classify(string parameter) => parameter switch
    {
        "available" => SambaField.Available,
        "path" or "directory" => SambaField.Path,
        "comment" => SambaField.Comment,
        "readonly" or "writable" or "writeable" or "writeok" => SambaField.ReadOnly,
        "guestok" or "public" => SambaField.Guest,
        "validusers" => SambaField.ValidUsers,
        "invalidusers" => SambaField.InvalidUsers,
        "readlist" => SambaField.ReadList,
        "writelist" => SambaField.WriteList,
        "browseable" or "browsable" => SambaField.Browseable,
        _ => null
    };
}

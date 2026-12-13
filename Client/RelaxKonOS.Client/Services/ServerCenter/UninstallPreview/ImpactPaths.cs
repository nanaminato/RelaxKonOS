namespace RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;

internal enum PathRelation { Unknown, Same, Contains, Inside, Separate }
internal enum PathKind { Verified, Link, Mount, Cycle, Inaccessible, Unverified, BrokenLink }
internal enum PathProblem { None, Invalid, Link, Mount, Cycle, Inaccessible, Unverified, BrokenLink, Volume, Alias }

// Inputs stay inside the evaluator. Neither physical paths nor raw account identifiers belong in a report.
internal sealed record PathFact(string? Logical, string? Physical, string? Volume, PathKind Kind)
{
    public PathFact Child(string name) => new(Logical is null ? null : Logical.TrimEnd('/') + "/" + name,
        Physical is null ? null : Physical.TrimEnd('/') + "/" + name, Volume, Kind);
}

internal readonly record struct PathComparison(PathRelation Relation, PathProblem Problem);

internal static class ImpactPaths
{
    public static PathComparison Compare(PathFact root, PathFact resource, bool windows)
    {
        var problem = Problem(root, windows);
        if (problem == PathProblem.None) problem = Problem(resource, windows);
        if (problem != PathProblem.None) return new(PathRelation.Unknown, problem);
        var logical = CompareNames(root.Logical, resource.Logical, windows);
        var physical = CompareNames(root.Physical, resource.Physical, windows);
        if (logical != physical) return new(PathRelation.Unknown, PathProblem.Alias);
        if (logical != PathRelation.Separate && !string.Equals(root.Volume, resource.Volume,
                windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return new(PathRelation.Unknown, PathProblem.Volume);
        return new(logical, PathProblem.None);
    }

    public static PathProblem Problem(PathFact path, bool windows) => path.Kind switch
    {
        PathKind.Link => PathProblem.Link,
        PathKind.Mount => PathProblem.Mount,
        PathKind.Cycle => PathProblem.Cycle,
        PathKind.BrokenLink => PathProblem.BrokenLink,
        PathKind.Inaccessible => PathProblem.Inaccessible,
        PathKind.Verified when string.IsNullOrWhiteSpace(path.Volume) => PathProblem.Volume,
        PathKind.Verified when Normalize(path.Logical, windows) is null ||
            Normalize(path.Physical, windows) is null => PathProblem.Invalid,
        PathKind.Verified => PathProblem.None,
        _ => PathProblem.Unverified
    };

    public static PathRelation CompareNames(string? first, string? second, bool windows)
    {
        if (Normalize(first, windows) is not { } a || Normalize(second, windows) is not { } b)
            return PathRelation.Unknown;
        var comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (a.Equals(b, comparison)) return PathRelation.Same;
        if (b.StartsWith(a + "/", comparison)) return PathRelation.Contains;
        return a.StartsWith(b + "/", comparison) ? PathRelation.Inside : PathRelation.Separate;
    }

    private static string? Normalize(string? value, bool windows)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 4096 || value.Any(char.IsControl)) return null;
        if (windows)
        {
            value = value.Replace('\\', '/');
            if (value.Length < 4 || !char.IsAsciiLetter(value[0]) || value[1] != ':' || value[2] != '/') return null;
        }
        else if (value[0] != '/') return null;
        value = value.TrimEnd('/');
        var start = windows ? 3 : 1;
        if (value.Length <= start) return null;
        foreach (var segment in value[start..].Split('/'))
        {
            if (segment is "" or "." or "..") return null;
            if (!windows) continue;
            if (segment.EndsWith(' ') || segment.EndsWith('.') || segment.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0)
                return null;
            var name = segment.Split('.')[0].ToUpperInvariant();
            if (name is "CON" or "PRN" or "AUX" or "NUL" ||
                name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal))
                && char.IsAsciiDigit(name[3])) return null;
        }
        return value;
    }
}

using RelaxKonOS.Server.FileServices;

namespace RelaxKonOS.PrivilegedHelper;

/// <summary>Ordinary share edits never insert, repair or move global configuration.</summary>
internal static class SambaMainConfiguration
{
    internal static bool HasManagedInclude(string main, string marker, string include)
    {
        var lines = main.Split('\n').Select(line => line.Trim()).ToArray();
        var position = Array.IndexOf(lines, marker);
        if (position <= 0 || position + 1 >= lines.Length || lines[position + 1] != include
            || lines.Count(line => line == marker) != 1
            || lines.Count(line => line.Equals("[global]", StringComparison.OrdinalIgnoreCase)) != 1)
            return false;
        var section = "";
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (line.EndsWith('\\')) return false;
            if (IsSectionHeader(line)) { section = line; continue; }
            if (index == position && !section.Equals("[global]", StringComparison.OrdinalIgnoreCase)) return false;
            if (line.Length == 0 || line[0] is '#' or ';' || index == position + 1) continue;
            var separator = line.IndexOf('=');
            if (separator < 1) return false;
            var key = string.Concat(line[..separator].Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();
            if (key is "include" or "configfile" or "configbackend" or "registryshares"
                || index > position && section.Equals("[global]", StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    internal const string Main = "/etc/samba/smb.conf";
    internal const string Dedicated = "/etc/samba/relaxkonos.conf";
    private const string Marker = "# RelaxKonOS SMB managed include - do not edit";

    // The candidate must have exactly the same two-file topology as the existing
    // managed entry. Neither the main file nor a sibling share may be rewritten.
    internal static SambaSourceGraph Inspect(SambaServiceEntry service, byte[] main, byte[] body)
    {
        if (service.Configuration != Main ||
            !HasManagedInclude(System.Text.Encoding.UTF8.GetString(main), Marker, "include = " + Dedicated))
            throw new InvalidDataException();
        var graph = SambaSourceGraph.Read(new Pair(main, body), Main, default);
        if (graph.Gaps.Count != 0 || graph.Files.Count != 2 || graph.Files[1] is not
            { Parent: 0, Dedicated: true, Include: { Continued: false, Value: Dedicated } }
            || !graph.Files[1].InitialSection.Equals("global", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        var fields = new SambaFields(graph);
        if (graph.Sections.Any(name => fields.Ownership(name) ==
            RelaxKonOS.Protocol.FileServices.ShareOwnershipEvidence.Unknown)) throw new InvalidDataException();
        return graph;
    }

    internal static byte[] ValidationView(SambaServiceEntry service, byte[] main, byte[] candidate, string staging)
    {
        if (!staging.StartsWith(Dedicated + ".", StringComparison.Ordinal) ||
            !staging.EndsWith(".new", StringComparison.Ordinal) || staging.Length != Dedicated.Length + 37 ||
            !Guid.TryParseExact(staging[(Dedicated.Length + 1)..^4], "N", out _)) throw new InvalidDataException();
        var include = Inspect(service, main, candidate).Files[1].Include!;
        if (!main.AsSpan(include.ValueStart, include.ValueEnd - include.ValueStart)
            .SequenceEqual(System.Text.Encoding.UTF8.GetBytes(Dedicated))) throw new InvalidDataException();
        return [.. main.AsSpan(0, include.ValueStart), .. System.Text.Encoding.UTF8.GetBytes(staging),
            .. main.AsSpan(include.ValueEnd)];
    }

    private sealed class Pair(byte[] main, byte[] body) : ISambaSource
    {
        public SambaInput? Read(SambaInput? parent, string location, int remainingBytes, CancellationToken ct) =>
            (parent?.Identity, location) switch
            {
                (null, Main) => new(Main, "main", main),
                (Main, Dedicated) => new(Dedicated, "include", body),
                _ => null
            };
        public bool Unchanged(SambaInput file, CancellationToken ct) => true;
    }

    internal enum Publication { Changed, Failed, ConfigurationOnly, Reloaded }

    internal static async Task<Publication> VerifyAsync(SambaServiceEntry entry, Func<Task<bool>> current,
        Func<Task<bool>> reload, Func<Task<bool>> healthy)
    {
        if (!await current()) return Publication.Changed;
        if (entry.Pid == 0) return Publication.ConfigurationOnly;
        if (!await reload() || !await healthy()) return Publication.Failed;
        return await current() ? Publication.Reloaded : Publication.Changed;
    }

    private static bool IsSectionHeader(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Length >= 3 && trimmed[0] == '[' && trimmed[^1] == ']';
    }
}

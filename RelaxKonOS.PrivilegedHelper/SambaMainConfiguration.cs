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

    internal static string ValidationView(string main, string include, string staging)
    {
        var position = main.IndexOf(include, StringComparison.Ordinal);
        if (position < 0 || position != main.LastIndexOf(include, StringComparison.Ordinal))
            throw new InvalidDataException();
        return main[..position] + staging + main[(position + include.Length)..];
    }

    private static bool IsSectionHeader(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Length >= 3 && trimmed[0] == '[' && trimmed[^1] == ']';
    }
}

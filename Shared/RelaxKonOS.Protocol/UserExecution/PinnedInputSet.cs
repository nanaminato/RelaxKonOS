using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.UserExecution;

public sealed record PinnedInput(
    [property: JsonRequired] string RelativePath,
    [property: JsonRequired] string Identity,
    [property: JsonRequired] string Stamp,
    [property: JsonRequired] byte[] Content);

public sealed record PinnedInputSet(
    [property: JsonRequired] string DirectoryStamp,
    [property: JsonRequired] IReadOnlyList<PinnedInput> Inputs)
{
    public const int MaximumBytes = 1024 * 1024;

    public static bool ValidSelection(string? root, IReadOnlyList<string>? paths)
    {
        if (root is not { Length: > 0 and <= 4096 } || root.Any(char.IsControl) ||
            !Path.IsPathFullyQualified(root) || paths is not { Count: > 0 and <= 32 }) return false;
        try
        {
            if (OperatingSystem.IsWindows() && (Path.GetPathRoot(root)?.Length != 3 || root.AsSpan(3).Contains(':')) ||
                Path.GetDirectoryName(root) == null || Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) != root)
                return false;
            var names = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (var path in paths)
            {
                if (path is not { Length: > 0 and <= 4096 } || path.Any(char.IsControl) || Path.IsPathRooted(path) ||
                    path.Contains(':') || path.Split('/', '\\').Any(p => p is "" or "." or "..") || !names.Add(path)) return false;
                var combined = Path.Combine(root, path);
                if (combined.Length > 4096 || Path.GetFullPath(combined) != combined) return false;
            }
            return true;
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return false; }
    }

    public bool Matches(IReadOnlyList<string> paths)
    {
        static bool Hash(string? s) => s is { Length: 64 } && s.All(char.IsAsciiHexDigit);
        if (!Hash(DirectoryStamp) || Inputs == null || Inputs.Count != paths.Count) return false;
        var identities = new HashSet<string>(StringComparer.Ordinal);
        var remaining = MaximumBytes;
        for (int i = 0; i < paths.Count; i++)
        {
            var file = Inputs[i];
            if (file == null || file.RelativePath != paths[i] || !Hash(file.Identity) || !Hash(file.Stamp) ||
                !identities.Add(file.Identity) || file.Content == null || file.Content.Length > remaining) return false;
            remaining -= file.Content.Length;
        }
        return true;
    }
}

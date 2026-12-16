namespace RelaxKonOS.Protocol.UserExecution;

public sealed record GitChildDirectory(string Name, string Identity);
public sealed record GitDirectoryPage(bool Candidate, bool Incomplete, int? NextOffset,
    IReadOnlyList<GitChildDirectory> Children, bool Bare = false);

public static partial class GitDirectoryIdentity
{
    public const int MaxDirectoryOffset = 65536;

    // A null offset asks only for markers at the depth limit. Never open child repositories here.
    public static GitDirectoryPage Search(string path, string expected, int? offset, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (offset is < 0 or >= MaxDirectoryOffset || Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) is null
            || path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(part => part.Equals(".git", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Invalid Git search directory.");
        if (Read(path) != expected) throw new IOException("Search root changed.");
        if (Present(path, ".git")) return new(true, false, null, []);
        if (Present(path, "HEAD") && (Present(path, "refs") || Present(path, "objects")))
            return new(false, false, null, [], Bare: true);
        if (offset is null) return new(false, false, null, []);

        var children = new List<GitChildDirectory>();
        var incomplete = false;
        var index = 0;
        int? next = null;
        var mount = Mount(path);
        foreach (var child in Directory.EnumerateFileSystemEntries(path))
        {
            ct.ThrowIfCancellationRequested();
            if (index < offset.Value) { index++; continue; }
            if (index >= MaxDirectoryOffset) { incomplete = true; break; }
            if (index - offset.Value == 128) { next = index; break; }
            index++;
            var name = Path.GetFileName(child);
            if (name.Equals(".git", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var attributes = File.GetAttributes(child);
                if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0)
                    continue;
                if (child.Length > 4096 || name.Any(char.IsControl)) { incomplete = true; continue; }
                var identity = Read(child);
                if (Mount(child) != mount || OperatingSystem.IsWindows() && identity[..20] != expected[..20]) continue;
                children.Add(new(name, identity));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                incomplete = true;
            }
        }
        if (Read(path) != expected || Present(path, ".git")) throw new IOException("Search directory changed.");
        return new(false, incomplete, next, children);
    }

    private static ulong Mount(string path)
    {
        if (!OperatingSystem.IsLinux()) return 0;
        const uint mountId = 0x1000;
        if (statx(-100, path, 0x100, mountId, out var info) != 0 || (info.Mask & mountId) == 0)
            throw new IOException("Cannot establish mount boundary.");
        return info.MountId;
    }
}

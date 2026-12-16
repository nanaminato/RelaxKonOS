using System.Security.Cryptography;
using System.Text;

namespace RelaxKonOS.Protocol.UserExecution;

public static partial class GitDirectoryIdentity
{
    // Executed under the OS identity that will run Git. An unreadable marker is never absence.
    public static string PlainRevision(string path)
    {
        var root = Path.TrimEndingDirectorySeparator(path);
        var original = Read(root);
        if (Path.GetDirectoryName(root) is null) return "";
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(root));
        var depth = 0;
        for (string? current = root; current != null; current = Path.GetDirectoryName(current))
        {
            if (++depth > 128) return "";
            var key = Read(current);
            if (Present(current, ".git")) return "";
            var head = Present(current, "HEAD");
            var objects = Present(current, "objects");
            if (head && (objects || Present(current, "commondir"))
                || (head || objects) && Present(current, "refs")) return "";
            hash.AppendData(Encoding.UTF8.GetBytes(key));
        }
        return Read(root) == original ? Convert.ToHexStringLower(hash.GetHashAndReset()) : "";
    }

    private static bool Present(string parent, string name)
    {
        try { _ = File.GetAttributes(Path.Combine(parent, name)); return true; }
        catch (FileNotFoundException) { return false; }
    }
}

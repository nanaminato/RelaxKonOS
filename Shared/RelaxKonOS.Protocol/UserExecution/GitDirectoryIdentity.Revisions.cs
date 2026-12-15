using System.Security.Cryptography;

namespace RelaxKonOS.Protocol.UserExecution;

public static partial class GitDirectoryIdentity
{
    public const int RevisionBatchSize = 32;
    public static bool ValidRevisionPaths(IReadOnlyList<string>? paths) =>
        paths is { Count: > 0 and <= RevisionBatchSize } && paths.All(ValidTextPath)
        && paths.Distinct(StringComparer.Ordinal).Count() == paths.Count;

    // A missing ordinary entry is a positive observation. Unreadable files, links and races get no proof.
    public static string?[] FileRevisions(string root, string expectedRoot, IReadOnlyList<string> paths,
        CancellationToken ct = default)
    {
        if (!ValidRevisionPaths(paths)) throw new ArgumentException("Invalid Git revision batch.");
        ct.ThrowIfCancellationRequested();
        if (Read(root) != expectedRoot) throw new IOException("Worktree changed.");
        var results = new string?[paths.Count];
        var buffer = new byte[64 * 1024];
        const long limit = 128L * 1024 * 1024;
        for (var index = 0; index < paths.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var file = OpenText(root, expectedRoot, paths[index], false);
                var size = file.Length;
                if (size > limit) continue;
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long total = 0;
                while (total <= size)
                {
                    ct.ThrowIfCancellationRequested();
                    var count = file.Read(buffer);
                    if (count == 0) break;
                    total += count;
                    digest.AppendData(buffer, 0, count);
                }
                if (total == size && file.Length == size)
                    results[index] = Convert.ToHexStringLower(digest.GetHashAndReset());
            }
            catch (FileNotFoundException) { results[index] = "absent"; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Preserve independent results for other files in this batch.
            }
        }
        if (Read(root) != expectedRoot) throw new IOException("Worktree changed.");
        return results;
    }
}

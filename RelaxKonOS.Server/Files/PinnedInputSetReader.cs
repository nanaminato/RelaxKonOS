using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.Protocol.UserExecution;

namespace RelaxKonOS.Server.Files;

// Called only inside the selected ordinary OS execution context.
internal static class PinnedInputSetReader
{
    internal static async Task<PinnedInputSet> ReadAsync(string root, IReadOnlyList<string> paths, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!PinnedInputSet.ValidSelection(root, paths)) throw new ArgumentException();
        var reader = new PinnedDirectoryReader([root]);
        var directory = reader.IdentifyDirectory(root);
        var files = new PinnedInput[paths.Count];
        var remaining = PinnedInputSet.MaximumBytes;
        for (var i = 0; i < files.Length; i++)
        {
            var item = await reader.ReadPinnedAsync(Path.Combine(root, paths[i]), remaining, ct);
            remaining -= item.Bytes.Length;
            var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(item.Identity)));
            files[i] = new(paths[i], identity, item.PathStamp, item.Bytes.ToArray());
        }

        var result = new PinnedInputSet(directory, files);
        if (!result.Matches(paths) || directory != reader.IdentifyDirectory(root)) throw new IOException();
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if (reader.Identify(Path.Combine(root, file.RelativePath)) != file.Stamp) throw new IOException();
        }
        return result;
    }
}

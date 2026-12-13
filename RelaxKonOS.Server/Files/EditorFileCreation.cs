using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.Server.Files;

internal static class EditorFileCreation
{
    public static async Task<bool> TryCreateAsync(IFileService files, string path, byte[] bytes, string prefix,
        CancellationToken cancellationToken)
    {
        var parent = Path.GetDirectoryName(path);
        if (!Path.IsPathFullyQualified(path) || string.IsNullOrWhiteSpace(parent)
            || !FileUploadNamePolicy.IsValidFileName(Path.GetFileName(path)))
            throw new ArgumentException("An absolute destination path with a valid file name is required.");

        cancellationToken.ThrowIfCancellationRequested();
        if (files is UserExecution.UserExecutionFileService execution) files = execution.ForEditorCreation();
        var staging = Path.Combine(parent, FileUploadNamePolicy.BuildStagingFileName(prefix, Guid.NewGuid().ToString("N")));
        files.CreateStagingFile(staging);
        var cleanup = true;
        try
        {
            using var content = new MemoryStream(bytes, writable: false);
            var length = await files.AppendStagingAsync(staging, 0, bytes.Length, content, cancellationToken);
            if (length != bytes.Length) throw new IOException("Incomplete editor staging receipt.");
            cancellationToken.ThrowIfCancellationRequested();

            // A completed move releases the staging name. Never delete its next occupant.
            cleanup = false;
            FileSystemEntryDto? moved;
            try { moved = files.Move(staging, path, overwrite: false); }
            catch (IOException error)
            {
                // The move may have committed before the reply failed. A destination alone
                // cannot establish a conflict. Preserve uncertainty for client verification.
                try
                {
                    cleanup = files.StagingLength(staging) == length && await MatchesAsync(files, staging, bytes);
                    if (cleanup && files.GetInfo(path) is not null) return false;
                }
                catch (Exception probe) when (probe is IOException or UnauthorizedAccessException or TimeoutException)
                {
                    throw new IOException("Editor move outcome could not be confirmed.", error);
                }
                throw;
            }
            // A returned move already released the staging name. A malformed receipt is
            // an uncertain outcome, never a reason to delete or retry the destination.
            if (moved is not { Type: FileSystemEntryType.File } || moved.Size != length
                || !string.Equals(moved.Path, Path.GetFullPath(path),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new IOException("Editor move receipt did not confirm the requested file.");
            return true;
        }
        finally
        {
            if (cleanup) files.DeleteStagingFile(staging);
        }
    }

    // A different file can reuse the abandoned name even with the same length.
    // Compare only the random staging path, never read the user's destination here.
    private static async Task<bool> MatchesAsync(IFileService files, string staging, byte[] expected)
    {
        if (files.OpenRead(staging) is not { } opened) return false;
        using var stream = opened.Stream;
        var buffer = new byte[8192];
        for (var offset = 0; offset < expected.Length;)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, expected.Length - offset)));
            if (count == 0 || !buffer.AsSpan(0, count).SequenceEqual(expected.AsSpan(offset, count))) return false;
            offset += count;
        }
        return await stream.ReadAsync(buffer.AsMemory(0, 1)) == 0;
    }
}

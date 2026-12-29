using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.BackupRecovery;

internal sealed record BackupRetirement(Guid BackupId, string PathStamp, string CiphertextSha256);

// Retention may unlink exactly one recorded file. It never owns other entries in the directory.
internal sealed class BackupObjectFiles(string root) : PinnedDirectoryReader([root])
{
    internal bool Retire(BackupRetirement receipt, long maximumBytes)
    {
        var objects = Path.Combine(root, "objects");
        var folder = Path.Combine(objects, receipt.BackupId.ToString("N"));
        var path = Path.Combine(folder, "definition.rkbr");
        try
        {
            try
            {
                _ = File.GetAttributes(objects);
                IdentifyDirectory(objects);
                _ = File.GetAttributes(folder);
                IdentifyDirectory(folder);
                _ = File.GetAttributes(path);
            }
            catch (FileNotFoundException) { return true; } // Previous unlink completed.
            return UnlinkVerified(path, receipt.PathStamp, receipt.CiphertextSha256, maximumBytes);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException) { return false; }
    }
}

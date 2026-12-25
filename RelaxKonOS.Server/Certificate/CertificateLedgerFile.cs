using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.Certificate;

// Only the installer-managed data directory may be a link. Resolve that hop
// before opening a ledger, then require a regular single-link file beneath it.
internal sealed class CertificateLedgerFile(string directory) : PinnedDirectoryReader([directory])
{
    private static string ResolveDirectory(string path)
    {
        var parent = new DirectoryInfo(Path.GetDirectoryName(path)!);
        return parent.LinkTarget == null ? parent.FullName : parent.ResolveLinkTarget(true)!.FullName;
    }

    private static bool Present(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("Invalid certificate ledger path.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
    }

    internal static T? Read<T>(string path, JsonSerializerOptions? options = null) where T : class
    {
        var root = ResolveDirectory(path);
        try { _ = File.GetAttributes(root); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            if (new DirectoryInfo(Path.GetDirectoryName(path)!).LinkTarget != null) throw;
            return null;
        }
        var pinned = new CertificateLedgerFile(root);
        var target = Path.Combine(root, Path.GetFileName(path));
        if (!Present(target)) return null;
        using var handle = pinned.Authorized(target, false);
        using var input = new FileStream(handle.Handle, FileAccess.Read);
        return JsonSerializer.Deserialize<T>(input, options) ?? throw new JsonException("Empty certificate ledger.");
    }

    internal static async Task SaveAsync<T>(string path, T value, JsonSerializerOptions? options, CancellationToken ct)
    {
        var root = ResolveDirectory(path);
        if (!Directory.Exists(root))
        {
            if (new DirectoryInfo(Path.GetDirectoryName(path)!).LinkTarget != null)
                throw new IOException("Certificate data directory unavailable.");
            Directory.CreateDirectory(root);
        }
        var pinned = new CertificateLedgerFile(root);
        var target = Path.Combine(root, Path.GetFileName(path));
        var previous = Present(target) ? pinned.Identify(target) : null;
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var settings = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) settings.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var created = false;
        try
        {
            await using (var output = new FileStream(temp, settings))
            {
                created = true;
                await JsonSerializer.SerializeAsync(output, value, options, ct);
                output.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            var replacement = pinned.Identify(temp);
            if (root != ResolveDirectory(path) || previous != (Present(target) ? pinned.Identify(target) : null))
                throw new IOException("Certificate ledger changed during publication.");
            File.Move(temp, target, overwrite: previous != null);
            created = false;
            if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(root);
            if (replacement != pinned.Identify(target)) throw new IOException("Certificate ledger replacement lost.");
        }
        finally
        {
            if (created && root == ResolveDirectory(path))
            {
                pinned.IdentifyDirectory(root);
                File.Delete(temp);
            }
        }
    }
}

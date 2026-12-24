using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using RelaxKonOS.Server.WebServer.Native;

namespace RelaxKonOS.Server.WebServer.Native;

// Only Debian's enabled-site link layout is recognized. Open the link itself, never traverse it.
// The regular file reader still checks the entire target path, link count and mount boundary.
internal sealed class NginxPackageSource(NginxDirectorySource source) : INginxSource
{
    public ValueTask<NginxMatches> MatchAsync(string pattern, int remainingEntries, CancellationToken ct) =>
        source.MatchAsync(pattern, remainingEntries, ct);

    public async ValueTask<NginxFile> ReadAsync(string path, int remainingBytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Path.GetDirectoryName(path) != "/etc/nginx/sites-enabled" || source.EnabledLink(path) is not { } link)
            return await source.ReadAsync(path, remainingBytes, ct);
        var file = await source.ReadAsync(link.Target, remainingBytes, ct);
        if (source.EnabledLink(path) != link) throw new IOException();
        return file with { PathStamp = Convert.ToHexStringLower(SHA256.HashData(
            Encoding.UTF8.GetBytes(link.Stamp + file.PathStamp))) };
    }
}

internal sealed partial class NginxDirectorySource
{
    [DllImport("libc", EntryPoint = "openat")]
    private static extern int OpenLink(SafeFileHandle directory, string name, int flags);
    [DllImport("libc", EntryPoint = "readlinkat")]
    private static extern nint ReadLink(SafeFileHandle handle, string path, byte[] bytes, nuint count);

    internal (string Target, string Stamp)? EnabledLink(string path)
    {
        Validate(path);
        var name = Path.GetFileName(path);
        using var parent = Authorized("/etc/nginx/sites-enabled", true);
        using var handle = new SafeFileHandle(OpenLink(parent.Handle, name, 0x200000 | 0x80000 | 0x20000), true);
        const uint mask = 0x1105;
        if (handle.IsInvalid || statx(handle, "", 0x1000, mask, out var stat) != 0
            || (stat.Mask & mask) != mask || stat.Inode == 0 || stat.Links != 1) throw new IOException();
        if ((stat.Mode & 0xf000) != 0xa000) return null;
        var bytes = new byte[4097];
        var size = (int)ReadLink(handle, "", bytes, (nuint)bytes.Length);
        if (size is < 1 or > 4096) throw new IOException();
        var raw = new UTF8Encoding(false, true).GetString(bytes, 0, size);
        var leaf = Path.GetFileName(raw);
        var target = "/etc/nginx/sites-available/" + leaf;
        if (leaf is "" or "." or ".." || raw != target && raw != "../sites-available/" + leaf)
            throw new UnauthorizedAccessException();
        var stamp = $"{parent.Stamp}:{stat.Mount}:{stat.Major}:{stat.Minor}:{stat.Inode}:{raw}";
        return (target, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(stamp))));
    }
}

using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.WebServer;

// A package transaction can outlive the directory it inspected. Keep the original
// inode open until dpkg returns, even when a replacement has identical bytes.
internal sealed class NginxPackageMarker : PinnedDirectoryReader, IDisposable
{
    private static readonly byte[] Content = Encoding.UTF8.GetBytes(NginxManagedPaths.MarkerContent);
    private static readonly string DigestHex = Convert.ToHexString(SHA256.HashData(Content));
    private readonly string _path;
    private readonly string _stamp;
    private readonly Opened? _held;
    private bool _disposed;

    private NginxPackageMarker(string root) : base([root])
    {
        _path = Path.Combine(root, NginxManagedPaths.MarkerName);
        // Linux has no Windows-style sharing lock against deletion and can
        // immediately reuse an inode when the last descriptor is closed.
        _held = OperatingSystem.IsLinux() ? Authorized(_path, false) : null;
        try
        {
            _stamp = _held?.Stamp ?? Identify(_path);
            if (!Matches()) throw new IOException("Unexpected Nginx ownership marker.");
        }
        catch
        {
            _held?.Dispose();
            throw;
        }
    }

    internal static NginxPackageMarker? Acquire(string root)
    {
        try { return new(root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static NginxPackageMarker Create(string root)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var path = Path.Combine(root, NginxManagedPaths.MarkerName);
        var reader = new PinnedDirectoryReader([root]);
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        var stamp = reader.Identify(path);
        reader.VerifySharedFile(path, output.SafeFileHandle, stamp);
        output.Write(Content);
        output.Flush(true);
        RelaxKonOS.Protocol.Privileged.LinuxDirectorySync.Flush(root);
        var created = new NginxPackageMarker(root);
        if (created._stamp == stamp) return created;
        created.Dispose();
        throw new IOException("Nginx marker changed during installation.");
    }

    internal bool Matches()
    {
        if (_disposed) return false;
        try
        {
            var file = ReadPinned(_path, Content.Length);
            return file.PathStamp == _stamp && file.Bytes.Span.SequenceEqual(Content);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    internal bool Release()
    {
        if (!Matches()) return false;
        try { return UnlinkVerified(_path, _stamp, DigestHex, Content.Length); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        finally { Dispose(); }
    }

    public void Dispose()
    {
        _disposed = true;
        _held?.Dispose();
    }
}

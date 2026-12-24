using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.Server.Proxy;

namespace RelaxKonOS.Server.ProxyServer;

/// <summary>Serializes publication, expiry, and runtime authorization across the system worker and Core.</summary>
public sealed class ProxyPublicationGate(IProxyPlatformPaths paths)
{
    private readonly SemaphoreSlim _local = new(1, 1);
    private FileStream? _lease;

    public async Task WaitAsync(CancellationToken ct = default)
    {
        await _local.WaitAsync(ct);
        try
        {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows()) return;
            var directory = ProxyServerStore.StateDirectory(paths);
            var path = Path.Combine(directory, "proxy-publication.lock");
            RuntimeSourceStore.RequireNoLinks(path);
            var owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
            else
            {
                Directory.CreateDirectory(directory, owner | UnixFileMode.UserExecute);
                options.UnixCreateMode = owner;
            }
            // Keep one stable inode. Closing the descriptor, including on process death, releases the lock.
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                RuntimeSourceStore.RequireNoLinks(path);
                try
                {
                    _lease = new FileStream(path, options);
                    return;
                }
                catch (IOException error) when (OperatingSystem.IsWindows()
                    ? error.HResult == unchecked((int)0x80070020) : error.HResult == 11) // Sharing violation or EAGAIN
                {
                    await Task.Delay(50, ct);
                }
            }
        }
        catch
        {
            _local.Release();
            throw;
        }
    }

    public void Release()
    {
        try { Interlocked.Exchange(ref _lease, null)?.Dispose(); }
        finally { _local.Release(); }
    }
}

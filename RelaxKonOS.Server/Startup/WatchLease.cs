using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.Startup;

// Linux service locks are advisory. A replacement at the same pathname does not
// transfer ownership of the old descriptor to the new service.
internal sealed class WatchLease : IDisposable
{
    private readonly PinnedDirectoryReader _files;
    private readonly FileStream _owner;
    private readonly string _stamp;
    private readonly CancellationTokenSource _lost = new();

    internal WatchLease(string directory, FileStream owner)
    {
        _files = new([directory]);
        _owner = owner;
        _stamp = _files.IdentifySharedFile(owner.Name);
        Verify();
    }

    internal CancellationToken Lost => _lost.Token;

    internal void Verify()
    {
        if (!_lost.IsCancellationRequested)
        {
            try
            {
                _files.VerifySharedFile(_owner.Name, _owner.SafeFileHandle, _stamp);
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                _lost.Cancel();
            }
        }
        throw new IOException("Offline observation lock changed.");
    }

    // Even an idle worker (disabled source, no Core handoff, or a long backoff)
    // must give systemd a chance to restart after losing the runtime directory.
    internal sealed class Monitor(WatchLease lease) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { lease.Verify(); }
                catch (IOException) when (lease.Lost.IsCancellationRequested) { return; }
            }
        }
    }

    public void Dispose() => _lost.Dispose();
}

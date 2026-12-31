using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.Startup;

// Called serially under host.lock. Core replaces state.json at every startup,
// including starts with identical policy. Keep its file ID allocated between
// checks, but never keep host.lock across a network call or a timer.
internal sealed class OfflineGeneration : IDisposable
{
    private IDisposable? _pin;
    private string? _stamp;

    internal object Observe(string root)
    {
        var data = ModuleManagementStore.DataDirectory(root);
        var reader = new PinnedDirectoryReader([data]);
        var next = reader.PinLinuxFile(Path.Combine(data, "module-management", "state.json"), out var stamp);
        if (_pin != null && stamp == _stamp)
        {
            next.Dispose();
            return _pin;
        }

        _pin?.Dispose();
        _stamp = stamp;
        _pin = next;
        // Compare tokens by reference. Even after disposing an old pin, no late
        // Docker callback can match a later use of the same numeric file ID.
        return next;
    }

    public void Dispose()
    {
        _pin?.Dispose();
        _pin = null;
    }
}

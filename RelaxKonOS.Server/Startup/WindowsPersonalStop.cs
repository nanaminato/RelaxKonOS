using System.Diagnostics;
using System.Runtime.Versioning;

namespace RelaxKonOS.Server.Startup;

// Limit graceful shutdown to the same Windows account and desktop session.
// The launcher independently checks the executable, PID and creation time.
[SupportedOSPlatform("windows")]
internal sealed class WindowsPersonalStop : IDisposable
{
    private readonly EventWaitHandle signal;
    private readonly RegisteredWaitHandle registration;

    internal WindowsPersonalStop(IHostApplicationLifetime lifetime)
    {
        using var process = Process.GetCurrentProcess();
        var name = $"RelaxKonOS.Personal.Stop.{process.Id}.{process.StartTime.ToFileTimeUtc()}";
        signal = new EventWaitHandle(false, EventResetMode.AutoReset, name,
            new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true }, out var created);
        if (!created)
        {
            signal.Dispose();
            throw new IOException("Personal shutdown signal already exists.");
        }
        registration = ThreadPool.RegisterWaitForSingleObject(signal,
            (_, _) => lifetime.StopApplication(), null, Timeout.Infinite, executeOnlyOnce: true);
    }

    public void Dispose()
    {
        registration.Unregister(null);
        signal.Dispose();
    }
}

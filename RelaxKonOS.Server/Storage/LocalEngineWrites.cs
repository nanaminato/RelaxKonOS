using System.Net.Sockets;

namespace RelaxKonOS.Server.Storage;

// Core owns this admission across collectible execution generations. The Git
// builder may use a private socket alias, so path strings cannot prove two
// engines are distinct. Existing Docker project and resource locks still
// decide which Docker changes can run together. Never wait on another module.
internal static class LocalEngineWrites
{
    private static readonly Lock Gate = new();
    private static IDisposable? host;
    private static bool building;
    private static int changes;

    internal static IDisposable? TryBuild()
    {
        lock (Gate)
        {
            if (building || changes != 0 || !TryOwnHost()) return null;
            building = true;
            return new Permit(true);
        }
    }

    internal static IDisposable? TryChange()
    {
        lock (Gate)
        {
            if (building || (changes == 0 && !TryOwnHost())) return null;
            ++changes;
            return new Permit(false);
        }
    }

    // Only one Core may write at a time. Docker operations in that Core share
    // ownership until the last one drains. Use a kernel name, independent of
    // the installation, account, TMPDIR and systemd PrivateTmp. No stale file
    // is ever removed on takeover. Losing the process releases the name, but
    // is not proof that an external operation has stopped.
    private static bool TryOwnHost()
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    socket.Bind(new UnixDomainSocketEndPoint("\0RelaxKonOS.LocalEngineWrites"));
                    host = socket;
                }
                catch { socket.Dispose(); throw; }
            }
            else
            {
                host = HostOperationLease.TryEnter("LocalEngineWrites", Guid.Empty);
            }
            return host != null;
        }
        catch (Exception ex) when (ex is SocketException or UnauthorizedAccessException or IOException
            or WaitHandleCannotBeOpenedException or PlatformNotSupportedException)
        {
            // A conflicting or inaccessible kernel object must not allow a
            // fallback to uncoordinated process-local writes.
            return false;
        }
    }

    private sealed class Permit(bool build) : IDisposable
    {
        private bool released;

        public void Dispose()
        {
            lock (Gate)
            {
                if (released) return;
                released = true;
                if (build) building = false;
                else --changes;
                if (!building && changes == 0)
                {
                    var previous = host!;
                    host = null;
                    previous.Dispose();
                }
            }
        }
    }
}

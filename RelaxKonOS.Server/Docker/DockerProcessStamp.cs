using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace RelaxKonOS.Server.Docker;

// Private journal evidence, never accepted over HTTP. A different resource revision or
// a Core restart cannot prove that a disconnected native command has stopped running.
internal sealed record DockerProcessStamp(Guid Boot, string Namespace, int Pid)
{
    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int ProbeProcess(int pid, int signal);

    internal static DockerProcessStamp? Capture(Socket socket) => Read(socket);
    internal static DockerProcessStamp? RunningService() => Read(null);

    private static int ServicePid()
    {
        if (File.ReadAllText("/proc/1/comm").Trim() != "systemd" ||
            !int.TryParse(File.ReadAllText("/run/docker.pid").Trim(), out var pid) || pid <= 1 ||
            !File.ReadLines($"/proc/{pid}/cgroup").Any(l => l.EndsWith(":/system.slice/docker.service", StringComparison.Ordinal)))
            return 0;
        return pid;
    }

    private static DockerProcessStamp? Read(Socket? socket)
    {
        if (!OperatingSystem.IsLinux()) return null;
        try
        {
            var boot = Guid.ParseExact(File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim(), "D");
            var ns = new FileInfo("/proc/self/ns/pid").LinkTarget;
            if (boot == Guid.Empty || string.IsNullOrEmpty(ns)) return null;
            int pid;
            if (socket == null)
            {
                pid = ServicePid();
            }
            else
            {
                Span<byte> credentials = stackalloc byte[12];
                // SOL_SOCKET / SO_PEERCRED, Linux struct ucred (pid, uid, gid).
                if (socket.GetRawSocketOption(1, 17, credentials) != credentials.Length ||
                    BitConverter.ToUInt32(credentials[4..]) != 0) return null;
                pid = BitConverter.ToInt32(credentials);
                if (pid == 1)
                {
                    // A systemd-activated socket reports the listener's credentials.
                    pid = ServicePid();
                    if (pid <= 1 || !File.ReadAllText($"/proc/{pid}/cmdline").Split('\0')
                        .Any(arg => arg is "fd://" or "-Hfd://" or "--host=fd://")) return null;
                }
            }
            if (pid <= 1 || File.ReadAllText($"/proc/{pid}/comm").Trim() != "dockerd" ||
                !File.ReadLines($"/proc/{pid}/status").Any(line => line == "Uid:\t0\t0\t0\t0")) return null;
            return new(boot, ns, pid);
        }
        catch (Exception ex) when (ex is IOException or SocketException or UnauthorizedAccessException or FormatException)
        {
            // No verified process identity.
            return null;
        }
    }

    internal bool SupersededBy(DockerProcessStamp? current)
    {
        if (!OperatingSystem.IsLinux() || current == null || Boot == Guid.Empty || current.Boot == Guid.Empty ||
            Pid <= 1 || current.Pid <= 1 || ProbeProcess(current.Pid, 0) != 0 && Marshal.GetLastPInvokeError() != 1)
            return false;
        if (Boot != current.Boot) return true;
        // A changed namespace, permission failure, zombie or reused PID is insufficient.
        return Namespace == current.Namespace && Pid != current.Pid &&
            ProbeProcess(Pid, 0) == -1 && Marshal.GetLastPInvokeError() == 3; // ESRCH
    }
}

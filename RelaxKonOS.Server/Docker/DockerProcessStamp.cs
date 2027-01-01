using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.Server.Docker;

// Private journal evidence, never accepted over HTTP. A different resource revision or
// a Core restart cannot prove that a disconnected native command has stopped running.
internal sealed partial record DockerProcessStamp(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? Boot,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Namespace,
    int Pid,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? WindowsCreated)
{
    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int ProbeProcess(int pid, int signal);

    [StructLayout(LayoutKind.Sequential)]
    private struct PollDescriptor
    {
        public int Descriptor;
        public short Events;
        public short ReturnedEvents;
    }

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern long PidfdOpen(long number, int pid, uint flags);

    [DllImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static extern int Poll(ref PollDescriptor descriptor, nuint count, int milliseconds);

    internal static DockerProcessStamp? Capture(Socket socket) => Read(socket);
    internal static DockerProcessStamp? RunningService() => OperatingSystem.IsWindows() ? RunningWindowsService() : Read(null);

    // Ephemeral observation evidence only. A recycled Linux PID must not inherit an
    // in-flight sample. This does not change the on-disk command recovery proof.
    internal Func<bool>? TrackObservation(bool requireService)
    {
        if (OperatingSystem.IsWindows())
            return WindowsCreated > 0 ? () => RunningService() == this : null;
        if (!OperatingSystem.IsLinux() || ReadTicks() is not { } started) return null;
        return () => (!requireService || RunningService() == this) && ReadTicks() == started;

        ulong? ReadTicks()
        {
            try { return ActiveStartTicks(Pid, File.ReadAllText($"/proc/{Pid}/stat")); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    internal static ulong? ActiveStartTicks(int pid, string stat)
    {
        // Field 22 is starttime. Verify the complete command field before indexing from state.
        var prefix = $"{pid} (dockerd) ";
        if (pid <= 1 || !stat.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var fields = stat[prefix.Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return fields.Length >= 20 && fields[0] is "S" or "R" or "D" or "I" &&
            ulong.TryParse(fields[19], System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var ticks) && ticks > 0 ? ticks : null;
    }

    private const string ServiceGroup = "/system.slice/docker.service";

    private static int ServicePid(bool activated = false)
    {
        const string path = "/run/docker.pid";
        if (File.ReadAllText("/proc/1/comm").Trim() != "systemd" ||
            new FileInfo(path).LinkTarget != null || Directory.Exists(path)) return 0;

        string value;
        try { value = File.ReadAllText(path).Trim(); }
        catch (Exception error) when (activated && error is UnauthorizedAccessException or FileNotFoundException)
        {
            // This is an already connected root-owned activation socket. Do not
            // let background probes use a service group to initiate activation.
            return ActivatedGroupPid();
        }

        // Never override readable contradictory evidence with a different PID.
        if (!int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                out var pid) || pid <= 1 ||
            !File.ReadLines($"/proc/{pid}/cgroup").Any(l => l.EndsWith(":" + ServiceGroup, StringComparison.Ordinal)))
            return 0;
        return pid;
    }

    private static int ActivatedGroupPid()
    {
        // Only the service's own cgroup v2 processes, never delegated children.
        var candidate = 0;
        var count = 0;
        foreach (var line in File.ReadLines("/sys/fs/cgroup" + ServiceGroup + "/cgroup.procs"))
        {
            if (++count > 128 || !int.TryParse(line, out var pid) || pid <= 1) return 0;
            if (File.ReadAllText($"/proc/{pid}/comm").Trim() != "dockerd") continue;
            if (candidate != 0 || !File.ReadLines($"/proc/{pid}/cgroup").Contains("0::" + ServiceGroup))
                return 0;
            candidate = pid;
        }
        return candidate;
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
                    pid = ServicePid(activated: true);
                    if (pid <= 1) return null;
                    var argv = File.ReadAllText($"/proc/{pid}/cmdline").Split('\0');
                    if (Path.GetFileName(argv[0]) != "dockerd" ||
                        !argv.Skip(1).Any(arg => arg is "-Hfd://" or "--host=fd://") &&
                        !argv.Zip(argv.Skip(1)).Any(pair => pair.First is "-H" or "--host" && pair.Second == "fd://") ||
                        ServicePid(activated: true) != pid) return null;
                }
            }
            if (pid <= 1 || File.ReadAllText($"/proc/{pid}/comm").Trim() != "dockerd" ||
                !File.ReadLines($"/proc/{pid}/status").Any(line => line == "Uid:\t0\t0\t0\t0")) return null;
            return new(boot, ns, pid, null);
        }
        catch (Exception ex) when (ex is IOException or SocketException or UnauthorizedAccessException or FormatException)
        {
            // No verified process identity.
            return null;
        }
    }

    internal bool SupersededBy(DockerProcessStamp? current)
    {
        if (current == null) return false;
        if (OperatingSystem.IsWindows()) return WindowsSupersededBy(current);
        if (!OperatingSystem.IsLinux() || WindowsCreated != null || current.WindowsCreated != null ||
            Boot == null || current.Boot == null || Boot == Guid.Empty || current.Boot == Guid.Empty ||
            Pid <= 1 || current.Pid <= 1 || ProbeProcess(current.Pid, 0) != 0 && Marshal.GetLastPInvokeError() != 1)
            return false;
        if (Boot != current.Boot) return true;
        if (string.IsNullOrEmpty(Namespace) || Namespace != current.Namespace || Pid == current.Pid) return false;
        if (ProbeProcess(Pid, 0) == -1)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == 3) return true; // ESRCH
            if (error != 1) return false; // EPERM alone proves nothing.
        }

        // A parent may keep the exited daemon waitable. A process pidfd (no
        // PIDFD_THREAD) reports POLLIN only after the entire group exits.
        // Never infer exit from a dead leader, a timeout or an inaccessible PID.
        if (RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64)) return false;
        var fd = PidfdOpen(434, Pid, 0);
        if (fd < 0) return false;
        using var handle = new SafeFileHandle((nint)fd, ownsHandle: true);
        var descriptor = new PollDescriptor { Descriptor = checked((int)fd), Events = 1 };
        var ready = Poll(ref descriptor, 1, 0);
        GC.KeepAlive(handle);
        return ready == 1 && descriptor.ReturnedEvents is 1 or 17; // POLLIN with optional POLLHUP
    }
}

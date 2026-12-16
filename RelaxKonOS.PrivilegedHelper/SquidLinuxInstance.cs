using System.Diagnostics;
using RelaxKonOS.Protocol.GatewayProxy;
using System.Globalization;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.PrivilegedHelper;

internal sealed partial class SquidLinuxSource
{
    internal static Task<SquidObservation> ObserveInstanceAsync(CancellationToken ct) =>
        SquidInstanceProbe.ObserveAsync(InspectInstanceAsync, new SquidLinuxSource(), ct);

    internal static async Task<SquidInstance> InspectInstanceAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux()) return new(SquidServiceState.Unsupported);
        var output = await CommandAsync("/usr/bin/systemctl", ["show", "--all", "--no-pager",
            "--property=Id,LoadState,ActiveState,MainPID,InvocationID,NeedDaemonReload,RootDirectory,RootImage,ExecStart",
            "squid.service"], ct);
        var unit = SquidInstanceProbe.ParseUnit(output);
        if (unit.State is SquidServiceState.Unknown or SquidServiceState.Absent) return new(unit.State);

        // Ubuntu alternatives may redirect the public binary. Only a fixed final target is accepted.
        var binary = File.ResolveLinkTarget(SquidInstanceProbe.Binary, true)?.FullName ?? SquidInstanceProbe.Binary;
        if (binary is not (SquidInstanceProbe.Binary or "/usr/sbin/squid-gnutls" or "/usr/sbin/squid-openssl"))
            return new(SquidServiceState.Unknown);
        using var executable = Open(binary, false, ct);
        var stamp = Inspect(executable, false).Stamp;
        var verifiedDefault = false;
        if (unit.Configuration == null)
        {
            if (!LinuxDistributionSupport.IsSquidPackageSupported()) return new(SquidServiceState.Unknown);
            var owners = await CommandAsync("/usr/bin/dpkg-query", ["-S", binary, SquidInstanceProbe.Default], ct);
            verifiedDefault = PackageDefault(owners, binary);
        }

        string? processStamp = null, commandLine = null;
        if (unit.State == SquidServiceState.Running)
        {
            var proc = "/proc/" + unit.Pid.ToString(CultureInfo.InvariantCulture);
            if (new DirectoryInfo(proc + "/root").LinkTarget != "/" ||
                new FileInfo("/proc/self/ns/mnt").LinkTarget is not { } mount ||
                new FileInfo(proc + "/ns/mnt").LinkTarget != mount) return new(SquidServiceState.Unknown);
            // Follow only this kernel-owned executable reference, never a configuration path.
            var fd = openat(-100, proc + "/exe", PathOnly | CloseOnExec);
            if (fd < 0) return new(SquidServiceState.Unknown);
            using var process = new SafeFileHandle((IntPtr)fd, true);
            processStamp = Inspect(process, false).Stamp;
            if (processStamp != stamp) return new(SquidServiceState.Unknown);
            using var args = File.OpenRead(proc + "/cmdline");
            commandLine = await ReadTextAsync(args, ct);
        }
        return SquidInstanceProbe.Bind(unit, stamp, processStamp, commandLine, verifiedDefault);
    }

    internal static bool PackageDefault(string owners, string binary)
    {
        var lines = owners.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        static bool Owns(string line, string path, bool config)
        {
            var parts = line.Split(": ", 2, StringSplitOptions.None);
            if (parts.Length != 2 || parts[1] != path) return false;
            var package = parts[0].Split(':');
            if (package.Length > 2 || package.Length == 2 && package[1] is not ("amd64" or "arm64")) return false;
            return package[0] is "squid" or "squid-openssl" || config && package[0] == "squid-common";
        }
        return lines.Length == 2 && lines.Any(line => Owns(line, binary, false)) &&
            lines.Any(line => Owns(line, SquidInstanceProbe.Default, true));
    }

    private static async Task<string> ReadTextAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[65537];
        var used = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken: ct);
        if (used == buffer.Length) throw new IOException();
        return new UTF8Encoding(false, true).GetString(buffer, 0, used);
    }

    private static async Task<string> CommandAsync(string binary, string[] args, CancellationToken ct)
    {
        using var pinned = Open(binary, false, ct);
        var stamp = Inspect(pinned, false).Stamp;
        var start = new ProcessStartInfo(binary)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = "/"
        };
        start.Environment.Clear();
        start.Environment["LC_ALL"] = "C";
        foreach (var argument in args) start.ArgumentList.Add(argument);
        ct.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new IOException();
        try
        {
            var output = ReadTextAsync(process.StandardOutput.BaseStream, ct);
            var error = ReadTextAsync(process.StandardError.BaseStream, ct);
            await Task.WhenAll(output, error, process.WaitForExitAsync(ct)).WaitAsync(ct);
            if (process.ExitCode != 0 || !string.IsNullOrWhiteSpace(await error)) throw new IOException();
            Recheck(binary, pinned, false, stamp, ct);
            return await output;
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }
}

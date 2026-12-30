using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RelaxKonOS.Server.WebServer.Native;

internal sealed record NginxSystemdState(int Pid, string Invocation, bool Running)
{
    internal static NginxSystemdState Parse(string service, string output)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = line.IndexOf('=');
            if (separator <= 0 || !fields.TryAdd(line[..separator], line[(separator + 1)..]))
                throw new InvalidDataException();
        }
        string Get(string key) => fields.GetValueOrDefault(key) ?? throw new InvalidDataException();
        if (Get("Id") != service || Get("LoadState") != "loaded" || Get("NeedDaemonReload") != "no"
            || !int.TryParse(Get("MainPID"), NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
            throw new InvalidDataException();
        if (pid == 0 && Get("ActiveState") == "inactive" && Get("SubState") == "dead")
            return new(0, "", false);
        var invocation = Get("InvocationID");
        if (pid <= 1 || Get("ActiveState") != "active" || Get("SubState") != "running"
            || !Guid.TryParseExact(invocation, "N", out var id) || id == Guid.Empty)
            throw new InvalidDataException();
        return new(pid, invocation, true);
    }
}

// Only inspect the manager-supplied main PID for the approved unit. No process enumeration,
// shell, Nginx invocation, environment expansion or fallback to an elevated identity.
internal static class NginxLinuxMaster
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[32769];
        var size = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, ct);
        if (size is 0 or > 32768) throw new InvalidDataException();
        return buffer[..size];
    }

    private static async Task<NginxSystemdState> QueryAsync(string service, CancellationToken ct)
    {
        var start = new ProcessStartInfo("/usr/bin/systemctl")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = "/", CreateNoWindow = true
        };
        start.Environment.Clear();
        start.Environment["LC_ALL"] = "C";
        start.ArgumentList.Add("--no-pager");
        start.ArgumentList.Add("--no-ask-password");
        start.ArgumentList.Add("show");
        start.ArgumentList.Add("--property=Id,LoadState,ActiveState,SubState,NeedDaemonReload,MainPID,InvocationID");
        start.ArgumentList.Add("--");
        start.ArgumentList.Add(service);
        using var process = Process.Start(start) ?? throw new IOException();
        try
        {
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
            var data = await ReadBoundedAsync(process.StandardOutput.BaseStream, ct);
            await process.WaitForExitAsync(ct);
            await errors;
            if (process.ExitCode != 0) throw new IOException();
            return NginxSystemdState.Parse(service, Utf8.GetString(data));
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) { }
            }
        }
    }

    // Only a stable inactive/dead service with no manual master is stopped.
    // nginx -t may leave an empty PID file. A stale, malformed or unreadable
    // nonempty file cannot establish that the package is idle.
    internal static async Task<bool> PackageRunningAsync(CancellationToken ct)
    {
        const string unit = "nginx.service";
        const string pidPath = "/run/nginx.pid";
        const string binary = "/usr/sbin/nginx";
        var service = await QueryAsync(unit, ct);
        var run = new NginxDirectorySource(["/run"]);
        async Task<int> MasterPidAsync()
        {
            try { _ = File.GetAttributes(pidPath); }
            catch (FileNotFoundException) { return 0; }
            var file = await run.ReadAsync(pidPath, 32, ct);
            if (file.Bytes.IsEmpty) return 0;
            if (!int.TryParse(Utf8.GetString(file.Bytes.Span).TrimEnd('\n'), NumberStyles.None,
                CultureInfo.InvariantCulture, out var pid) || pid <= 1)
                throw new InvalidDataException();
            return pid;
        }
        var pid = await MasterPidAsync();
        if (service.Running && pid != service.Pid) throw new InvalidDataException();
        var ticks = pid == 0 ? 0 : StartTicks(pid, await ProcAsync(pid, "stat", ct));
        if (pid != 0 && !NginxDirectorySource.SameLinuxImage(binary, $"/proc/{pid}/exe"))
            throw new InvalidDataException();
        if (service != await QueryAsync(unit, ct) || pid != await MasterPidAsync() ||
            pid != 0 && (ticks != StartTicks(pid, await ProcAsync(pid, "stat", ct)) ||
                !NginxDirectorySource.SameLinuxImage(binary, $"/proc/{pid}/exe"))) throw new InvalidDataException();
        return pid != 0;
    }

    private static async Task<string> ProcAsync(int pid, string file, CancellationToken ct)
    {
        await using var stream = File.OpenRead($"/proc/{pid}/{file}");
        return Utf8.GetString(await ReadBoundedAsync(stream, ct));
    }

    internal static ulong StartTicks(int pid, string stat)
    {
        // Linux /proc/PID/stat field 2 is parenthesized and may itself contain spaces or ')'.
        var end = stat.LastIndexOf(") ", StringComparison.Ordinal);
        if (!stat.StartsWith($"{pid} (", StringComparison.Ordinal) || end < 0) throw new InvalidDataException();
        var fields = stat[(end + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 20 || fields[0] is "Z" or "X"
            || !ulong.TryParse(fields[19], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) || ticks == 0)
            throw new InvalidDataException();
        return ticks;
    }

    internal static NginxLaunch Correlate(NginxLaunch definition, NginxSystemdState state, ulong ticks,
        string command, string executable)
    {
        if (!state.Running || ticks == 0 || executable != definition.Executable || !command.EndsWith('\0'))
            throw new InvalidDataException();
        var vector = command.TrimEnd('\0').Split('\0');
        IReadOnlyList<string> args;
        if (vector.Length == 1 && vector[0].StartsWith("nginx: master process ", StringComparison.Ordinal))
        {
            // Nginx rewrites argv into a display title. Never attempt to tokenize that string.
            // Only accept an exact rendering of a known vector with unambiguous option values.
            if (definition.Executable.Any(char.IsWhiteSpace)
                || vector[0] != "nginx: master process " + string.Join(' ', new[] { executable }.Concat(definition.Arguments)))
                throw new InvalidDataException();
            for (var i = 0; i < definition.Arguments.Count; i++)
            {
                var arg = definition.Arguments[i];
                if (arg.Any(char.IsWhiteSpace) && !(i > 0 && definition.Arguments[i - 1] == "-g")
                    && !arg.StartsWith("-g", StringComparison.Ordinal)) throw new InvalidDataException();
            }
            args = definition.Arguments;
        }
        else
        {
            if (vector[0] != executable || vector.Length > 33) throw new InvalidDataException();
            args = vector[1..];
        }
        var generation = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { state.Invocation, state.Pid, ticks, executable, args })));
        return definition with { Kind = NginxEvidenceKind.MasterProcess, Generation = generation, Arguments = args };
    }

    internal static async Task<NginxLaunch> ObserveAsync(string service, NginxLaunch definition, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux() || definition.Origin != "systemd:" + service
            || service != "nginx.service" || definition.Kind != NginxEvidenceKind.Service)
            throw new NotSupportedException();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        var token = timeout.Token;
        var state = await QueryAsync(service, token);
        if (!state.Running) return definition with { Kind = NginxEvidenceKind.StoppedService };
        var pid = state.Pid;
        var start = StartTicks(pid, await ProcAsync(pid, "stat", token));
        var image = $"/proc/{pid}/exe";
        var actual = new FileInfo(image).LinkTarget ?? throw new InvalidDataException();
        if (actual != definition.Executable || !NginxDirectorySource.SameLinuxImage(actual, image))
            throw new InvalidDataException();
        var launch = Correlate(definition, state, start, await ProcAsync(pid, "cmdline", token), actual);
        if (state != await QueryAsync(service, token) || start != StartTicks(pid, await ProcAsync(pid, "stat", token))
            || !NginxDirectorySource.SameLinuxImage(actual, image)) throw new InvalidDataException();
        return launch;
    }
}

internal sealed partial class NginxDirectorySource
{
    internal static bool SameLinuxImage(string path, string processImage)
    {
        using var opened = Open(path, false);
        const uint mask = 0x1105;
        if (statx(opened.Handle, "", 0x1000, mask, out var expected) != 0
            || statxPath(-100, processImage, 0, mask, out var actual) != 0
            || (actual.Mask & mask) != mask || (expected.Mask & mask) != mask) return false;
        return expected.Mount == actual.Mount && expected.Major == actual.Major && expected.Minor == actual.Minor
            && expected.Inode == actual.Inode && actual.Links == 1;
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "statx")]
    private static extern int statxPath(int fd, string path, int flags, uint mask, out Stat info);
}

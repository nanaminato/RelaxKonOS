using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace RelaxKonOS.Server.FileServices;

internal sealed record SambaServiceEntry(string Configuration, int Pid, string Invocation, string Command)
{
    private const string Binary = "/usr/sbin/smbd";
    private static readonly UTF8Encoding Strict = new(false, true);

    internal static SambaServiceEntry Parse(string output, Func<int, string[]> process, string? defaultConfig = null)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = line.IndexOf('=');
            if (separator <= 0 || !fields.TryAdd(line[..separator], line[(separator + 1)..]))
                throw new InvalidDataException();
        }
        string Get(string key) => fields.GetValueOrDefault(key) ?? throw new InvalidDataException();
        if (Get("Id") != "smbd.service" || Get("LoadState") != "loaded" || Get("NeedDaemonReload") != "no"
            || !int.TryParse(Get("MainPID"), NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
            throw new InvalidDataException();
        var running = pid > 1 && Get("ActiveState") == "active" && Get("SubState") == "running";
        if (!running && !(pid == 0 && Get("ActiveState") == "inactive" && Get("SubState") == "dead"))
            throw new InvalidDataException();
        var invocation = running ? Get("InvocationID") : "";
        if (running && (!Guid.TryParseExact(invocation, "N", out var id) || id == Guid.Empty))
            throw new InvalidDataException();

        // systemd provides the merged ExecStart, including drop-ins. Accept one direct executable only.
        var command = Get("ExecStart");
        const string start = "{ path=" + Binary + " ; argv[]=";
        if (!command.StartsWith(start, StringComparison.Ordinal) || command.Count(c => c == '{') != 1
            || command.Count(c => c == '}') != 1 || !command.EndsWith('}')) throw new InvalidDataException();
        var end = command.IndexOf(" ; ", start.Length, StringComparison.Ordinal);
        if (end <= start.Length) throw new InvalidDataException();
        var args = command[start.Length..end].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (args.Length == 0 || args[0] != Binary) throw new InvalidDataException();
        var hasOptions = args[^1] == "$SMBDOPTIONS";
        if (hasOptions && !running) throw new InvalidDataException();
        var declared = ConfigurationPath(hasOptions ? args[1..^1] : args[1..], defaultConfig);
        if (running)
        {
            var actual = process(pid);
            if (actual.Length == 0 || actual[0] != Binary) throw new InvalidDataException();
            var live = ConfigurationPath(actual[1..], defaultConfig);
            if (declared != live) throw new InvalidDataException();
        }
        return new(declared, pid, invocation, command);
    }

    internal static string? BuildDefault(string report)
    {
        var values = report.Split('\n', StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith("CONFIGFILE:", StringComparison.Ordinal))
            .Select(line => line["CONFIGFILE:".Length..].Trim()).ToArray();
        return values is ["/etc/samba/smb.conf"] ? values[0] : null;
    }

    private static string ConfigurationPath(string[] args, string? defaultConfig)
    {
        string? config = null;
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "-F" or "--foreground" or "--no-process-group" or "-D" or "--daemon") continue;
            if (config != null) throw new InvalidDataException();
            if (arg.StartsWith("--configfile=", StringComparison.Ordinal)) config = arg["--configfile=".Length..];
            else if (arg is "-s" or "--configfile" && i + 1 < args.Length) config = args[++i];
            else throw new InvalidDataException();
            if (!SambaDiskSource.Allowed(config)) throw new InvalidDataException();
        }
        return config ?? defaultConfig ?? throw new InvalidDataException();
    }

    internal static async Task<SambaServiceEntry> ReadAsync(CancellationToken ct)
    {
        var unit = await QueryAsync("/usr/bin/systemctl", ["--no-pager", "--no-ask-password", "show",
            "--property=Id,LoadState,NeedDaemonReload,MainPID,ActiveState,SubState,InvocationID,ExecStart", "--", "smbd.service"], ct);
        var defaultConfig = BuildDefault(await QueryAsync(Binary, ["--build-options"], ct));
        return Parse(unit, pid =>
        {
            var root = "/proc/" + pid.ToString(CultureInfo.InvariantCulture);
            if (new FileInfo(root + "/exe").LinkTarget != Binary) throw new InvalidDataException();
            using var stream = File.OpenRead(root + "/cmdline");
            var data = new byte[32769];
            var size = stream.ReadAtLeast(data, data.Length, false);
            if (size == 0 || size == data.Length || data[size - 1] != 0) throw new InvalidDataException();
            return Strict.GetString(data, 0, size - 1).Split('\0');
        }, defaultConfig);
    }

    private static async Task<string> QueryAsync(string executable, string[] arguments, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = "/", CreateNoWindow = true
        };
        start.Environment.Clear();
        start.Environment["LC_ALL"] = "C";
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException();
        try
        {
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
            var data = new byte[32769];
            var count = await process.StandardOutput.BaseStream.ReadAtLeastAsync(data, data.Length, false, ct);
            if (count == data.Length) throw new InvalidDataException();
            await process.WaitForExitAsync(ct);
            await errors;
            if (process.ExitCode != 0) throw new IOException();
            return Strict.GetString(data, 0, count);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }
}

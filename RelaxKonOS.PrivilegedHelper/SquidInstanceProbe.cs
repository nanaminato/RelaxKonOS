using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RelaxKonOS.PrivilegedHelper;

internal enum SquidServiceState { Unknown, Absent, Stopped, Running, Unsupported }
internal sealed record SquidInstance(SquidServiceState State, string? Entry = null, string? Identity = null)
{
    public override string ToString() => $"Squid service {State}";
}

internal sealed record SquidObservation(SquidInstance Instance, SquidNativeGraph? Graph, string? Problem);

internal static class SquidInstanceProbe
{
    internal const string Binary = "/usr/sbin/squid", Default = "/etc/squid/squid.conf";
    internal sealed record Unit(SquidServiceState State, int Pid, Guid Invocation, string? Configuration,
        string? Definition)
    {
        public override string ToString() => $"Squid unit {State}";
    }

    // Accept only a single systemd argument vector. Do not expand environment, quoting or shell syntax.
    internal static Unit ParseUnit(string output)
    {
        var unknown = new Unit(SquidServiceState.Unknown, 0, Guid.Empty, null, null);
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = line.Split('=', 2);
            if (pair.Length != 2 || !fields.TryAdd(pair[0], pair[1])) return unknown;
        }
        string? Get(string key) => fields.GetValueOrDefault(key);
        if (Get("Id") != "squid.service") return unknown;
        var inactive = Get("ActiveState") == "inactive" && Get("MainPID") == "0";
        if (Get("LoadState") == "not-found" && inactive) return unknown with { State = SquidServiceState.Absent };
        if (Get("LoadState") != "loaded" || Get("NeedDaemonReload") != "no" ||
            Get("RootDirectory") is not ("" or "/") || Get("RootImage") != "" ||
            Get("ExecStart") is not { } command) return unknown;
        var prefix = "{ path=" + Binary + " ; argv[]=";
        var end = command.IndexOf(" ; ignore_errors=", StringComparison.Ordinal);
        if (!command.StartsWith(prefix, StringComparison.Ordinal) || end <= prefix.Length ||
            !command.EndsWith('}') || command.AsSpan(1, command.Length - 2).IndexOfAny('{', '}') >= 0 ||
            !TryArguments(command[prefix.Length..end].Split(' '), out var config)) return unknown;
        var definition = command[..end];
        if (inactive) return new(SquidServiceState.Stopped, 0, Guid.Empty, config, definition);
        if (Get("ActiveState") != "active" ||
            !int.TryParse(Get("MainPID"), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 1 ||
            !Guid.TryParseExact(Get("InvocationID"), "N", out var invocation) || invocation == Guid.Empty) return unknown;
        return new(SquidServiceState.Running, pid, invocation, config, definition);
    }

    private static bool TryArguments(string[] args, out string? entry)
    {
        entry = null;
        if (args.Length is 0 or > 32 || args[0] != Binary) return false;
        for (int i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "--foreground" or "-N" or "-sYC" or "-s" or "-Y" or "-C") continue;
            if (!arg.StartsWith("-f", StringComparison.Ordinal) || entry != null) return false;
            if (arg == "-f" && ++i == args.Length) return false;
            entry = arg == "-f" ? args[i] : arg[2..];
            if (!SquidNativeGraph.Safe(entry)) return false;
        }
        return true;
    }

    internal static SquidInstance Bind(Unit unit, string binaryStamp, string? processStamp,
        string? commandLine, bool verifiedDefault)
    {
        var unknown = new SquidInstance(SquidServiceState.Unknown);
        if (unit.State is not (SquidServiceState.Running or SquidServiceState.Stopped) ||
            string.IsNullOrWhiteSpace(binaryStamp) || unit.Configuration == null && !verifiedDefault) return unknown;
        if (unit.State == SquidServiceState.Running)
        {
            if (binaryStamp != processStamp || commandLine == null || !commandLine.EndsWith('\0') ||
                !TryArguments(commandLine[..^1].Split('\0'), out var entry) || entry != unit.Configuration) return unknown;
        }
        else if (processStamp != null || commandLine != null) return unknown;
        var identity = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            unit.State, unit.Pid, unit.Invocation, unit.Definition, binaryStamp, commandLine, unit.Configuration
        }));
        return new(unit.State, unit.Configuration ?? Default, Convert.ToHexString(identity));
    }

    internal static async Task<SquidObservation> ObserveAsync(Func<CancellationToken, Task<SquidInstance>> inspect,
        ISquidSource source, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        SquidObservation Failure(string code) => new(new(SquidServiceState.Unknown), null, code);
        try
        {
            token.ThrowIfCancellationRequested();
            var first = await inspect(token).WaitAsync(token);
            if (first.Entry == null || first.Identity == null)
                return new(first, null, first.State == SquidServiceState.Unknown ? "instance_unknown" : null);
            var graph = await SquidNativeGraph.ObserveAsync(source, first.Entry, token);
            if (graph.Revision != null)
            {
                var confirmation = await SquidNativeGraph.ObserveAsync(source, first.Entry, token);
                if (confirmation.Revision != graph.Revision) return Failure("configuration_changed");
            }
            var last = await inspect(token).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            return first != last ? Failure("instance_changed") : new(first, graph, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeout.IsCancellationRequested)
        { return Failure("timeout"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
            or DecoderFallbackException or System.ComponentModel.Win32Exception or EntryPointNotFoundException
            or DllNotFoundException or PlatformNotSupportedException)
        { return Failure("instance_unknown"); }
    }
}

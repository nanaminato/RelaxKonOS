using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

public static partial class PrivilegedOperationExecutor
{
    private const string DockerSocketUnit = "docker.socket";
    private static readonly SemaphoreSlim DockerLifecycleGate = new(1, 1);

    private sealed record DockerUnitIdentity(string Service, string? Socket, string ServiceDropIns);
    private sealed record DockerInvocation(DockerUnitIdentity Units, int Pid, string Instance, bool SocketActive, string State,
        DockerServiceSample? Availability = null)
    {
        internal DockerDaemonObservation Observation()
        {
            var boot = Guid.ParseExact(File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim(), "D");
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { boot, Units, Pid, Instance, SocketActive, State });
            return new(Pid != 0, SocketActive, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }
    }

    // Observation must not open the Docker socket. A status read could itself wake a stopped daemon.
    private static async Task<PrivilegedOperationResult> DockerLifecycleAsync(DockerDaemonCommand? request)
    {
        if (!OperatingSystem.IsLinux()) return DockerFailure(PrivilegedProblemCode.UnsupportedOperation);
        if (!await DockerLifecycleGate.WaitAsync(0)) return DockerFailure(PrivilegedProblemCode.ResourceNotAllowed);
        try
        {
            var systemd = Directory.Exists(SystemdRuntimeDirectory);
            var executable = systemd ? SystemctlPath : File.Exists(OpenRcServicePath) ? OpenRcServicePath :
                File.Exists(DockerInitScriptPath) ? DockerInitScriptPath : ServicePath;
            if (!File.Exists(executable)) return DockerFailure(PrivilegedProblemCode.UnsupportedOperation);
            async Task<DockerInvocation?> Observe() => systemd
                ? await ObserveDockerInvocationAsync() : ObserveDockerInit(executable);

            var before = await Observe();
            if (before == null) return DockerFailure(PrivilegedProblemCode.ResourceNotAllowed);
            var facts = before.Observation();
            if (request == null) return new(true, DockerDaemon: facts);
            if (facts.Revision != request.ExpectedRevision || facts.Running == (request.Action == PrivilegedServiceAction.Start))
                return DockerFailure(PrivilegedProblemCode.PlanChanged);
            var command = request.Action switch
            {
                PrivilegedServiceAction.Start => "start",
                PrivilegedServiceAction.Stop => "stop",
                PrivilegedServiceAction.Restart => "restart",
                _ => throw new InvalidDataException()
            };

            // Stop the dedicated activation socket with the service. Never change enablement.
            string[] args = executable switch
            {
                SystemctlPath when command == "stop" && before.SocketActive => ["stop", DockerServiceUnit, DockerSocketUnit],
                SystemctlPath => [command, DockerServiceUnit],
                DockerInitScriptPath => [command],
                _ => [DockerServiceName, command]
            };
            var result = await RunFixedCommandAsync(executable, args, TimeSpan.FromSeconds(120),
                "docker service action failed");
            if (!result.Success) return result;

            var after = await Observe();
            if (after == null || before.Units != after.Units ||
                (command == "stop" ? after.Pid != 0 || after.SocketActive :
                    after.Pid == 0 || after.Instance == before.Instance ||
                    (after.Units.Socket != null && !after.SocketActive)))
                return DockerFailure(PrivilegedProblemCode.InternalError);
            return new(true, DockerDaemon: after.Observation());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
            or FormatException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return DockerFailure(PrivilegedProblemCode.InternalError);
        }
        finally { DockerLifecycleGate.Release(); }
    }

    private static DockerInvocation? ObserveDockerInit(string executable)
    {
        // A missing PID file alone does not prove the daemon has stopped.
        const string pidFile = "/run/docker.pid";
        var processes = Process.GetProcessesByName("dockerd");
        try
        {
            var identity = new DockerUnitIdentity(executable, null, string.Empty);
            if (processes.Length == 0 && !File.Exists(pidFile) && !File.Exists("/run/docker.sock"))
                return new(identity, 0, "", false, "");
            if (processes.Length != 1 || !File.Exists(pidFile)) return null;
            var process = processes[0];
            var pid = process.Id;
            if (pid <= 1 || new FileInfo(pidFile).LinkTarget != null ||
                File.ReadAllText(pidFile).Trim() != pid.ToString(CultureInfo.InvariantCulture) ||
                new FileInfo($"/proc/{pid}/exe").LinkTarget is not ("/usr/bin/dockerd" or "/usr/sbin/dockerd"))
                return null;
            return new(identity, pid, process.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture), false, "");
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    // A failed daemon is evidence for alerts only. Do not issue an engine control revision for it.
    private static async Task<PrivilegedOperationResult> ObserveDockerAvailabilityAsync()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists(SystemdRuntimeDirectory) || !File.Exists("/usr/bin/dockerd"))
            return DockerFailure(PrivilegedProblemCode.UnsupportedOperation);
        if (!await DockerLifecycleGate.WaitAsync(0)) return DockerFailure(PrivilegedProblemCode.ResourceNotAllowed);
        try
        {
            var state = await ObserveDockerInvocationAsync(includeFailed: true);
            return state?.Availability is { } sample ? new(true, DockerAvailability: sample)
                : DockerFailure(PrivilegedProblemCode.ResourceNotAllowed);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
            or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return DockerFailure(PrivilegedProblemCode.InternalError);
        }
        finally { DockerLifecycleGate.Release(); }
    }

    private static async Task<DockerInvocation?> ObserveDockerInvocationAsync(bool includeFailed = false)
    {
        var service = await ReadDockerUnitAsync(DockerServiceUnit,
            "ActiveState,SubState,MainPID,InvocationID,Requires,TriggeredBy" + (includeFailed
                ? ",FreezerState,ActiveEnterTimestampMonotonic,ActiveExitTimestampMonotonic,InactiveEnterTimestampMonotonic,InactiveExitTimestampMonotonic"
                : ""));
        var active = service["ActiveState"] == "active" && service["SubState"] == "running";
        var stopped = service["ActiveState"] == "inactive" && service["SubState"] == "dead";
        var failed = includeFailed && service["ActiveState"] == "failed" && service["SubState"] == "failed";
        if (!active && !stopped && !failed) return null;
        if (!int.TryParse(service["MainPID"], NumberStyles.None, CultureInfo.InvariantCulture, out var pid)) return null;
        var invocation = Guid.Empty;
        if (active)
        {
            if (pid <= 1 || !Guid.TryParseExact(service["InvocationID"], "N", out invocation) ||
                invocation == Guid.Empty || new FileInfo($"/proc/{pid}/exe").LinkTarget != "/usr/bin/dockerd")
                return null;
        }
        else if (pid != 0) return null;

        var required = service["Requires"].Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(DockerSocketUnit);
        if (service["TriggeredBy"] != (required ? DockerSocketUnit : "")) return null;
        string? socketId = null;
        var listening = false;
        var socketState = "";
        if (required)
        {
            var socket = await ReadDockerUnitAsync(DockerSocketUnit, "ActiveState,SubState,Triggers,Listen,Accept");
            if (socket["Triggers"] != DockerServiceUnit || socket["Accept"] != "no" ||
                socket["Listen"] != "/run/docker.sock (Stream)") return null;
            listening = socket["ActiveState"] == "active" && socket["SubState"] is "listening" or "running";
            if (!listening && (active || socket["ActiveState"] != "inactive" || socket["SubState"] != "dead"))
                return null;
            socketId = UnitIdentity(socket);
            socketState = socket["StateChangeTimestampMonotonic"];
        }
        var units = new DockerUnitIdentity(string.Join('\n', service["FragmentPath"], service["UnitFileState"]),
            socketId, service["DropInPaths"]);
        DockerServiceSample? availability = null;
        if (includeFailed)
        {
            if (!Guid.TryParseExact(File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim(), "D", out var boot)
                || boot == Guid.Empty) return null;
            var scope = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { boot, units })));
            var state = active ? DockerExecutionProbe.Read(pid, service["FreezerState"]) : DockerServiceState.Inactive;
            if (state == null) return null;
            availability = new(state.Value, scope, Stamp("ActiveEnter"), Stamp("ActiveExit"),
                Stamp("InactiveEnter"), Stamp("InactiveExit"));
        }
        return new(units, pid, invocation.ToString("N"), listening,
            $"{service["StateChangeTimestampMonotonic"]}:{socketState}", availability);

        long Stamp(string name) => long.TryParse(service[name + "TimestampMonotonic"], NumberStyles.None,
            CultureInfo.InvariantCulture, out var value) ? value : throw new InvalidDataException();

        static string UnitIdentity(Dictionary<string, string> fields) =>
            string.Join('\n', fields["FragmentPath"], fields["DropInPaths"], fields["UnitFileState"]);
    }

    private static async Task<Dictionary<string, string>> ReadDockerUnitAsync(string unit, string properties)
    {
        var keys = "Id,LoadState,FragmentPath,DropInPaths,UnitFileState,NeedDaemonReload,Job,StateChangeTimestampMonotonic," + properties;
        var result = await RunFixedCommandWithOutputAsync(SystemctlPath,
            ["show", "--all", "--property=" + keys, unit], "docker systemd observation failed");
        if (!result.Success || string.IsNullOrEmpty(result.OutputBase64)) throw new InvalidDataException();
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var text = Encoding.UTF8.GetString(Convert.FromBase64String(result.OutputBase64));
        foreach (var line in text.Split('\n'))
        {
            var separator = line.IndexOf('=');
            if (separator <= 0 || !fields.TryAdd(line[..separator], line[(separator + 1)..]))
                throw new InvalidDataException();
        }
        var expected = keys.Split(',');
        if (fields.Count != expected.Length || !expected.All(fields.ContainsKey) || fields["Id"] != unit ||
            fields["LoadState"] != "loaded" || fields["NeedDaemonReload"] != "no" || fields["Job"] != "" ||
            !Path.IsPathFullyQualified(fields["FragmentPath"]) || Path.GetFileName(fields["FragmentPath"]) != unit)
            throw new InvalidDataException();
        return fields;
    }
}

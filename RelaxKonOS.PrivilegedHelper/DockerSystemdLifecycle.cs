using System.Globalization;
using System.Text;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

public static partial class PrivilegedOperationExecutor
{
    private const string DockerSocketUnit = "docker.socket";
    private static readonly SemaphoreSlim DockerLifecycleGate = new(1, 1);

    private sealed record DockerUnitIdentity(string Service, string? Socket);
    private sealed record DockerInvocation(DockerUnitIdentity Units, int Pid, Guid Invocation, bool SocketActive);

    private static async Task<PrivilegedOperationResult> ApplyDockerSystemdAsync(string command)
    {
        if (!await DockerLifecycleGate.WaitAsync(0)) return DockerFailure(PrivilegedProblemCode.ResourceNotAllowed);
        try
        {
            var before = await ObserveDockerInvocationAsync();
            if (before == null || (before.Pid == 0) != (command == "start"))
                return DockerFailure(PrivilegedProblemCode.ResourceNotAllowed);

            // A status read opens the Docker socket. Leaving its activation unit listening
            // would immediately undo a confirmed stop. Never change enablement or unit files.
            string[] args = command == "stop" && before.SocketActive
                ? ["stop", DockerServiceUnit, DockerSocketUnit] : [command, DockerServiceUnit];
            var result = await RunFixedCommandAsync(SystemctlPath, args, TimeSpan.FromSeconds(120),
                "docker systemd service action failed");
            if (!result.Success) return result;

            var after = await ObserveDockerInvocationAsync();
            if (after == null || before.Units != after.Units ||
                (command == "stop" ? after.Pid != 0 || after.SocketActive :
                    after.Pid == 0 || after.Invocation == before.Invocation ||
                    (after.Units.Socket != null && !after.SocketActive)))
                return DockerFailure(PrivilegedProblemCode.InternalError);
            return result;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
            or FormatException or System.ComponentModel.Win32Exception)
        {
            return DockerFailure(PrivilegedProblemCode.InternalError);
        }
        finally { DockerLifecycleGate.Release(); }
    }

    private static async Task<DockerInvocation?> ObserveDockerInvocationAsync()
    {
        var service = await ReadDockerUnitAsync(DockerServiceUnit,
            "ActiveState,SubState,MainPID,InvocationID,Requires,TriggeredBy");
        var active = service["ActiveState"] == "active" && service["SubState"] == "running";
        var stopped = service["ActiveState"] == "inactive" && service["SubState"] == "dead";
        if (!active && !stopped) return null;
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
        if (required)
        {
            var socket = await ReadDockerUnitAsync(DockerSocketUnit, "ActiveState,SubState,Triggers,Listen,Accept");
            if (socket["Triggers"] != DockerServiceUnit || socket["Accept"] != "no" ||
                socket["Listen"] != "/run/docker.sock (Stream)") return null;
            listening = socket["ActiveState"] == "active" && socket["SubState"] is "listening" or "running";
            if (!listening && (active || socket["ActiveState"] != "inactive" || socket["SubState"] != "dead"))
                return null;
            socketId = UnitIdentity(socket);
        }
        return new(new(UnitIdentity(service), socketId), pid, invocation, listening);

        static string UnitIdentity(Dictionary<string, string> fields) =>
            string.Join('\n', fields["FragmentPath"], fields["DropInPaths"], fields["UnitFileState"]);
    }

    private static async Task<Dictionary<string, string>> ReadDockerUnitAsync(string unit, string properties)
    {
        var keys = "Id,LoadState,FragmentPath,DropInPaths,UnitFileState,NeedDaemonReload,Job," + properties;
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

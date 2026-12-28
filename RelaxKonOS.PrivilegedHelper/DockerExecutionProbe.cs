using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

// An active service can still be unable to execute any code. Never connect
// to the activation socket to test it, even when systemd says "running".
internal static class DockerExecutionProbe
{
    internal static DockerServiceState? Read(int pid, string freezer)
    {
        if (pid <= 1) return null;
        var root = $"/proc/{pid}";
        var state = Classify(freezer, File.ReadLines($"{root}/status"), Threads());
        return new FileInfo($"{root}/exe").LinkTarget == "/usr/bin/dockerd" ? state : null;

        IEnumerable<IEnumerable<string>> Threads()
        {
            foreach (var path in Directory.EnumerateDirectories($"{root}/task"))
                yield return File.ReadLines(Path.Combine(path, "status"));
        }
    }

    internal static DockerServiceState? Classify(string freezer, IEnumerable<string> leader,
        IEnumerable<IEnumerable<string>> threads)
    {
        if (freezer is "frozen" or "frozen-by-parent") return DockerServiceState.Suspended;
        if (freezer != "running") return null;
        switch (State(leader))
        {
            case 'R' or 'S': return DockerServiceState.Running;
            case 'T':
                // Confirm a group stop. A partial stop, debugger pause or task
                // disappearing mid-scan cannot establish an outage or recovery.
                var count = 0;
                foreach (var thread in threads)
                    if (++count > 4096 || State(thread) != 'T') return null;
                return count > 0 ? DockerServiceState.Suspended : null;
            default: return null;
        }
    }

    private static char? State(IEnumerable<string> status)
    {
        foreach (var line in status)
            if (line.StartsWith("State:\t", StringComparison.Ordinal))
                return line.Length >= 9 && line[8] == ' ' ? line[7] : null;
        return null;
    }
}

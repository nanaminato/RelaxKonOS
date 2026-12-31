using System.Diagnostics;

namespace RelaxKonOS.ServerModule;

// Linked into Core and the collectible Git and Docker assemblies. The host supplies
// the directory and retains its own lease until process cleanup completes.
internal static class LinuxDockerCommand
{
    internal static void Configure(ProcessStartInfo start, string nativeWriteDirectory)
    {
        // Keep the shared lock across exec, including after a Core crash. The
        // trailing /. requires an existing directory. No command text comes
        // from the request. Do not launch Docker on EOF before admission.
        var executable = start.FileName;
        if (string.IsNullOrWhiteSpace(executable) || executable[0] == '-' || start.ArgumentList.Count != 0)
            throw new ArgumentException("Expected a command path before its arguments.", nameof(start));
        start.Environment.Remove("BASH_ENV");
        start.Environment.Remove("ENV");
        start.FileName = "/bin/sh";
        PrependLock(start, nativeWriteDirectory);
        foreach (var part in new[] { "-c", """printf R && IFS= read -r go && [ "$go" = go ] && exec "$@" """, "engine-write", executable })
            start.ArgumentList.Add(part);
    }

    internal static void PrependLock(ProcessStartInfo start, string nativeWriteDirectory)
    {
        var command = start.FileName;
        start.FileName = "/usr/bin/flock";
        start.RedirectStandardInput = true;
        foreach (var part in new[] { "--shared", "--nonblock", "--no-fork", nativeWriteDirectory + "/.", command })
            start.ArgumentList.Add(part);
    }

    internal static async Task<bool> AdmitAsync(Process process, CancellationToken ct)
    {
        // Wait until the lock is held before sending permission. If
        // Core dies before this point the child only sees a closed pipe.
        var ready = new char[1];
        if (await process.StandardOutput.ReadAsync(ready.AsMemory(), ct) != 1 || ready[0] != 'R')
            return false;
        ct.ThrowIfCancellationRequested();
        await process.StandardInput.WriteLineAsync("go");
        process.StandardInput.Close();
        return true;
    }
}

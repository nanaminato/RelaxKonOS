using System.Diagnostics;

namespace RelaxKonOS.ServerModule;

// Linked into the collectible Git and Docker assemblies. The host supplies
// the directory and retains its own lease until process cleanup completes.
internal static class LinuxDockerCommand
{
    internal static void Configure(ProcessStartInfo start, string nativeWriteDirectory)
    {
        // Keep the shared lock across exec, including after a Core crash. The
        // trailing /. requires an existing directory. No command text comes
        // from the request. Do not launch Docker on EOF before admission.
        start.FileName = "/usr/bin/flock";
        start.RedirectStandardInput = true;
        start.Environment.Remove("BASH_ENV");
        start.Environment.Remove("ENV");
        foreach (var part in new[] { "--shared", "--nonblock", "--no-fork", nativeWriteDirectory + "/.",
            "/bin/sh", "-c", """printf R && IFS= read -r go && [ "$go" = go ] && exec docker "$@" """, "engine-write" })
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

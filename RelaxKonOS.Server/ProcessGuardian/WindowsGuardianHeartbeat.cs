using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using RelaxKonOS.Protocol.ProcessGuardian;

namespace RelaxKonOS.Server.ProcessGuardian;

[SupportedOSPlatform("windows")]
internal static class WindowsGuardianHeartbeat
{
    internal static Task<bool> ProbeAsync(CancellationToken ct) =>
        ReadAsync(GuardianHeartbeat.Pipe, () => WindowsServiceProcess.RunningPid("RelaxKonOSGuardian"), ct);

    internal static async Task<bool> ReadAsync(string name, Func<int> servicePid, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.In, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Anonymous);
        try
        {
            await pipe.ConnectAsync(timeout.Token);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid) || pid <= 4 || pid != servicePid())
                return false;
            var status = new byte[1];
            return await pipe.ReadAsync(status, timeout.Token) == 1 && status[0] == GuardianHeartbeat.Healthy &&
                pid == servicePid();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException) { return false; }
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);
}

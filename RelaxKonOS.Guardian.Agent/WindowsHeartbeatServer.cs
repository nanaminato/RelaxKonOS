using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Protocol.ProcessGuardian;

namespace RelaxKonOS.Guardian.Agent;

[SupportedOSPlatform("windows")]
internal static class WindowsHeartbeatServer
{
    private const string WatchSid = "S-1-5-80-2999077168-3703600517-674606217-2574407306-3066540918";

    internal static NamedPipeServerStream Listen(string name)
    {
        var acl = new PipeSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WatchSid),
            PipeAccessRights.Read, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, acl);
    }

    internal static async Task RunAsync(WorkloadSupervisor supervisor, ILogger log, CancellationToken ct)
    {
        var warned = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var pipe = Listen(GuardianHeartbeat.Pipe);
                await pipe.WaitForConnectionAsync(ct);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                var reply = await supervisor.HandleAsync(new(string.Empty, "status"), timeout.Token);
                var healthy = reply is { Success: true, Status: { IsInstalled: true, IsRunning: true, ProblemCode: "" } };
                await pipe.WriteAsync(new byte[] { healthy ? GuardianHeartbeat.Healthy : GuardianHeartbeat.Unhealthy }, timeout.Token);
                warned = false;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                if (!warned) log.LogWarning("Heartbeat unavailable ({FailureType}). Retrying.", ex.GetType().Name);
                warned = true;
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
        }
    }
}

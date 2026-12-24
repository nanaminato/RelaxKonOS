using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ProcessGuardian;
using RelaxKonOS.Protocol.Observability;

namespace RelaxKonOS.Guardian.Agent;

/// <summary>Local, authenticated IPC server. Named pipes map to Unix domain sockets on Unix.</summary>
internal sealed class GuardianPipeServer(GuardianAgentOptions options, WorkloadSupervisor supervisor,
    ScriptTaskSupervisor scripts, ILogger<GuardianPipeServer> logger)
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await using var pipe = CreatePipe();
            do
            {
                await pipe.WaitForConnectionAsync(cancellationToken);
                await HandleAsync(pipe, cancellationToken);
                if (OperatingSystem.IsWindows()) break;
                // Unix clients may already be queued on this listening socket. Disposing
                // the server here would reset those connections before their first read.
                pipe.Disconnect();
            } while (!cancellationToken.IsCancellationRequested);
        }
    }

    private NamedPipeServerStream CreatePipe()
    {
        if (OperatingSystem.IsWindows() && !options.UserMode
            && !string.IsNullOrWhiteSpace(options.ProtectedServerMonitor.ServiceName))
            return CreateWindowsServicePipe();
        return new NamedPipeServerStream(options.PipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    }

    [SupportedOSPlatform("windows")]
    private NamedPipeServerStream CreateWindowsServicePipe()
    {
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        var serverIdentity = (SecurityIdentifier)new NTAccount("NT SERVICE", options.ProtectedServerMonitor.ServiceName!)
            .Translate(typeof(SecurityIdentifier));
        security.AddAccessRule(new PipeAccessRule(serverIdentity, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(options.PipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    private async Task HandleAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, leaveOpen: true);
        string? line;
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            try { line = await reader.ReadLineAsync(deadline.Token); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return; }
            catch (IOException) { return; }
        }
        if (line is null) return;
        GuardianAgentResponse response;
        try
        {
            var request = JsonSerializer.Deserialize<GuardianAgentRequest>(line, RelaxKonOsJsonOptions.Default);
            if (request?.SharedSecret is null || !CryptographicEquals(request.SharedSecret, options.SharedSecret))
            {
                logger.LogWarning(new EventId(1301, "privileged.transport.rejected"), "Guardian IPC authentication was rejected. CorrelationId={CorrelationId}", Guid.NewGuid());
                response = new GuardianAgentResponse(false, "guardian.ipc_unauthorized");
            }
            else if (string.IsNullOrWhiteSpace(request.Command))
                response = new GuardianAgentResponse(false, "guardian.ipc_invalid_request");
            else if (request.Correlation is null || !request.Correlation.IsValid())
            {
                logger.LogWarning(new EventId(1301, "privileged.transport.rejected"), "Guardian IPC correlation metadata was rejected. CorrelationId={CorrelationId}", Guid.NewGuid());
                response = new GuardianAgentResponse(false, "guardian.ipc_invalid_correlation");
            }
            else
            {
                using var scope = logger.BeginScope(new Dictionary<string, object?>
                {
                    ["correlationId"] = request.Correlation.CorrelationId,
                    ["operationId"] = request.Correlation.OperationId,
                    ["action"] = request.Correlation.Action,
                    ["component"] = "guardian"
                });
                response = request.Command.StartsWith("script-", StringComparison.Ordinal)
                    ? await scripts.HandleAsync(request, cancellationToken)
                    : await supervisor.HandleAsync(request, cancellationToken);
            }
        }
        catch (JsonException) { response = new GuardianAgentResponse(false, "guardian.ipc_invalid_request"); }
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            var bytes = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(response, RelaxKonOsJsonOptions.Default) + "\n");
            await stream.WriteAsync(bytes, deadline.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        catch (IOException)
        {
            // A disconnected caller must reconcile the original operation. Never dispatch it twice.
            logger.LogDebug("Guardian IPC caller disconnected before receiving the response.");
        }
    }

    private static bool CryptographicEquals(string left, string right)
    {
        var a = System.Text.Encoding.UTF8.GetBytes(left); var b = System.Text.Encoding.UTF8.GetBytes(right);
        return a.Length == b.Length && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(a, b);
    }
}

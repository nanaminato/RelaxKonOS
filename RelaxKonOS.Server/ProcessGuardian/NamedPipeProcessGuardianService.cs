using System.IO.Pipes;
using System.Net.Sockets;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ProcessGuardian;
using RelaxKonOS.Protocol.Observability;
using RelaxKonOS.Server.Observability;

namespace RelaxKonOS.Server.ProcessGuardian;

/// <summary>Server-to-Agent local IPC adapter. The server never launches or owns child processes.</summary>
public sealed class NamedPipeProcessGuardianService(GuardianAgentOptions options, ICorrelationContextAccessor? correlation = null) : IProcessGuardianService
{
    // The agent intentionally exposes a single pipe instance. This service is a singleton
    // shared by endpoints and the log broadcaster, so its IPC requests must be queued.
    private readonly SemaphoreSlim _pipeGate = new(1, 1);

    public async Task<GuardianStatusDto> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(new GuardianAgentRequest(options.SharedSecret, "status"), cancellationToken);
        return response?.Status ?? new GuardianStatusDto(false, false, response?.ProblemCode ?? "guardian.agent_unavailable", null);
    }

    public async Task<IReadOnlyList<GuardianWorkloadDto>> ListWorkloadsAsync(CancellationToken cancellationToken = default)
        {
        var response = await SendAsync(new GuardianAgentRequest(options.SharedSecret, "list"), cancellationToken);
        return ReadResult(response, response?.Workloads);
    }

    public async Task<GuardianAgentResponse> GetDefinitionAsync(string workloadId, CancellationToken cancellationToken = default)
        => await SendAsync(new GuardianAgentRequest(options.SharedSecret, "definition", workloadId), cancellationToken) ?? new GuardianAgentResponse(false, "guardian.agent_unavailable");

    public async Task<GuardianAgentResponse> UpsertAsync(ProcessDefinitionDto definition, CancellationToken cancellationToken = default)
        => await SendAsync(new GuardianAgentRequest(options.SharedSecret, "upsert", Definition: definition), cancellationToken) ?? new GuardianAgentResponse(false, "guardian.agent_unavailable");

    public async Task<GuardianAgentResponse> RestoreAsync(ProcessDefinitionDto definition, CancellationToken cancellationToken = default)
        => await SendAsync(new GuardianAgentRequest(options.SharedSecret, "restore", Definition: definition), cancellationToken) ?? new GuardianAgentResponse(false, "guardian.agent_unavailable");

    public async Task<GuardianAgentResponse> DeleteAsync(string workloadId, CancellationToken cancellationToken = default)
        => await SendAsync(new GuardianAgentRequest(options.SharedSecret, "delete", workloadId), cancellationToken) ?? new GuardianAgentResponse(false, "guardian.agent_unavailable");

    public async Task<GuardianAgentResponse> ApplyActionAsync(string workloadId, string action, CancellationToken cancellationToken = default)
    {
        if (action is not ("start" or "stop" or "restart")) return new GuardianAgentResponse(false, "guardian.validation_failed");
        return await SendAsync(new GuardianAgentRequest(options.SharedSecret, action, workloadId), cancellationToken) ?? new GuardianAgentResponse(false, "guardian.agent_unavailable");
    }

    public async Task<IReadOnlyList<GuardianLogEntryDto>> ListLogsAsync(string workloadId, CancellationToken cancellationToken = default)
        {
        var response = await SendAsync(new GuardianAgentRequest(options.SharedSecret, "logs", workloadId), cancellationToken);
        return ReadResult(response, response?.Logs);
    }

    public async Task<IReadOnlyList<GuardianAuditEntryDto>> ListAuditAsync(CancellationToken cancellationToken = default)
        {
        var response = await SendAsync(new GuardianAgentRequest(options.SharedSecret, "audit"), cancellationToken);
        return ReadResult(response, response?.Audits);
    }

    private static IReadOnlyList<T> ReadResult<T>(GuardianAgentResponse? response, IReadOnlyList<T>? value)
    {
        if (response is null) throw new GuardianReadException("guardian.agent_unavailable");
        if (!response.Success) throw new GuardianReadException(response.ProblemCode);
        return value ?? throw new GuardianReadException("guardian.agent_invalid_response");
    }

    public async Task<GuardianAgentResponse> ListScriptsAsync(string ownerIdentity, CancellationToken cancellationToken = default)
        => await SendAsync(new GuardianAgentRequest(options.SharedSecret, "script-list", OwnerIdentity: ownerIdentity), cancellationToken)
            ?? new GuardianAgentResponse(false, "guardian.agent_unavailable");
    public async Task<GuardianAgentResponse> GetScriptAsync(string ownerIdentity, string id, CancellationToken cancellationToken = default)
        => await SendAsync(new GuardianAgentRequest(options.SharedSecret, "script-get", id, OwnerIdentity: ownerIdentity), cancellationToken)
            ?? new GuardianAgentResponse(false, "guardian.agent_unavailable");
    public async Task<GuardianAgentResponse> SubmitScriptAsync(ScriptTaskDefinitionDto definition, CancellationToken cancellationToken = default)
        => await SendAsync(new GuardianAgentRequest(options.SharedSecret, "script-submit", Script: definition,
            OwnerIdentity: definition.OwnerIdentity), cancellationToken) ?? new GuardianAgentResponse(false, "guardian.agent_unavailable");
    public async Task<GuardianAgentResponse> CancelScriptAsync(string ownerIdentity, string id, CancellationToken cancellationToken = default)
        => await SendAsync(new GuardianAgentRequest(options.SharedSecret, "script-cancel", id, OwnerIdentity: ownerIdentity), cancellationToken)
            ?? new GuardianAgentResponse(false, "guardian.agent_unavailable");

    internal bool EventsEnabled => options.Enabled && !string.IsNullOrWhiteSpace(options.SharedSecret);
    internal Guid AgentResourceId => ResourceIdForPipe(options.PipeName);

    internal static Guid ResourceIdForPipe(string pipeName) => new(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes("guardian-agent\n" + pipeName)).AsSpan(0, 16));

    internal async Task<GuardianEventBatch> ReadEventsAsync(GuardianEventCursor cursor, CancellationToken ct)
    {
        var response = await SendAsync(new(options.SharedSecret, "events-read-v1", EventCursor: cursor), ct);
        if (response is not { Success: true, Events: { } page }) throw new IOException("Guardian event journal unavailable.");
        return page;
    }

    // A user can occupy a disconnected Unix pipe name. Never send an offline probe
    // credential until Linux has identified the connected peer as the system Agent.
    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "getsockopt", SetLastError = true)]
    private static extern int PeerCredentials(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, int level, int option,
        out LinuxPeer value, ref uint length);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private readonly record struct LinuxPeer(int Pid, uint Uid, uint Gid);

    private static bool InstalledPeer(NamedPipeClientStream pipe)
    {
        uint length = 12;
        return OperatingSystem.IsLinux() && PeerCredentials(pipe.SafePipeHandle, 1, 17, out var peer, ref length) == 0
            && length == 12 && peer is { Pid: > 1, Uid: 0 }
            && File.ReadLines($"/proc/{peer.Pid}/cgroup").Any(line =>
                line.EndsWith("/system.slice/relaxkonos-guardian.service", StringComparison.Ordinal));
    }

    internal async Task<bool> ProbeInstalledAgentAsync(CancellationToken ct)
    {
        var reply = await SendAsync(new(options.SharedSecret, "status"), ct, requireInstalledPeer: true);
        return reply is { Success: true, Status: { IsInstalled: true, IsRunning: true, ProblemCode: "" } };
    }

    private async Task<GuardianAgentResponse?> SendAsync(GuardianAgentRequest request, CancellationToken cancellationToken,
        bool requireInstalledPeer = false)
    {
        if (!options.Enabled) return new GuardianAgentResponse(false, "guardian.agent_not_installed");
        if (string.IsNullOrWhiteSpace(options.SharedSecret)) return new GuardianAgentResponse(false, "guardian.agent_not_configured");
        request = request with
        {
            Correlation = request.Correlation ?? (correlation?.Current is { } ambient
                ? new CorrelationContext(ambient.CorrelationId, ambient.OperationId, "guardian.workload.change")
                : CorrelationContext.Create(action: "guardian.workload.change"))
        };
        await _pipeGate.WaitAsync(cancellationToken);
        try
        {
            await using var pipe = new NamedPipeClientStream(".", options.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            await pipe.ConnectAsync(timeout.Token);
            if (requireInstalledPeer && !InstalledPeer(pipe)) return null;
            using var reader = new StreamReader(pipe, leaveOpen: true);
            await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync(JsonSerializer.Serialize(request, RelaxKonOsJsonOptions.Default));
            var line = await reader.ReadLineAsync(timeout.Token);
            return string.IsNullOrWhiteSpace(line) ? null : JsonSerializer.Deserialize<GuardianAgentResponse>(line, RelaxKonOsJsonOptions.Default);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return new GuardianAgentResponse(false, "guardian.agent_timeout"); }
        catch (UnauthorizedAccessException) { return new GuardianAgentResponse(false, "guardian.agent_permission_denied"); }
        catch (SocketException exception) { return new GuardianAgentResponse(false,
            exception.SocketErrorCode == SocketError.AccessDenied ? "guardian.agent_permission_denied" : "guardian.agent_unavailable"); }
        catch (IOException) { return new GuardianAgentResponse(false, "guardian.agent_unavailable"); }
        catch (JsonException) { return new GuardianAgentResponse(false, "guardian.agent_invalid_response"); }
        finally { _pipeGate.Release(); }
    }
}

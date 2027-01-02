using RelaxKonOS.AppSDK;
using System.Net.Http.Json;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ProcessGuardian;

namespace RelaxKonOS.Client.Apps.ProcessGuardian;

public sealed class ProcessGuardianClient(HttpClient http, IAuthSession session) : IServerGuardian
{
    public Task<GuardianStatusDto> GetStatusAsync(CancellationToken cancellationToken = default) => SendAsync<GuardianStatusDto>(ProcessGuardianApiRoutes.Status, cancellationToken);
    public Task<IReadOnlyList<GuardianWorkloadDto>> ListWorkloadsAsync(CancellationToken cancellationToken = default) => SendAsync<IReadOnlyList<GuardianWorkloadDto>>(ProcessGuardianApiRoutes.Workloads, cancellationToken);
    public Task<GuardianAgentResponse> GetDefinitionAsync(string id, CancellationToken cancellationToken = default) => SendAsync<GuardianAgentResponse>(ProcessGuardianApiRoutes.Workload.Replace("{id}", Uri.EscapeDataString(id)), cancellationToken);
    public Task<GuardianBackup> BackupAsync(string id, CancellationToken cancellationToken = default) =>
        SendAsync<GuardianBackup>(HttpMethod.Post, ProcessGuardianApiRoutes.Backup.Replace("{id}", Uri.EscapeDataString(id)), null, cancellationToken);
    public Task<GuardianRestoreReceipt> RestoreAsync(GuardianBackup backup, CancellationToken cancellationToken = default) =>
        SendAsync<GuardianRestoreReceipt>(HttpMethod.Post, ProcessGuardianApiRoutes.Restore, backup, cancellationToken);
    public Task<GuardianAgentResponse> UpsertAsync(ProcessDefinitionDto definition, CancellationToken cancellationToken = default) =>
        SubmitDefinitionAsync(new UpsertGuardianWorkloadRequest(definition), cancellationToken);

    internal Task<GuardianAgentResponse> SubmitDefinitionAsync(UpsertGuardianWorkloadRequest request, CancellationToken cancellationToken = default) => SendAsync<GuardianAgentResponse>(HttpMethod.Post, ProcessGuardianApiRoutes.Workloads, request, cancellationToken);
    public Task<GuardianAgentResponse> DeleteAsync(string id, CancellationToken cancellationToken = default) => SendAsync<GuardianAgentResponse>(HttpMethod.Delete, ProcessGuardianApiRoutes.Workload.Replace("{id}", Uri.EscapeDataString(id)), null, cancellationToken);
    public Task<GuardianAgentResponse> ApplyActionAsync(string id, string action, CancellationToken cancellationToken = default) => SendAsync<GuardianAgentResponse>(HttpMethod.Post, ProcessGuardianApiRoutes.WorkloadAction.Replace("{id}", Uri.EscapeDataString(id)).Replace("{action}", action), null, cancellationToken);
    public Task<IReadOnlyList<GuardianLogEntryDto>> ListLogsAsync(string id, CancellationToken cancellationToken = default) => SendAsync<IReadOnlyList<GuardianLogEntryDto>>(ProcessGuardianApiRoutes.WorkloadLogs.Replace("{id}", Uri.EscapeDataString(id)), cancellationToken);
    public IAsyncEnumerable<IReadOnlyList<GuardianLogEntryDto>> WatchLogsAsync(string id, CancellationToken cancellationToken)
    {
        var sessionId = session.CurrentSession?.Id;
        var serviceId = session.ServiceId;
        return GuardianLogStream.WatchAsync(session, id,
            () => session.State == AuthSessionState.Authenticated && session.CurrentSession?.Id == sessionId
                && session.ServiceId == serviceId, cancellationToken);
    }

    public Task<IReadOnlyList<GuardianAuditEntryDto>> ListAuditAsync(CancellationToken cancellationToken = default) => SendAsync<IReadOnlyList<GuardianAuditEntryDto>>(ProcessGuardianApiRoutes.Audit, cancellationToken);
    private Task<T> SendAsync<T>(string route, CancellationToken cancellationToken) => SendAsync<T>(HttpMethod.Get, route, null, cancellationToken);
    private Task<T> SendAsync<T>(HttpMethod method, string route, object? body, CancellationToken cancellationToken) =>
        WorkspaceRequest.SendJsonAsync(http, session, method, route, body, async (response, token) =>
        {
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, token)
                ?? throw new InvalidOperationException("RelaxKonOS returned an empty response.");
        }, cancellationToken);
}

using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebServers;
using CoreAppPermissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

internal sealed class ServerWebServersCapability(AppId appId, IAppPermissionManager permissions,
    ExternalServerConnection connection, IServerWebServers? client, IHostElevationBroker? elevation) : IServerWebServers
{
    private IServerWebServers Client => client ?? throw new InvalidOperationException("The web server client is unavailable.");

    public Task<IReadOnlyList<NginxRetainedInventory>> ListRetainedNginxAsync(CancellationToken token) =>
        RunAsync(() => Client.ListRetainedNginxAsync(token), manage: true, token);

    public Task<NginxRetainedReview> ReviewRetainedNginxAsync(Guid id, CancellationToken token) =>
        RunAsync(() => Client.ReviewRetainedNginxAsync(id, token), manage: true, token);

    public Task<NginxRetainedAuthorization> AuthorizeRetainedNginxAsync(Guid id, AuthorizeNginxRetention request, CancellationToken token) =>
        RunAsync(() => Client.AuthorizeRetainedNginxAsync(id, request, token), manage: true, token);

    public Task<bool> RevokeRetainedNginxAsync(RevokeNginxRetention request, CancellationToken token) =>
        RunAsync(() => Client.RevokeRetainedNginxAsync(request, token), manage: true, token);

    public Task<NginxRetainedRemovalReceipt?> GetRetainedNginxReceiptAsync(string plan, CancellationToken token) =>
        RunAsync(() => Client.GetRetainedNginxReceiptAsync(plan, token), manage: true, token);

    public Task<CurrentNginxDto> GetCurrentNginxAsync(CancellationToken token) =>
        RunAsync(() => Client.GetCurrentNginxAsync(token), manage: false, token);

    public Task<IReadOnlyList<WebServerDto>> DiscoverAsync(CancellationToken token) =>
        RunAsync(() => Client.DiscoverAsync(token), manage: false, token);

    public Task<IReadOnlyList<WebServerDto>> ListAsync(CancellationToken token) =>
        RunAsync(() => Client.ListAsync(token), manage: false, token);

    public Task<IReadOnlyList<WebServerIntegrationCandidateDto>> ListIntegrationCandidatesAsync(CancellationToken token) =>
        RunAsync(() => Client.ListIntegrationCandidatesAsync(token), manage: false, token);

    public Task<WebServerStatusDto?> GetStatusAsync(string id, CancellationToken token) =>
        RunAsync(() => Client.GetStatusAsync(id, token), manage: false, token);

    public Task<WebServerConfigTestResultDto?> TestConfigurationAsync(string id, CancellationToken token) =>
        RunAsync(() => Client.TestConfigurationAsync(id, token), manage: true, token);

    public Task<WebServerInstallCatalogDto?> GetManagedInstallCatalogAsync(CancellationToken token) =>
        RunAsync(() => Client.GetManagedInstallCatalogAsync(token), manage: false, token);

    public Task<WebServerInstallDownloadDto?> GetManagedInstallDownloadAsync(string version, CancellationToken token) =>
        RunAsync(() => Client.GetManagedInstallDownloadAsync(version, token), manage: false, token);

    public Task<WebServerOperationDto?> IntegrateCandidateAsync(string candidateId, IntegrateWebServerRequest request, CancellationToken token) =>
        RunElevatedAsync(HostElevationCapability.NginxConfigurationWrite, candidateId,
            () => Client.IntegrateCandidateAsync(candidateId, request, token), token);

    public Task<WebServerOperationDto?> ApplyLifecycleAsync(string id, WebServerLifecycleAction action, CancellationToken token) =>
        RunElevatedAsync(action == WebServerLifecycleAction.EnableAcmeHttp01
                ? HostElevationCapability.NginxConfigurationWrite : HostElevationCapability.NginxLifecycle,
            id, () => Client.ApplyLifecycleAsync(id, action, token), token);

    public Task<WebServerOperationDto?> ReloadAsync(string id, CancellationToken token) =>
        RunElevatedAsync(HostElevationCapability.NginxLifecycle, id, () => Client.ReloadAsync(id, token), token);

    public Task<WebServerOperationDto?> GetOperationAsync(Guid operationId, CancellationToken token) =>
        RunAsync(() => Client.GetOperationAsync(operationId, token), manage: false, token);

    public Task<WebServerOperationDto?> CancelOperationAsync(Guid operationId, CancellationToken token) =>
        RunAsync(() => Client.CancelOperationAsync(operationId, token), manage: true, token);

    public Task<NginxPublicationRecords?> ListPublicationsAsync(string id, CancellationToken token) =>
        RunAsync(() => Client.ListPublicationsAsync(id, token), manage: false, token);
    public Task<NginxPublicationReview?> PreviewPublicationAsync(string id, NginxPublicationIntent request, CancellationToken token) =>
        RunAsync(() => Client.PreviewPublicationAsync(id, request, token), manage: true, token);
    public Task<NginxPublicationReceipt?> GetPublicationReceiptAsync(string id, Guid operationId, CancellationToken token) =>
        RunAsync(() => Client.GetPublicationReceiptAsync(id, operationId, token), manage: false, token);
    public Task<NginxPublicationReceipt?> AcknowledgePublicationAsync(string id, Guid operationId, AcknowledgeNginxPublication request, CancellationToken token) =>
        RunElevatedAsync(HostElevationCapability.NginxConfigurationWrite, id, () => Client.AcknowledgePublicationAsync(id, operationId, request, token), token);
    public Task<NginxPublicationResult?> CommitPublicationAsync(string id, NginxPublicationCommit request, CancellationToken token) =>
        RunElevatedAsync(HostElevationCapability.NginxConfigurationWrite, id, () => Client.CommitPublicationAsync(id, request, token), token);

    private Task<T> RunElevatedAsync<T>(HostElevationCapability capability, string target, Func<Task<T>> operation,
        CancellationToken token)
    {
        CheckAccess(manage: true, token);
        var broker = elevation ?? throw new InvalidOperationException("Host authorization is unavailable.");
        var revision = Revision(true);
        return broker.ExecuteAsync(capability, target,
            () => RunAsync(operation, manage: true, token, revision), token);
    }

    private async Task<T> RunAsync<T>(Func<Task<T>> operation, bool manage, CancellationToken token,
        (long Read, long Manage)? authorizedRevision = null)
    {
        var revision = Revision(manage);
        CheckAccess(manage, token);
        if (authorizedRevision.HasValue && authorizedRevision.Value != revision) throw new UnauthorizedAccessException();
        var result = await operation();
        CheckAccess(manage, token);
        if (revision != Revision(manage)) throw new UnauthorizedAccessException();
        return result;
    }

    private (long Read, long Manage) Revision(bool manage) =>
        (permissions.GetRevision(appId, CoreAppPermissions.ServerWebServersRead),
            manage ? permissions.GetRevision(appId, CoreAppPermissions.ServerWebServersManage) : 0);

    private void CheckAccess(bool manage, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!permissions.IsGranted(appId, CoreAppPermissions.ServerWebServersRead)
            || manage && !permissions.IsGranted(appId, CoreAppPermissions.ServerWebServersManage))
            throw new UnauthorizedAccessException();
        if (!connection.IsCurrent)
            throw new InvalidOperationException("The application's web server context has changed.");
        if (manage && !connection.IsController) throw new UnauthorizedAccessException();
    }
}

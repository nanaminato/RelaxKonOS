using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Client.Apps.Docker;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Protocol.ImageMirrors;
using CoreAppPermissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

internal sealed class ServerDockerResourcesCapability(AppId appId, IAppPermissionManager permissions,
    UsageMemoryScope connection, IRemoteDockerClient client, IServerDockerImageMirrors mirrors, IHostElevationBroker? elevation)
    : IServerDockerResources, IServerDockerImageMirrors
{
    private readonly WorkspaceRequest.Window _window = new(connection.Session);

    public Task<ComposeSourceReference> SelectComposeSourceAsync(SelectComposeSource request, CancellationToken cancellationToken) =>
        WithDockerAccessAsync(() => client.SelectComposeSourceAsync(request, cancellationToken), cancellationToken);

    public Task<ComposePreview> ReviewComposeSourceAsync(ReviewComposeSource request, CancellationToken cancellationToken) =>
        WithDockerAccessAsync(() => client.ReviewComposeSourceAsync(request, cancellationToken), cancellationToken);

    public Task<ComposeReceipt> ApplyReviewedComposeAsync(ApplyReviewedCompose request, CancellationToken cancellationToken) =>
        WithDockerAccessAsync(() => client.ApplyReviewedComposeAsync(request, cancellationToken), cancellationToken, deployment: request);

    public Task<ComposeReceipt> GetReviewedComposeOperationAsync(Guid operationId, CancellationToken cancellationToken) =>
        WithDockerAccessAsync(() => client.GetReviewedComposeOperationAsync(operationId, cancellationToken), cancellationToken, false);

    private async Task<T> WithDockerAccessAsync<T>(Func<Task<T>> action, CancellationToken ct, bool files = true,
        ApplyReviewedCompose? deployment = null)
    {
        string[] required = files
            ? [CoreAppPermissions.ServerDockerRead, CoreAppPermissions.ServerDockerManage, CoreAppPermissions.ServerFilesRead]
            : [CoreAppPermissions.ServerDockerRead, CoreAppPermissions.ServerDockerManage];
        return await WithPermissionsAsync(action, ct, required, deployment);
    }

    private async Task<T> WithPermissionsAsync<T>(Func<Task<T>> action, CancellationToken ct, string[] required,
        ApplyReviewedCompose? deployment = null)
    {
        var revisions = required.Select(permission => permissions.GetRevision(appId, permission)).ToArray();
        void CheckAccess()
        {
            ct.ThrowIfCancellationRequested();
            for (int i = 0; i < required.Length; i++)
            {
                EnsureAccess(required[i]);
                if (permissions.GetRevision(appId, required[i]) != revisions[i]) throw new UnauthorizedAccessException();
            }
        }

        try
        {
            CheckAccess();
            if (deployment != null)
            {
                if (elevation == null || !await WorkspaceRequest.WithAccessCheckAsync(CheckAccess, () => elevation.RequestGrantAsync(HostElevationCapability.DockerComposeDeploy,
                        deployment.ElevationTarget(), ct))) throw new UnauthorizedAccessException();
                CheckAccess();
            }
        }
        catch (Exception error) when (deployment != null)
        {
            throw new ComposeAuthorizationException(error);
        }

        // No retry on grant failure or an ambiguous transport outcome.
        T result;
        try { result = await WorkspaceRequest.WithAccessCheckAsync(CheckAccess, action); }
        catch when (required is [CoreAppPermissions.ServerDockerRead])
        {
            // A failed refresh must not retain stale rows if access expired during I/O.
            CheckAccess();
            throw;
        }
        CheckAccess();
        return result;
    }

    public Task<DockerInventorySnapshot> ObserveInventoryAsync(CancellationToken cancellationToken) =>
        ReadAsync(client.ObserveInventoryAsync, cancellationToken);

    public Task<DockerProxyStatusDto> GetProxyStatusAsync(CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetProxyStatusAsync(cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReview<DockerEngineChange>> ReviewEngineChangeAsync(DockerEngineChange request, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ReviewEngineChangeAsync(request, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReceipt> ApplyEngineChangeAsync(DockerChangeCommit<DockerEngineChange> request, CancellationToken cancellationToken) =>
        ExecuteAsync(() => request.Confirmed ? client.ApplyEngineChangeAsync(request, cancellationToken)
            : Task.FromResult(new DockerChangeReceipt(request.Review.OperationId, "refused", false, "docker.engine.problem.confirmation_required")), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReceipt> GetEngineOperationAsync(Guid operationId, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetEngineOperationAsync(operationId, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<IReadOnlyList<ImageMirrorDto>> ListAsync(CancellationToken cancellationToken) =>
        ReadAsync(mirrors.ListAsync, cancellationToken);

    public Task<ImageMirrorDto> CreateAsync(CreateImageMirrorRequest request, CancellationToken cancellationToken) =>
        ExecuteAsync(() => mirrors.CreateAsync(request, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task SelectAsync(Guid? mirrorId, CancellationToken cancellationToken) =>
        ChangeMirrorAsync(() => mirrors.SelectAsync(mirrorId, cancellationToken), cancellationToken);

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken) =>
        ChangeMirrorAsync(() => mirrors.DeleteAsync(id, cancellationToken), cancellationToken);

    private async Task ChangeMirrorAsync(Func<Task> change, CancellationToken cancellationToken)
    {
        await WithDockerAccessAsync(async () =>
        {
            await change();
            return true;
        }, cancellationToken, files: false);
    }

    public Task<DockerStatusDto> GetStatusAsync(CancellationToken cancellationToken) =>
        ReadAsync(client.GetStatusAsync, cancellationToken);
    public Task<DockerResourceCatalog> GetCatalogAsync(CancellationToken cancellationToken) =>
        ReadAsync(client.GetCatalogAsync, cancellationToken);
    public Task<IReadOnlyList<DockerStackDto>> ListStacksAsync(CancellationToken cancellationToken) =>
        ReadAsync(client.ListStacksAsync, cancellationToken);

    public Task<DockerContainerDetailsDto?> GetContainerAsync(string id, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetContainerAsync(id, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<IReadOnlyList<DockerStackServiceDto>> ListStackServicesAsync(string name, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ListStackServicesAsync(name, cancellationToken), CoreAppPermissions.ServerDockerRead, cancellationToken);

    public Task<IReadOnlyList<DockerResolutionTarget>> ListPendingResolutionsAsync(CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ListPendingResolutionsAsync(cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);
    public Task<DockerChangeReview<DockerResolution>> ReviewResolutionAsync(DockerResolutionTarget target, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ReviewResolutionAsync(target, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);
    public Task<DockerChangeReceipt> ApplyResolutionAsync(DockerChangeCommit<DockerResolution> request, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ApplyResolutionAsync(request, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReview<DockerContainerChange>> ReviewContainerChangeAsync(DockerContainerChange request, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ReviewContainerChangeAsync(request, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReceipt> ApplyContainerChangeAsync(DockerChangeCommit<DockerContainerChange> request, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ApplyContainerChangeAsync(request, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReceipt> GetContainerOperationAsync(Guid operationId, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetContainerOperationAsync(operationId, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerStackPreviewDto> PreviewStackAsync(DockerStackDefinitionDto definition, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.PreviewStackAsync(definition, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerStackOperationDto> DeployStackAsync(DockerStackDeployRequest request, string idempotencyKey, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.DeployStackAsync(request, idempotencyKey, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerSourceUninstallReview> ReviewSourceUninstallAsync(string name, CancellationToken cancellationToken) =>
        WithDockerAccessAsync(() => client.ReviewSourceUninstallAsync(name, cancellationToken), cancellationToken, files: false);

    public Task<DockerSourceUninstallAuthorization> AuthorizeSourceUninstallAsync(string name, DockerSourceUninstallRequest request, CancellationToken cancellationToken) =>
        WithDockerAccessAsync(() => client.AuthorizeSourceUninstallAsync(name, request, cancellationToken), cancellationToken, files: false);

    public Task RevokeSourceUninstallAsync(string authorizationId, CancellationToken cancellationToken) =>
        WithDockerAccessAsync(async () =>
        {
            await client.RevokeSourceUninstallAsync(authorizationId, cancellationToken);
            return true;
        }, cancellationToken, files: false);

    public Task<DockerStackActionReview> ReviewStackActionAsync(string name, DockerStackOperationKind action, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ReviewStackActionAsync(name, action, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerStackOperationDto> ApplyStackActionAsync(string name, DockerStackOperationKind action, DockerStackActionRequest request, string idempotencyKey, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ApplyStackActionAsync(name, action, request, idempotencyKey, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerStackOperationDto?> GetStackOperationAsync(Guid operationId, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetStackOperationAsync(operationId, cancellationToken), CoreAppPermissions.ServerDockerRead, cancellationToken);

    public Task<DockerStackOperationDto?> GetStackOperationByRequestAsync(string requestKey, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetStackOperationByRequestAsync(requestKey, cancellationToken), CoreAppPermissions.ServerDockerRead, cancellationToken);

    public Task<IReadOnlyList<DockerStackOperationDto>> ListStackOperationsAsync(string name, int limit, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ListStackOperationsAsync(name, limit, cancellationToken), CoreAppPermissions.ServerDockerRead, cancellationToken);

    public Task<DockerStackOperationDiagnosticsDto?> GetStackOperationDiagnosticsAsync(Guid operationId, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetStackOperationDiagnosticsAsync(operationId, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerStackOperationDto> CancelStackOperationAsync(Guid operationId, string idempotencyKey, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.CancelStackOperationAsync(operationId, idempotencyKey, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerImageImport> ExportImageAsync(string imageId, CancellationToken cancellationToken) =>
        WithDockerAccessAsync(() => client.ExportImageAsync(imageId, cancellationToken), cancellationToken, files: false);

    public Task<DockerImageBuildReview> ReviewImageBuildAsync(DockerImageBuild request, CancellationToken cancellationToken) =>
        WithDockerAccessAsync(() => client.ReviewImageBuildAsync(request, cancellationToken), cancellationToken, files: false);

    public Task<DockerChangeReceipt> ApplyImageBuildAsync(DockerChangeCommit<DockerImageBuild> request, CancellationToken cancellationToken) =>
        WithDockerAccessAsync(() => client.ApplyImageBuildAsync(request, cancellationToken), cancellationToken, files: false);

    public Task<DockerChangeReceipt> GetImageBuildOperationAsync(Guid operationId, CancellationToken cancellationToken) =>
        WithDockerAccessAsync(() => client.GetImageBuildOperationAsync(operationId, cancellationToken), cancellationToken, files: false);

    public Task<DockerImageImportReview> ReviewImageImportAsync(DockerImageImport request, CancellationToken cancellationToken) =>
        WithDockerAccessAsync(() => client.ReviewImageImportAsync(request, cancellationToken), cancellationToken, files: false);

    public Task<DockerChangeReceipt> ApplyImageImportAsync(DockerChangeCommit<DockerImageImport> request, CancellationToken cancellationToken) =>
        WithDockerAccessAsync(() => client.ApplyImageImportAsync(request, cancellationToken), cancellationToken, files: false);

    public Task<DockerChangeReceipt> GetImageImportOperationAsync(Guid operationId, CancellationToken cancellationToken) =>
        WithDockerAccessAsync(() => client.GetImageImportOperationAsync(operationId, cancellationToken), cancellationToken, files: false);

    public Task<DockerChangeReview<DockerImageOperationRequest>> ReviewImagePullAsync(DockerImageOperationRequest request, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ReviewImagePullAsync(request, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReceipt> ApplyImagePullAsync(DockerChangeCommit<DockerImageOperationRequest> request, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ApplyImagePullAsync(request, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReceipt> GetImagePullOperationAsync(Guid operationId, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetImagePullOperationAsync(operationId, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReview<DockerImageRemoval>> ReviewImageRemovalAsync(DockerImageRemoval request, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ReviewImageRemovalAsync(request, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReceipt> ApplyImageRemovalAsync(DockerChangeCommit<DockerImageRemoval> request, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ApplyImageRemovalAsync(request, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReceipt> GetImageOperationAsync(Guid operationId, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetImageOperationAsync(operationId, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerContainerCreationReview> ReviewContainerCreationAsync(DockerContainerCreateRequest request, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ReviewContainerCreationAsync(request, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReceipt> ApplyContainerCreationAsync(DockerChangeCommit<DockerContainerCreateRequest> request, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ApplyContainerCreationAsync(request, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReceipt> GetContainerCreationOperationAsync(Guid operationId, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetContainerCreationOperationAsync(operationId, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerStackDefinitionDto?> GetStackDefinitionAsync(string name, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetStackDefinitionAsync(name, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReview<DockerNetworkCreateRequest>> ReviewNetworkCreationAsync(DockerNetworkCreateRequest request, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ReviewNetworkCreationAsync(request, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReceipt> ApplyNetworkCreationAsync(DockerChangeCommit<DockerNetworkCreateRequest> request, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ApplyNetworkCreationAsync(request, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReceipt> GetNetworkCreationOperationAsync(Guid operationId, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetNetworkCreationOperationAsync(operationId, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReview<DockerVolumeChange>> ReviewVolumeAsync(DockerVolumeChange request, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ReviewVolumeAsync(request, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReceipt> ApplyVolumeAsync(DockerChangeCommit<DockerVolumeChange> request, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ApplyVolumeAsync(request, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReceipt> GetVolumeOperationAsync(Guid operationId, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetVolumeOperationAsync(operationId, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);


    public Task<DockerNetworkDetailsDto?> GetNetworkAsync(string id, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetNetworkAsync(id, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerVolumeDetailsDto?> GetVolumeAsync(string name, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetVolumeAsync(name, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReview<DockerNetworkRemoval>> ReviewNetworkRemovalAsync(DockerNetworkRemoval request, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ReviewNetworkRemovalAsync(request, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReceipt> ApplyNetworkRemovalAsync(DockerChangeCommit<DockerNetworkRemoval> request, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.ApplyNetworkRemovalAsync(request, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerChangeReceipt> GetNetworkOperationAsync(Guid operationId, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetNetworkOperationAsync(operationId, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);



    public Task<DockerContainerLogsDto?> GetContainerLogsAsync(string id, int tail, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetContainerLogsAsync(id, tail, cancellationToken), CoreAppPermissions.ServerDockerManage, cancellationToken);

    public Task<DockerContainerStatsDto?> GetContainerStatsAsync(string id, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetContainerStatsAsync(id, cancellationToken), CoreAppPermissions.ServerDockerRead, cancellationToken);

    private Task<T> ReadAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken) =>
        ExecuteAsync(() => read(cancellationToken), CoreAppPermissions.ServerDockerRead, cancellationToken);

    private Task<T> ExecuteAsync<T>(Func<Task<T>> execute, string permission, CancellationToken cancellationToken) =>
        permission switch
        {
            CoreAppPermissions.ServerDockerRead => WithPermissionsAsync(execute, cancellationToken, [permission]),
            CoreAppPermissions.ServerDockerManage => WithDockerAccessAsync(execute, cancellationToken, files: false),
            _ => throw new UnauthorizedAccessException()
        };

    private void EnsureAccess(string permission)
    {
        if (!permissions.IsGranted(appId, permission) || permission == CoreAppPermissions.ServerDockerManage
            && connection.Session.AssignedRole != RelaxKonOS.Protocol.Workspace.DeviceRole.Controller)
            throw new UnauthorizedAccessException(LocalizedText.Get(permission == CoreAppPermissions.ServerDockerManage
                ? "docker.error.manage_permission" : "docker.error.read_permission"));
        if (!connection.IsCurrent || !_window.Current(control: false))
            throw new InvalidOperationException(LocalizedText.Get("docker.error.not_signed_in"));
    }
}

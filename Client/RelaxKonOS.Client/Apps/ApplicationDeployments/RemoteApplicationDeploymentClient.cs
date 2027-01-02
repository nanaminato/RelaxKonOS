using RelaxKonOS.AppSDK;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.BackupRecovery;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Client.Apps.ApplicationDeployments;

/// <summary>
/// Typed JWT client for application deployment. It never sends a host path, a secret value, or shell
/// text: an archive travels as an upload reference and a secret travels as a value on its own create
/// or update request only.
/// </summary>
public sealed class RemoteApplicationDeploymentClient(HttpClient http, IAuthSession session) : IServerApplicationDeployments
{
    public Task<IReadOnlyList<ApplicationDeploymentTemplateDto>> ListTemplatesAsync(CancellationToken cancellationToken = default) =>
        SendAsync<IReadOnlyList<ApplicationDeploymentTemplateDto>>(ApplicationDeploymentApiRoutes.Templates, cancellationToken);

    public Task<IReadOnlyList<ApplicationCatalogTemplateDto>> ListCatalogAsync(CancellationToken cancellationToken = default) =>
        SendAsync<IReadOnlyList<ApplicationCatalogTemplateDto>>(ApplicationDeploymentApiRoutes.Catalog, cancellationToken);

    public Task<CatalogApplicationTopologyDto> PreviewCatalogTopologyAsync(string templateId, string templateVersion, int hostPort,
        CancellationToken cancellationToken = default) =>
        SendAsync<CatalogApplicationTopologyDto>(ApplicationDeploymentApiRoutes.CatalogTopology(templateId, templateVersion, hostPort), cancellationToken);

    public Task<CatalogApplicationInstallDto> InstallCatalogAsync(InstallCatalogApplicationRequest request, string key, CancellationToken cancellationToken = default) =>
        SendAsync<CatalogApplicationInstallDto>(HttpMethod.Post, ApplicationDeploymentApiRoutes.CatalogInstall, request, key, cancellationToken);

    public Task<ApplicationImageTagsDto> ListImageTagsAsync(string repository, CancellationToken cancellationToken = default) =>
        SendAsync<ApplicationImageTagsDto>($"{ApplicationDeploymentApiRoutes.ImageTags}?repository={Uri.EscapeDataString(repository)}", cancellationToken);

    public Task<IReadOnlyList<ApplicationDto>> ListApplicationsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<IReadOnlyList<ApplicationDto>>(ApplicationDeploymentApiRoutes.Applications, cancellationToken);

    public Task<ApplicationDeploymentSnapshotDto?> GetSnapshotAsync(Guid applicationId, CancellationToken cancellationToken = default) =>
        TrySendAsync<ApplicationDeploymentSnapshotDto>(ApplicationDeploymentApiRoutes.Application(applicationId), cancellationToken);

    public Task<IReadOnlyList<BackupManifestDto>> ListDefinitionBackupsAsync(Guid applicationId, CancellationToken cancellationToken = default) =>
        SendAsync<IReadOnlyList<BackupManifestDto>>(HttpMethod.Get, BackupRecoveryApiRoutes.ApplicationBackups(applicationId), null, null, cancellationToken, requireControl: true);

    public Task<DefinitionBackupRemovalReview> ReviewDefinitionBackupUninstallAsync(Guid backupId, CancellationToken cancellationToken = default) =>
        SendAsync<DefinitionBackupRemovalReview>(HttpMethod.Post, BackupRecoveryApiRoutes.UninstallReview(backupId), null, null, cancellationToken);

    public Task<DefinitionBackupUninstallAuthorization> AuthorizeDefinitionBackupUninstallAsync(Guid backupId, DefinitionBackupRemovalRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<DefinitionBackupUninstallAuthorization>(HttpMethod.Post, BackupRecoveryApiRoutes.UninstallAuthorize(backupId), request, null, cancellationToken);

    public async Task RevokeDefinitionBackupUninstallAsync(string authorizationId, CancellationToken cancellationToken = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        if (!BackupRecoveryApiRoutes.IsUninstallAuthorizationId(authorizationId)) throw new ArgumentException(nameof(authorizationId));
        await SendBoundAsync(HttpMethod.Post, BackupRecoveryApiRoutes.UninstallRevoke, null, deadline.Token,
            (request, _) => request.Content = JsonContent.Create(new RevokeUninstallRequest(authorizationId), options: RelaxKonOsJsonOptions.Default),
            async (response, token) =>
            {
                await ThrowIfProblemAsync(response, token);
                UninstallResponse.Require(response, System.Net.HttpStatusCode.NoContent);
                return true;
            });
    }

    public Task<DefinitionBackupRemovalReview> ReviewDefinitionBackupRemovalAsync(Guid backupId, CancellationToken cancellationToken = default) =>
        SendAsync<DefinitionBackupRemovalReview>(HttpMethod.Post, BackupRecoveryApiRoutes.RemovalReview(backupId), null, null, cancellationToken);

    public Task<DefinitionBackupRemovalReceipt> ApplyDefinitionBackupRemovalAsync(Guid backupId, DefinitionBackupRemovalRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<DefinitionBackupRemovalReceipt>(HttpMethod.Post, BackupRecoveryApiRoutes.RemovalApply(backupId), request, null, cancellationToken);

    public Task<DefinitionBackupRemovalReceipt> GetDefinitionBackupRemovalReceiptAsync(Guid backupId, string planId, CancellationToken cancellationToken = default) =>
        SendAsync<DefinitionBackupRemovalReceipt>(HttpMethod.Get, BackupRecoveryApiRoutes.RemovalReceipt(backupId, planId), null, null, cancellationToken, requireControl: true);

    public Task<DeploymentDescriptorBackup> ExportDescriptorAsync(Guid applicationId, CancellationToken cancellationToken = default) =>
        SendAsync<DeploymentDescriptorBackup>(HttpMethod.Post, BackupRecoveryApiRoutes.ExportDeployment(applicationId), null, null, cancellationToken);

    public Task<ApplicationDto> RestoreDescriptorAsync(Guid applicationId, RestoreDeploymentDescriptorRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        SendAsync<ApplicationDto>(HttpMethod.Post, BackupRecoveryApiRoutes.RestoreDeployment(applicationId), request, idempotencyKey, cancellationToken);

    public Task<ApplicationDto> CreateApplicationAsync(CreateApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        SendAsync<ApplicationDto>(HttpMethod.Post, ApplicationDeploymentApiRoutes.Applications, request, idempotencyKey, cancellationToken);

    public Task<ApplicationDto> UpdateApplicationAsync(Guid applicationId, UpdateApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        SendAsync<ApplicationDto>(HttpMethod.Put, ApplicationDeploymentApiRoutes.Application(applicationId), request, idempotencyKey, cancellationToken);

    public Task<IReadOnlyList<ApplicationRevisionDto>> ListRevisionsAsync(Guid applicationId, CancellationToken cancellationToken = default) =>
        SendAsync<IReadOnlyList<ApplicationRevisionDto>>(ApplicationDeploymentApiRoutes.Revisions(applicationId), cancellationToken);

    public Task<IReadOnlyList<DeploymentOperationDto>> ListOperationsAsync(Guid applicationId, int limit = 50, CancellationToken cancellationToken = default) =>
        SendAsync<IReadOnlyList<DeploymentOperationDto>>($"{ApplicationDeploymentApiRoutes.ApplicationOperations(applicationId)}?limit={limit}", cancellationToken);

    public Task<DeploymentLogDto> GetLogsAsync(Guid applicationId, int tail = 200, CancellationToken cancellationToken = default) =>
        SendAsync<DeploymentLogDto>($"{ApplicationDeploymentApiRoutes.Logs(applicationId)}?tail={tail}", cancellationToken);

    public Task<DeploymentOperationDiagnosticsDto?> GetOperationDiagnosticsAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        TrySendAsync<DeploymentOperationDiagnosticsDto>(ApplicationDeploymentApiRoutes.OperationLogs(operationId), cancellationToken);

    public Task<DeploymentOperationDto> DeployAsync(Guid applicationId, DeployApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        SendAsync<DeploymentOperationDto>(HttpMethod.Post, ApplicationDeploymentApiRoutes.Deploy(applicationId), request, idempotencyKey, cancellationToken);

    public Task<CatalogApplicationUpdatePreviewDto> PreviewCatalogUpdateAsync(Guid applicationId, string templateVersion, CancellationToken cancellationToken = default) =>
        SendAsync<CatalogApplicationUpdatePreviewDto>($"{ApplicationDeploymentApiRoutes.CatalogUpdate(applicationId)}?templateVersion={Uri.EscapeDataString(templateVersion)}", cancellationToken);

    public Task<DeploymentOperationDto> UpdateCatalogAsync(Guid applicationId, UpdateCatalogApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        SendAsync<DeploymentOperationDto>(HttpMethod.Post, ApplicationDeploymentApiRoutes.CatalogUpdate(applicationId), request, idempotencyKey, cancellationToken);

    public Task<DeploymentOperationDto> RollbackAsync(Guid applicationId, RollbackApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        SendAsync<DeploymentOperationDto>(HttpMethod.Post, ApplicationDeploymentApiRoutes.Rollback(applicationId), request, idempotencyKey, cancellationToken);

    public Task<CatalogRemovalReview> ReviewCatalogUninstallAsync(Guid applicationId, CancellationToken cancellationToken = default) =>
        SendAsync<CatalogRemovalReview>(HttpMethod.Post, ApplicationDeploymentApiRoutes.CatalogUninstallReview(applicationId), null, null, cancellationToken);

    public Task<CatalogUninstallAuthorization> AuthorizeCatalogUninstallAsync(Guid applicationId, CatalogRemovalRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<CatalogUninstallAuthorization>(HttpMethod.Post, ApplicationDeploymentApiRoutes.CatalogUninstallAuthorize(applicationId), request, null, cancellationToken);

    public async Task RevokeCatalogUninstallAsync(string authorizationId, CancellationToken cancellationToken = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        if (!ApplicationDeploymentApiRoutes.IsCatalogUninstallAuthorization(authorizationId)) throw new ArgumentException(nameof(authorizationId));
        await SendBoundAsync(HttpMethod.Post, ApplicationDeploymentApiRoutes.CatalogUninstallRevoke, null, deadline.Token,
            (request, _) => request.Content = JsonContent.Create(new CatalogUninstallRevoke(authorizationId), options: RelaxKonOsJsonOptions.Default),
            async (response, token) =>
            {
                await ThrowIfProblemAsync(response, token);
                UninstallResponse.Require(response, System.Net.HttpStatusCode.NoContent);
                return true;
            });
    }

    public Task<IReadOnlyList<RetainedVolumeDto>> ListRetainedVolumesAsync(CancellationToken cancellationToken = default) =>
        SendAsync<IReadOnlyList<RetainedVolumeDto>>(HttpMethod.Get, ApplicationDeploymentApiRoutes.RetainedVolumes, null, null, cancellationToken, requireControl: true);

    public Task<RetainedVolumeReview> ReviewRetainedVolumeAsync(Guid applicationId, string key, CancellationToken cancellationToken = default) =>
        SendAsync<RetainedVolumeReview>(HttpMethod.Post, ApplicationDeploymentApiRoutes.RetainedVolumeReview(applicationId, key), null, null, cancellationToken);

    public Task<RetainedVolumeReceipt> ApplyRetainedVolumeAsync(Guid applicationId, string key, RetainedVolumeRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<RetainedVolumeReceipt>(HttpMethod.Post, ApplicationDeploymentApiRoutes.RetainedVolumeApply(applicationId, key), request, null, cancellationToken);

    public Task<RetainedVolumeReceipt> GetRetainedVolumeReceiptAsync(Guid applicationId, string key, string planId, CancellationToken cancellationToken = default) =>
        SendAsync<RetainedVolumeReceipt>(HttpMethod.Get, ApplicationDeploymentApiRoutes.RetainedVolumeReceipt(applicationId, key, planId), null, null, cancellationToken, requireControl: true);

    public Task<CatalogRemovalReview> ReviewCatalogRemovalAsync(Guid applicationId, CancellationToken cancellationToken = default) =>
        SendAsync<CatalogRemovalReview>(HttpMethod.Post, ApplicationDeploymentApiRoutes.CatalogRemovalReview(applicationId), null, null, cancellationToken);

    public Task<CatalogRemovalReceipt> ApplyCatalogRemovalAsync(Guid applicationId, CatalogRemovalRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<CatalogRemovalReceipt>(HttpMethod.Post, ApplicationDeploymentApiRoutes.CatalogRemovalApply(applicationId), request, null, cancellationToken);

    public Task<CatalogRemovalReceipt> GetCatalogRemovalReceiptAsync(Guid applicationId, string planId, CancellationToken cancellationToken = default) =>
        SendAsync<CatalogRemovalReceipt>(HttpMethod.Get, ApplicationDeploymentApiRoutes.CatalogRemovalReceipt(applicationId, planId), null, null, cancellationToken, requireControl: true);

    public Task<DeploymentOperationDto> ReinstallCatalogAsync(Guid applicationId, ReinstallCatalogApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        SendAsync<DeploymentOperationDto>(HttpMethod.Post, ApplicationDeploymentApiRoutes.CatalogReinstall(applicationId), request, idempotencyKey, cancellationToken);

    public Task<DeploymentOperationDto> LifecycleAsync(Guid applicationId, string action, ApplicationLifecycleRequest request, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        var route = action switch
        {
            "start" => ApplicationDeploymentApiRoutes.Start(applicationId),
            "stop" => ApplicationDeploymentApiRoutes.Stop(applicationId),
            "restart" => ApplicationDeploymentApiRoutes.Restart(applicationId),
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };
        return SendAsync<DeploymentOperationDto>(HttpMethod.Post, route, request, idempotencyKey, cancellationToken);
    }

    public Task<DeploymentOperationDto> DeleteAsync(Guid applicationId, DeleteApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        SendAsync<DeploymentOperationDto>(HttpMethod.Delete, ApplicationDeploymentApiRoutes.Application(applicationId), request, idempotencyKey, cancellationToken);

    public Task<DeploymentOperationDto?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        TrySendAsync<DeploymentOperationDto>(ApplicationDeploymentApiRoutes.Operation(operationId), cancellationToken);

    public Task<DeploymentOperationDto?> GetActiveOperationAsync(Guid applicationId, CancellationToken cancellationToken = default) =>
        TrySendAsync<DeploymentOperationDto>($"{ApplicationDeploymentApiRoutes.ActiveOperation()}?applicationId={applicationId:D}", cancellationToken);

    public Task<DeploymentOperationDto> CancelOperationAsync(Guid operationId, string idempotencyKey, CancellationToken cancellationToken = default) =>
        SendAsync<DeploymentOperationDto>(HttpMethod.Post, ApplicationDeploymentApiRoutes.Cancel(operationId), null, idempotencyKey, cancellationToken);

    public IAsyncDisposable WatchLogs(Guid operationId, Action<RelaxKonOS.Protocol.Hubs.DeploymentLiveLogSnapshot> receive, Action<DeploymentLogConnectionState> connectionChanged, CancellationToken cancellationToken = default)
        => new DeploymentLogStream(session, operationId, receive, connectionChanged, cancellationToken);

    public async Task<DeploymentStagedFileDto> UploadArchiveAsync(string fileName, Stream content, IProgress<DeploymentUploadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromHours(1));
        return await SendBoundAsync(HttpMethod.Post, ApplicationDeploymentApiRoutes.Uploads, null, deadline.Token,
            (request, checkAccess) =>
            {
                var form = new MultipartFormDataContent();
                request.Content = form;
                var file = new DeploymentUploadContent(content, progress, checkAccess);
                file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                form.Add(file, "file", fileName);
                request.Headers.ExpectContinue = true;
                request.Options.Set(RelaxKonOS.Client.Services.Diagnostics.NetworkDiagnosticsHandler.SkipRequestBodyCapture, true);
            }, ReadAsync<DeploymentStagedFileDto>);
    }

    public Task<DeploymentStagedFileDto> CreateFileReferenceAsync(string path, CancellationToken cancellationToken = default) =>
        SendAsync<DeploymentStagedFileDto>(HttpMethod.Post, ApplicationDeploymentApiRoutes.FileReferences,
            new CreateDeploymentFileReferenceRequest(path), null, cancellationToken);

    private Task<T> SendAsync<T>(string route, CancellationToken cancellationToken) =>
        SendAsync<T>(HttpMethod.Get, route, null, null, cancellationToken);

    private async Task<T?> TrySendAsync<T>(string route, CancellationToken cancellationToken) where T : class
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        return await SendBoundAsync<T?>(HttpMethod.Get, route, null, deadline.Token, null, async (response, token) =>
        {
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            await ThrowIfProblemAsync(response, token);
            return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, token);
        });
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string route, object? body, string? idempotencyKey,
        CancellationToken cancellationToken, bool requireControl = false)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        return await SendBoundAsync<T>(method, route, idempotencyKey, deadline.Token, (request, _) =>
        {
            if (body is not null) request.Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default);
        }, async (response, token) =>
        {
            await ThrowIfProblemAsync(response, token);
            if (route.Contains("/uninstall/", StringComparison.Ordinal)) UninstallResponse.Require(response);
            if (route.Contains("/catalog-removal/", StringComparison.Ordinal)
                && (response.StatusCode != System.Net.HttpStatusCode.OK || response.Headers.CacheControl?.NoStore != true))
                throw new InvalidDataException();
            return await ReadBodyAsync<T>(response, token);
        }, requireControl);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken token)
    {
        await ThrowIfProblemAsync(response, token);
        return await ReadBodyAsync<T>(response, token);
    }

    private static async Task<T> ReadBodyAsync<T>(HttpResponseMessage response, CancellationToken token) =>
        await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, token)
            ?? throw new InvalidOperationException(LocalizedText.Get("application_deployments.error.empty_response"));

    private Task<T> SendBoundAsync<T>(HttpMethod method, string route, string? idempotencyKey, CancellationToken ct,
        Action<HttpRequestMessage, Action>? configure, Func<HttpResponseMessage, CancellationToken, Task<T>> read,
        bool requireControl = false) =>
        WorkspaceRequest.SendAsync(http, session, method, route, (request, checkAccess) =>
        {
            var tokens = session.Tokens ?? throw new InvalidOperationException(LocalizedText.Get("application_deployments.error.not_signed_in"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
            if (!string.IsNullOrWhiteSpace(idempotencyKey)) request.Headers.Add("Idempotency-Key", idempotencyKey);
            else if (method != HttpMethod.Get) AuthenticatedHttpHandler.PreventReplay(request);
            configure?.Invoke(request, checkAccess);
        }, read, ct, "common.workspace_session_changed", "common.workspace_control_required", requireControl);

    /// <summary>
    /// Surfaces the server's stable problem code instead of a raw HTTP status, so the UI can localize
    /// it. The code is the product message; the transport detail never reaches the operator.
    /// </summary>
    private static async Task ThrowIfProblemAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        var code = await ReadProblemCodeAsync(response, cancellationToken);
        // List endpoints use 404 to mean that an older Server has no application-deployment API.
        // Preserve protocol problem codes for actual missing application resources, but never show a
        // generic HTTP title or an internal fallback code to the operator.
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound &&
            !IsApplicationDeploymentProblemCode(code))
            code = "application-deployment.http_404";
        throw new ApplicationDeploymentClientException(code ?? $"application-deployment.http_{(int)response.StatusCode}", (int)response.StatusCode);
    }

    private static bool IsApplicationDeploymentProblemCode(string? code) =>
        code?.StartsWith("application-deployment.", StringComparison.Ordinal) == true;

    private static async Task<string?> ReadProblemCodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var problem = await response.Content.ReadFromJsonAsync<DeploymentProblemDetails>(RelaxKonOsJsonOptions.Default, cancellationToken);
            if (!string.IsNullOrWhiteSpace(problem?.ProblemCode)) return problem.ProblemCode;
            return string.IsNullOrWhiteSpace(problem?.Title) ? null : problem.Title;
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    private sealed record DeploymentProblemDetails(string? Title, string? ProblemCode);
}

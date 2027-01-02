using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.BackupRecovery;
using RelaxKonOS.Protocol.Hubs;
using CoreAppPermissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

internal sealed class ServerApplicationDeploymentsCapability(AppId appId, IAppPermissionManager permissions,
    ExternalServerConnection connection, IServerApplicationDeployments? client, CancellationToken lifetime)
    : IServerApplicationDeployments
{
    private IServerApplicationDeployments Client =>
        client ?? throw new InvalidOperationException("Application deployments are unavailable.");

    public Task<IReadOnlyList<ApplicationDeploymentTemplateDto>> ListTemplatesAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.ListTemplatesAsync(token), manage: false, cancellationToken);

    public Task<IReadOnlyList<ApplicationCatalogTemplateDto>> ListCatalogAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.ListCatalogAsync(token), manage: false, cancellationToken);

    public Task<CatalogApplicationTopologyDto> PreviewCatalogTopologyAsync(string templateId, string templateVersion, int hostPort,
        CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.PreviewCatalogTopologyAsync(templateId, templateVersion, hostPort, token), manage: false, cancellationToken);

    public Task<CatalogApplicationInstallDto> InstallCatalogAsync(InstallCatalogApplicationRequest request, string key, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.InstallCatalogAsync(request, key, token), manage: true, cancellationToken);

    public Task<ApplicationImageTagsDto> ListImageTagsAsync(string repository, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.ListImageTagsAsync(repository, token), manage: false, cancellationToken);

    public Task<IReadOnlyList<ApplicationDto>> ListApplicationsAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.ListApplicationsAsync(token), manage: false, cancellationToken);

    public Task<ApplicationDeploymentSnapshotDto?> GetSnapshotAsync(Guid applicationId, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.GetSnapshotAsync(applicationId, token), manage: false, cancellationToken,
            result => result is null || result.Application?.Id == applicationId &&
            result.Revisions is not null && result.Revisions.All(row => row?.ApplicationId == applicationId) &&
            result.Operations is not null && result.Operations.All(row => Matches(row, applicationId)) &&
            (result.ActiveOperation is null || Matches(result.ActiveOperation, applicationId)));

    public Task<IReadOnlyList<BackupManifestDto>> ListDefinitionBackupsAsync(Guid applicationId, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.ListDefinitionBackupsAsync(applicationId, token), manage: true, cancellationToken);

    public Task<DefinitionBackupRemovalReview> ReviewDefinitionBackupUninstallAsync(Guid backupId, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.ReviewDefinitionBackupUninstallAsync(backupId, token), manage: true, cancellationToken);

    public Task<DefinitionBackupUninstallAuthorization> AuthorizeDefinitionBackupUninstallAsync(Guid backupId, DefinitionBackupRemovalRequest request, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.AuthorizeDefinitionBackupUninstallAsync(backupId, request, token), manage: true, cancellationToken);

    public Task RevokeDefinitionBackupUninstallAsync(string authorizationId, CancellationToken cancellationToken = default) =>
        InvokeAsync(async token =>
        {
            await Client.RevokeDefinitionBackupUninstallAsync(authorizationId, token);
            return true;
        }, manage: true, cancellationToken);

    public Task<DefinitionBackupRemovalReview> ReviewDefinitionBackupRemovalAsync(Guid backupId, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.ReviewDefinitionBackupRemovalAsync(backupId, token), manage: true, cancellationToken);

    public Task<DefinitionBackupRemovalReceipt> ApplyDefinitionBackupRemovalAsync(Guid backupId, DefinitionBackupRemovalRequest request, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.ApplyDefinitionBackupRemovalAsync(backupId, request, token), manage: true, cancellationToken);

    public Task<DefinitionBackupRemovalReceipt> GetDefinitionBackupRemovalReceiptAsync(Guid backupId, string planId, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.GetDefinitionBackupRemovalReceiptAsync(backupId, planId, token), manage: true, cancellationToken);

    public Task<DeploymentDescriptorBackup> ExportDescriptorAsync(Guid applicationId, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.ExportDescriptorAsync(applicationId, token), manage: true, cancellationToken);

    public Task<ApplicationDto> RestoreDescriptorAsync(Guid applicationId, RestoreDeploymentDescriptorRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.RestoreDescriptorAsync(applicationId, request, idempotencyKey, token), manage: true, cancellationToken,
            result => result?.Id == applicationId);

    public Task<ApplicationDto> CreateApplicationAsync(CreateApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.CreateApplicationAsync(request, idempotencyKey, token), manage: true, cancellationToken);

    public Task<ApplicationDto> UpdateApplicationAsync(Guid applicationId, UpdateApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.UpdateApplicationAsync(applicationId, request, idempotencyKey, token), manage: true, cancellationToken,
            result => result?.Id == applicationId);

    public Task<IReadOnlyList<ApplicationRevisionDto>> ListRevisionsAsync(Guid applicationId, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.ListRevisionsAsync(applicationId, token), manage: false, cancellationToken,
            result => result is not null && result.All(row => row?.ApplicationId == applicationId));

    public Task<IReadOnlyList<DeploymentOperationDto>> ListOperationsAsync(Guid applicationId, int limit = 50, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.ListOperationsAsync(applicationId, limit, token), manage: false, cancellationToken,
            result => result is not null && result.All(row => Matches(row, applicationId)));

    public Task<DeploymentLogDto> GetLogsAsync(Guid applicationId, int tail = 200, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.GetLogsAsync(applicationId, tail, token), manage: false, cancellationToken,
            result => result?.ApplicationId == applicationId);

    public Task<DeploymentOperationDiagnosticsDto?> GetOperationDiagnosticsAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.GetOperationDiagnosticsAsync(operationId, token), manage: false, cancellationToken,
            result => result is null || result.OperationId == operationId);

    public Task<DeploymentOperationDto> DeployAsync(Guid applicationId, DeployApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.DeployAsync(applicationId, request, idempotencyKey, token), manage: true, cancellationToken,
            operation => Matches(operation, applicationId) && operation.Kind == DeploymentOperationKind.Deploy);

    public Task<CatalogApplicationUpdatePreviewDto> PreviewCatalogUpdateAsync(Guid applicationId, string templateVersion, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.PreviewCatalogUpdateAsync(applicationId, templateVersion, token), manage: false, cancellationToken);

    public Task<DeploymentOperationDto> UpdateCatalogAsync(Guid applicationId, UpdateCatalogApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.UpdateCatalogAsync(applicationId, request, idempotencyKey, token), manage: true, cancellationToken,
            operation => Matches(operation, applicationId) && operation.Kind == DeploymentOperationKind.Deploy);

    public Task<DeploymentOperationDto> RollbackAsync(Guid applicationId, RollbackApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.RollbackAsync(applicationId, request, idempotencyKey, token), manage: true, cancellationToken,
            operation => Matches(operation, applicationId) && operation.Kind == DeploymentOperationKind.Rollback);

    public Task<CatalogRemovalReview> ReviewCatalogUninstallAsync(Guid applicationId, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.ReviewCatalogUninstallAsync(applicationId, token), manage: true, cancellationToken);

    public Task<CatalogUninstallAuthorization> AuthorizeCatalogUninstallAsync(Guid applicationId, CatalogRemovalRequest request, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.AuthorizeCatalogUninstallAsync(applicationId, request, token), manage: true, cancellationToken);

    public Task RevokeCatalogUninstallAsync(string authorizationId, CancellationToken cancellationToken = default) =>
        InvokeAsync(async token =>
        {
            await Client.RevokeCatalogUninstallAsync(authorizationId, token);
            return true;
        }, manage: true, cancellationToken);

    public Task<IReadOnlyList<RetainedVolumeDto>> ListRetainedVolumesAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.ListRetainedVolumesAsync(token), manage: true, cancellationToken);

    public Task<RetainedVolumeReview> ReviewRetainedVolumeAsync(Guid applicationId, string key, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.ReviewRetainedVolumeAsync(applicationId, key, token), manage: true, cancellationToken);

    public Task<RetainedVolumeReceipt> ApplyRetainedVolumeAsync(Guid applicationId, string key, RetainedVolumeRequest request, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.ApplyRetainedVolumeAsync(applicationId, key, request, token), manage: true, cancellationToken);

    public Task<RetainedVolumeReceipt> GetRetainedVolumeReceiptAsync(Guid applicationId, string key, string planId, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.GetRetainedVolumeReceiptAsync(applicationId, key, planId, token), manage: true, cancellationToken);

    public Task<CatalogRemovalReview> ReviewCatalogRemovalAsync(Guid applicationId, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.ReviewCatalogRemovalAsync(applicationId, token), manage: true, cancellationToken);

    public Task<CatalogRemovalReceipt> ApplyCatalogRemovalAsync(Guid applicationId, CatalogRemovalRequest request, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.ApplyCatalogRemovalAsync(applicationId, request, token), manage: true, cancellationToken);

    public Task<CatalogRemovalReceipt> GetCatalogRemovalReceiptAsync(Guid applicationId, string planId, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.GetCatalogRemovalReceiptAsync(applicationId, planId, token), manage: true, cancellationToken);

    public Task<DeploymentOperationDto> ReinstallCatalogAsync(Guid applicationId, ReinstallCatalogApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.ReinstallCatalogAsync(applicationId, request, idempotencyKey, token), manage: true, cancellationToken,
            operation => Matches(operation, applicationId) && operation.Kind == DeploymentOperationKind.Reinstall);

    public Task<DeploymentOperationDto> LifecycleAsync(Guid applicationId, string action, ApplicationLifecycleRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.LifecycleAsync(applicationId, action, request, idempotencyKey, token), manage: true, cancellationToken,
            operation => Matches(operation, applicationId) && (action, operation.Kind) is
                ("start", DeploymentOperationKind.Start) or ("stop", DeploymentOperationKind.Stop) or
                ("restart", DeploymentOperationKind.Restart));

    public Task<DeploymentOperationDto> DeleteAsync(Guid applicationId, DeleteApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.DeleteAsync(applicationId, request, idempotencyKey, token), manage: true, cancellationToken,
            operation => Matches(operation, applicationId) && operation.Kind == DeploymentOperationKind.Delete);

    public Task<DeploymentOperationDto?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.GetOperationAsync(operationId, token), manage: false, cancellationToken,
            result => result is null || result.OperationId == operationId);

    public Task<DeploymentOperationDto?> GetActiveOperationAsync(Guid applicationId, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.GetActiveOperationAsync(applicationId, token), manage: false, cancellationToken,
            result => result is null || Matches(result, applicationId));

    public Task<DeploymentOperationDto> CancelOperationAsync(Guid operationId, string idempotencyKey, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.CancelOperationAsync(operationId, idempotencyKey, token), manage: true, cancellationToken,
            result => result?.OperationId == operationId);

    public Task<DeploymentStagedFileDto> UploadArchiveAsync(string fileName, Stream content, IProgress<DeploymentUploadProgress>? progress = null, CancellationToken cancellationToken = default) =>
        InvokeScopedAsync((grant, token) =>
        {
            var context = SynchronizationContext.Current;
            var guarded = progress is null ? null : new UploadProgress(value =>
            {
                CheckAccess(grant, token);
                Deliver(context, () =>
                {
                    if (IsCurrent(grant, token)) progress.Report(value);
                });
            });
            return Client.UploadArchiveAsync(fileName, new AuthorizedSource(content, () => CheckAccess(grant, token)), guarded, token);
        }, manage: true, cancellationToken);

    // The caller owns the stream. Recheck the original grant even when no progress sink was supplied.
    private sealed class AuthorizedSource(Stream source, Action check) : Stream
    {
        public override bool CanRead => source.CanRead;
        public override bool CanSeek => source.CanSeek;
        public override bool CanWrite => false;
        public override long Length => source.Length;
        public override long Position { get => source.Position; set => source.Position = value; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            check();
            var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            check();
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            check();
            var read = source.Read(buffer, offset, count);
            check();
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => source.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class UploadProgress(Action<DeploymentUploadProgress> report) : IProgress<DeploymentUploadProgress>
    {
        public void Report(DeploymentUploadProgress value) => report(value);
    }

    private static void Deliver(SynchronizationContext? context, Action publish)
    {
        if (context is null || context == SynchronizationContext.Current) publish();
        else context.Post(static state => ((Action)state!).Invoke(), publish);
    }

    public Task<DeploymentStagedFileDto> CreateFileReferenceAsync(string path, CancellationToken cancellationToken = default) =>
        InvokeAsync(token => Client.CreateFileReferenceAsync(path, token), manage: true, cancellationToken);

    public IAsyncDisposable WatchLogs(Guid operationId, Action<DeploymentLiveLogSnapshot> receive,
        Action<DeploymentLogConnectionState> connectionChanged, CancellationToken cancellationToken)
    {
        var tokens = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
        var token = tokens.Token;
        IDisposable? observation = null;
        try
        {
            var grant = Capture(manage: false);
            CheckAccess(grant, token);
            var context = SynchronizationContext.Current;
            var ended = 0;
            void EndAccess()
            {
                if (token.IsCancellationRequested || Interlocked.Exchange(ref ended, 1) != 0) return;
                try { _ = tokens.CancelAsync(); }
                catch (ObjectDisposedException) when (token.IsCancellationRequested) { return; }
                // A withdrawal has no payload. It must survive revocation of the read grant.
                Deliver(context, () =>
                {
                    if (!lifetime.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                        connectionChanged(DeploymentLogConnectionState.AccessEnded);
                });
            }
            observation = connection.ObserveInvalidation(EndAccess);
            CheckAccess(grant, token);
            void Publish(Action action)
            {
                if (token.IsCancellationRequested) return;
                if (!IsCurrent(grant, token)) { EndAccess(); return; }
                Deliver(context, () =>
                {
                    if (IsCurrent(grant, token)) action();
                    else EndAccess();
                });
            }
            var stream = Client.WatchLogs(operationId,
                snapshot => { if (snapshot.OperationId == operationId) Publish(() => receive(snapshot)); },
                state =>
                {
                    if (state == DeploymentLogConnectionState.AccessEnded) EndAccess();
                    else Publish(() => connectionChanged(state));
                }, token);
            // The host grant can change while the remote log is completely idle.
            var monitor = MonitorAccessAsync(grant, token, EndAccess);
            return new LogSubscription(stream, observation, tokens, monitor);
        }
        catch
        {
            observation?.Dispose();
            tokens.Dispose();
            throw;
        }
    }

    private readonly record struct Grant(long Read, long? Manage);

    private Grant Capture(bool manage) => new(
        permissions.GetRevision(appId, CoreAppPermissions.ServerApplicationDeploymentsRead),
        manage ? permissions.GetRevision(appId, CoreAppPermissions.ServerApplicationDeploymentsManage) : null);

    private static bool Matches(DeploymentOperationDto? operation, Guid applicationId) =>
        operation is not null && operation.ApplicationId == applicationId && operation.OperationId != Guid.Empty;

    private async Task<T> InvokeAsync<T>(Func<CancellationToken, Task<T>> operation, bool manage,
        CancellationToken cancellationToken, Func<T, bool>? matches = null)
    {
        var result = await InvokeScopedAsync((_, token) => operation(token), manage, cancellationToken);
        if (matches is not null && !matches(result))
            throw new InvalidOperationException("The deployment reply does not match the requested target.");
        return result;
    }

    private async Task<T> InvokeScopedAsync<T>(Func<Grant, CancellationToken, Task<T>> operation, bool manage, CancellationToken cancellationToken)
    {
        using var tokens = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
        var token = tokens.Token;
        var grant = Capture(manage);
        CheckAccess(grant, token);
        using var observation = connection.ObserveInvalidation(tokens.Cancel);
        CheckAccess(grant, token);
        try { return await Auth.WorkspaceRequest.WithAccessCheckAsync(() => CheckAccess(grant, token), () => operation(grant, token)); }
        finally { CheckAccess(grant, token); }
    }

    private bool IsCurrent(Grant grant, CancellationToken token) =>
        !token.IsCancellationRequested && connection.IsCurrent &&
        permissions.IsGranted(appId, CoreAppPermissions.ServerApplicationDeploymentsRead) &&
        (grant.Manage is null || connection.IsController &&
            permissions.IsGranted(appId, CoreAppPermissions.ServerApplicationDeploymentsManage)) &&
        grant == Capture(grant.Manage.HasValue);

    private void CheckAccess(Grant grant, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!connection.IsCurrent) throw new InvalidOperationException("The application's deployment connection has changed.");
        if (!IsCurrent(grant, token)) throw new UnauthorizedAccessException();
    }

    private async Task MonitorAccessAsync(Grant grant, CancellationToken token, Action withdraw)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                if (IsCurrent(grant, token)) continue;
                withdraw();
                return;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private sealed class LogSubscription(IAsyncDisposable stream, IDisposable observation, CancellationTokenSource tokens,
        Task monitor) : IAsyncDisposable
    {
        private int _disposed;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { await stream.DisposeAsync(); }
            finally
            {
                try
                {
                    await tokens.CancelAsync();
                    await monitor;
                }
                finally
                {
                    observation.Dispose();
                    tokens.Dispose();
                }
            }
        }
    }
}

using RelaxKonOS.Protocol.Common;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.FileServices;
using CoreAppPermissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

internal sealed class ServerFileServicesCapability(AppId appId, IAppPermissionManager permissions,
    ExternalServerConnection connection, IServerFileServices? client, CancellationToken lifetime) : IServerFileServices
{
    private IServerFileServices Client => client ?? throw new InvalidOperationException("The file services client is unavailable.");

    public Task<FileServiceStatusDto> GetStatusAsync(CancellationToken ct) =>
        InvokeAsync(token => Client.GetStatusAsync(token), false, ct);

    public Task<FileServiceCapabilitiesDto> GetCapabilitiesAsync(CancellationToken ct) =>
        InvokeAsync(token => Client.GetCapabilitiesAsync(token), false, ct);

    public Task<Observation<FileShareItem>> ObserveSharesAsync(CancellationToken ct) =>
        InvokeAsync(token => Client.ObserveSharesAsync(token), false, ct);

    public Task<ShareChangeResult> ApplyShareChangeAsync(ApplyShareChange request, CancellationToken ct) =>
        InvokeAsync(token => Client.ApplyShareChangeAsync(request, token), true, ct);
    public Task<IReadOnlyList<Guid>> ListPendingShareOperationsAsync(Guid? after, CancellationToken ct) =>
        InvokeAsync(token => Client.ListPendingShareOperationsAsync(after, token), true, ct);
    public Task<ShareChangeResult> GetShareOperationAsync(Guid operationId, CancellationToken ct) =>
        InvokeAsync(token => Client.GetShareOperationAsync(operationId, token), true, ct);

    public Task<ShareChangePreview> PreviewShareChangeAsync(ShareChangeIntent intent, CancellationToken ct) =>
        InvokeAsync(token => Client.PreviewShareChangeAsync(intent, token), true, ct);

    public Task<ShareChangeResult> ApplySharePermissionsAsync(string shareRef, ApplySharePermissions request, CancellationToken ct) =>
        InvokeAsync(token => Client.ApplySharePermissionsAsync(shareRef, request, token), true, ct);

    public Task<ShareCreationContext> GetShareCreationContextAsync(ShareCreationLocation location, CancellationToken ct) =>
        InvokeAsync(token => Client.GetShareCreationContextAsync(location, token), true, ct);

    public Task<SharePermissionPreview> PreviewSharePermissionsAsync(string shareRef, SharePermissionIntent intent, CancellationToken ct) =>
        InvokeAsync(token => Client.PreviewSharePermissionsAsync(shareRef, intent, token), true, ct);

    public Task<SharePermissionDetails> GetSharePermissionsAsync(string shareRef, CancellationToken ct) =>
        InvokeAsync(token => Client.GetSharePermissionsAsync(shareRef, token), false, ct);

    public Task<FileServiceConnectionInfoDto> GetConnectionAsync(CancellationToken ct) =>
        InvokeAsync(token => Client.GetConnectionAsync(token), false, ct);

    public Task<FileServiceOperationResultDto> LifecycleAsync(SmbLifecycleAction action, CancellationToken ct) =>
        InvokeAsync(token => Client.LifecycleAsync(action, token), true, ct);

    public Task<IReadOnlyList<FileServiceUserDto>> ListUsersAsync(CancellationToken ct) =>
        InvokeAsync(token => Client.ListUsersAsync(token), false, ct);

    public Task<FileServiceOperationResultDto> SetUserEnabledAsync(string username, bool enabled, CancellationToken ct) =>
        InvokeAsync(token => Client.SetUserEnabledAsync(username, enabled, token), true, ct);

    public Task<FileServiceOperationResultDto> SetSambaPasswordAsync(string username, SetSambaPasswordRequest request, CancellationToken ct) =>
        InvokeAsync(token => Client.SetSambaPasswordAsync(username, request, token), true, ct);

    public Task<bool> ElevateAsync(HostAdministratorCredentials credentials, CancellationToken ct) =>
        InvokeAsync(token => Client.ElevateAsync(credentials, token), true, ct);

    private async Task<T> InvokeAsync<T>(Func<CancellationToken, Task<T>> operation, bool manage, CancellationToken ct)
    {
        using var linked = lifetime.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(lifetime, ct) : null;
        var token = linked?.Token ?? ct;
        (long, long) Revisions() => (permissions.GetRevision(appId, CoreAppPermissions.ServerFileServicesRead),
            manage ? permissions.GetRevision(appId, CoreAppPermissions.ServerFileServicesManage) : 0);
        var revisions = Revisions();
        void Check()
        {
            CheckAccess(manage, token);
            if (revisions != Revisions()) throw new UnauthorizedAccessException();
        }
        return await Auth.WorkspaceRequest.WithAccessCheckAsync(Check, () => operation(token));
    }

    private void CheckAccess(bool manage, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!permissions.IsGranted(appId, CoreAppPermissions.ServerFileServicesRead)
            || manage && !permissions.IsGranted(appId, CoreAppPermissions.ServerFileServicesManage))
            throw new UnauthorizedAccessException();
        if (manage && !connection.IsController) throw new UnauthorizedAccessException();
        if (!connection.IsCurrent)
            throw new InvalidOperationException("The application's file services connection has changed.");
    }
}

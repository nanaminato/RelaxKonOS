using System.Runtime.CompilerServices;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.ProcessGuardian;
using CoreAppPermissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

internal sealed class ServerGuardianCapability(AppId appId, IAppPermissionManager permissions,
    ExternalServerConnection connection, IServerGuardian? client, CancellationToken lifetime) : IServerGuardian
{
    private IServerGuardian Client => client ?? throw new InvalidOperationException("The Guardian client is unavailable.");

    public Task<GuardianStatusDto> GetStatusAsync(CancellationToken cancellationToken) =>
        InvokeAsync(token => Client.GetStatusAsync(token), manage: false, cancellationToken);

    public Task<IReadOnlyList<GuardianWorkloadDto>> ListWorkloadsAsync(CancellationToken cancellationToken) =>
        InvokeAsync(token => Client.ListWorkloadsAsync(token), manage: false, cancellationToken);

    public Task<GuardianAgentResponse> GetDefinitionAsync(string id, CancellationToken cancellationToken) =>
        InvokeAsync(token => Client.GetDefinitionAsync(id, token), manage: false, cancellationToken);

    public Task<GuardianBackup> BackupAsync(string id, CancellationToken cancellationToken) =>
        InvokeAsync(token => Client.BackupAsync(id, token), manage: true, cancellationToken);

    public Task<GuardianRestoreReceipt> RestoreAsync(GuardianBackup backup, CancellationToken cancellationToken) =>
        InvokeAsync(token => Client.RestoreAsync(backup, token), manage: true, cancellationToken);

    public Task<GuardianAgentResponse> UpsertAsync(ProcessDefinitionDto definition, CancellationToken cancellationToken) =>
        InvokeAsync(token => Client.UpsertAsync(definition, token), manage: true, cancellationToken);

    public Task<GuardianAgentResponse> DeleteAsync(string id, CancellationToken cancellationToken) =>
        InvokeAsync(token => Client.DeleteAsync(id, token), manage: true, cancellationToken);

    public Task<GuardianAgentResponse> ApplyActionAsync(string id, string action, CancellationToken cancellationToken) =>
        InvokeAsync(token => Client.ApplyActionAsync(id, action, token), manage: true, cancellationToken);

    public Task<IReadOnlyList<GuardianLogEntryDto>> ListLogsAsync(string id, CancellationToken cancellationToken) =>
        InvokeAsync(token => Client.ListLogsAsync(id, token), manage: false, cancellationToken);

    public Task<IReadOnlyList<GuardianAuditEntryDto>> ListAuditAsync(CancellationToken cancellationToken) =>
        InvokeAsync(token => Client.ListAuditAsync(token), manage: false, cancellationToken);

    public async IAsyncEnumerable<IReadOnlyList<GuardianLogEntryDto>> WatchLogsAsync(string id,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
        var revision = Revision(false);
        CheckAccess(manage: false, linked.Token);
        using var observation = connection.ObserveInvalidation(linked.Cancel);
        // No snapshots may arrive while a workload is idle. End the underlying subscription even then.
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        var monitor = MonitorAsync();
        try
        {
            await using var stream = Client.WatchLogsAsync(id, linked.Token).GetAsyncEnumerator(linked.Token);
            while (await MoveNextAsync())
            {
                CheckAccess(manage: false, linked.Token);
                if (!Granted()) throw new UnauthorizedAccessException();
                yield return stream.Current;
            }
            linked.Token.ThrowIfCancellationRequested();

            async ValueTask<bool> MoveNextAsync()
            {
                try
                {
                    var next = await stream.MoveNextAsync();
                    if (!Granted()) throw new UnauthorizedAccessException();
                    return next;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested &&
                    !lifetime.IsCancellationRequested && !Granted())
                {
                    throw new UnauthorizedAccessException();
                }
            }
        }
        finally
        {
            timer.Dispose();
            await monitor;
        }

        bool Granted() => permissions.IsGranted(appId, CoreAppPermissions.ServerGuardianRead) &&
            Revision(false) == revision;

        async Task MonitorAsync()
        {
            while (await timer.WaitForNextTickAsync().ConfigureAwait(false))
            {
                if (linked.IsCancellationRequested) return;
                if (Granted()) continue;
                await linked.CancelAsync().ConfigureAwait(false);
                return;
            }
        }
    }

    private async Task<T> InvokeAsync<T>(Func<CancellationToken, Task<T>> operation, bool manage, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
        var token = linked.Token;
        var revision = Revision(manage);
        CheckAccess(manage, token);
        using var observation = connection.ObserveInvalidation(linked.Cancel);
        return await Auth.WorkspaceRequest.WithAccessCheckAsync(() =>
        {
            CheckAccess(manage, token);
            if (revision != Revision(manage)) throw new UnauthorizedAccessException();
        }, () => operation(token));
    }

    private (long, long) Revision(bool manage) =>
        (permissions.GetRevision(appId, CoreAppPermissions.ServerGuardianRead),
            manage ? permissions.GetRevision(appId, CoreAppPermissions.ServerGuardianManage) : 0);

    private void CheckAccess(bool manage, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!permissions.IsGranted(appId, CoreAppPermissions.ServerGuardianRead)
            || manage && !permissions.IsGranted(appId, CoreAppPermissions.ServerGuardianManage))
            throw new UnauthorizedAccessException();
        if (!connection.IsCurrent)
            throw new InvalidOperationException("The application's Guardian connection has changed.");
        if (manage && !connection.IsController) throw new UnauthorizedAccessException();
    }
}

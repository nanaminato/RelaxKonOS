using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.Client.Apps.Explorer;

internal sealed class ExplorerCloudSource(ExplorerClient client, IUsageMemoryScope scope) : IExplorerCloudSource
{
    public Task<IReadOnlyList<CloudConnectionDto>?> CloudConnectionsAsync(CancellationToken cancellationToken) =>
        ReadAsync(() => client.CloudConnectionsAsync(cancellationToken), cancellationToken);

    public Task<CloudDirectoryDto> CloudEntriesAsync(Guid id, string? reference, string? cursor, CancellationToken cancellationToken) =>
        ReadAsync(() => client.CloudEntriesAsync(id, reference, cursor, cancellationToken), cancellationToken);

    public Task CreateCloudFolderAsync(Guid id, string? reference, string name, CancellationToken cancellationToken) =>
        RunAsync(() => client.CreateCloudFolderAsync(id, reference, name, cancellationToken), cancellationToken);

    public Task MoveCloudEntryAsync(Guid id, string reference, CloudMoveRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => client.MoveCloudEntryAsync(id, reference, request, cancellationToken), cancellationToken);

    public Task DeleteCloudEntryAsync(Guid id, string reference, CancellationToken cancellationToken) =>
        RunAsync(() => client.DeleteCloudEntryAsync(id, reference, cancellationToken), cancellationToken);

    public Task RevokeCloudConnectionAsync(Guid id, CancellationToken cancellationToken) =>
        RunAsync(() => client.RevokeCloudConnectionAsync(id, cancellationToken), cancellationToken);

    private async Task<T> ReadAsync<T>(Func<Task<T>> read, CancellationToken cancellationToken)
    {
        CheckScope(cancellationToken);
        try
        {
            var result = await read();
            CheckScope(cancellationToken);
            return result;
        }
        catch (RelaxKonOsAuthException error)
        {
            CheckScope(cancellationToken);
            throw new ExplorerCloudRequestException(error.Type == CloudStorageApi.CredentialsRejectedProblem, error.Status == 504);
        }
    }

    private Task RunAsync(Func<Task> action, CancellationToken cancellationToken) => ReadAsync(async () =>
    {
        await action();
        return true;
    }, cancellationToken);

    private void CheckScope(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!scope.IsCurrent) throw new OperationCanceledException(cancellationToken);
    }
}

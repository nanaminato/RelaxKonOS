using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.Client.Apps.Explorer;

internal sealed class ExplorerArchiveSource(
    IArchiveClient client, string path, Func<bool, CancellationToken, Task<string?>> requestPassword)
    : IExplorerArchiveSource, IDisposable
{
    private ArchiveCredentials? _credentials;
    private bool _disposed;

    public Task<IReadOnlyList<ArchiveEntryDto>> ListAsync(CancellationToken cancellationToken) =>
        ReadAsync(secret => client.ListArchiveAsync(path, secret, cancellationToken), cancellationToken);

    public Task<byte[]> ReadEntryAsync(string member, CancellationToken cancellationToken) =>
        ReadAsync(secret => client.ReadArchiveEntryAsync(path, member, secret, cancellationToken), cancellationToken);

    private async Task<T> ReadAsync<T>(Func<ArchiveCredentials?, Task<T>> read, CancellationToken cancellationToken)
    {
        while (true)
        {
            CheckLifetime(cancellationToken);
            try
            {
                var result = await read(_credentials);
                CheckLifetime(cancellationToken);
                return result;
            }
            catch (RelaxKonOsAuthException error) when (error.Type.EndsWith("/archive-password-required", StringComparison.Ordinal)
                || error.Type.EndsWith("/archive-password-invalid", StringComparison.Ordinal))
            {
                _credentials = null;
                var password = await requestPassword(error.Type.EndsWith("-invalid", StringComparison.Ordinal), cancellationToken);
                CheckLifetime(cancellationToken);
                if (password is null) throw new OperationCanceledException();
                var credentials = new ArchiveCredentials(password);
                credentials.Validate();
                _credentials = credentials;
            }
        }
    }

    private void CheckLifetime(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed) throw new OperationCanceledException(cancellationToken);
    }

    public void Dispose()
    {
        _disposed = true;
        _credentials = null;
    }
}

using RelaxKonOS.AppSDK;

namespace RelaxKonOS.Client.Services.AppPermissions;

internal sealed class ExternalSshFileSession(
    ISshFileSession session, ISshFileConnection connection, Func<bool> sourceCurrent, CancellationToken lifetime) : ISshFileSession
{
    public bool IsConnected => !lifetime.IsCancellationRequested && sourceCurrent() && ReferenceEquals(session.Connection, connection);
    public ISshFileConnection? Connection => IsConnected ? _connectionReference : null;

    private readonly ConnectionReference _connectionReference = new();
    private sealed class ConnectionReference : ISshFileConnection;

    private ISshFileConnection RequireConnection(ISshFileConnection requested)
    {
        lifetime.ThrowIfCancellationRequested();
        if (!ReferenceEquals(_connectionReference, requested) || !IsConnected)
            throw new InvalidOperationException("SSH session ended.");
        return connection;
    }

    private void EnsureCurrent()
    {
        lifetime.ThrowIfCancellationRequested();
        if (!IsConnected) throw new OperationCanceledException("SSH session changed.");
    }

    private async Task ObserveAsync(Task operation)
    {
        await operation.ConfigureAwait(false);
        EnsureCurrent();
    }

    private async Task<T> ObserveAsync<T>(Task<T> operation)
    {
        var result = await operation.ConfigureAwait(false);
        EnsureCurrent();
        return result;
    }

    public Task<(string Path, SshDirectoryItem[] Items)> ReadDirectoryAsync(
        ISshFileConnection endpoint, string path, bool resolvePath = false) =>
        ObserveAsync(session.ReadDirectoryAsync(RequireConnection(endpoint), path, resolvePath));

    public Task<bool> CreateDirectoryAsync(ISshFileConnection endpoint, string path) =>
        ObserveAsync(session.CreateDirectoryAsync(RequireConnection(endpoint), path));

    public Task<bool> RenamePathAsync(ISshFileConnection endpoint, string path, string target) =>
        ObserveAsync(session.RenamePathAsync(RequireConnection(endpoint), path, target));

    public Task DeletePathsAsync(ISshFileConnection endpoint, IReadOnlyList<(string Path, bool Directory)> paths) =>
        ObserveAsync(session.DeletePathsAsync(RequireConnection(endpoint), paths));

    public Task<bool> UploadFileAsync(ISshFileConnection endpoint, Stream input, string target, Action<ulong> progress) =>
        ObserveAsync(session.UploadFileAsync(RequireConnection(endpoint), input, target,
            bytes => { if (IsConnected) progress(bytes); }));

    public Task DownloadFileAsync(ISshFileConnection endpoint, string path, Stream output, Action<ulong> progress) =>
        ObserveAsync(session.DownloadFileAsync(RequireConnection(endpoint), path, output,
            bytes => { if (IsConnected) progress(bytes); }));

    public Task<bool> UploadDirectoryAsync(ISshFileConnection endpoint, DirectoryInfo directory, string target,
        Action<string, long, long?> report, CancellationToken cancellationToken) =>
        ObserveAsync(session.UploadDirectoryAsync(RequireConnection(endpoint), directory, target,
            (name, done, total) => { if (IsConnected) report(name, done, total); }, cancellationToken));

    public Task DownloadPathsAsync(ISshFileConnection endpoint, string directory,
        IReadOnlyList<(string Path, string Name, bool Directory)> paths, Action<string, long, long?> report,
        CancellationToken cancellationToken) =>
        ObserveAsync(session.DownloadPathsAsync(RequireConnection(endpoint), directory, paths,
            (name, done, total) => { if (IsConnected) report(name, done, total); }, cancellationToken));

    public Task TransferPathsAsync(ISshFileConnection endpoint, string destination,
        IReadOnlyList<(string Path, string Name, bool Directory, bool Link)> paths, bool copy, Action<int, bool> moved) =>
        ObserveAsync(session.TransferPathsAsync(RequireConnection(endpoint), destination, paths, copy,
            (index, success) => { if (IsConnected) moved(index, success); }));
}

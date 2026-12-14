using Avalonia.Controls;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.AppSDK;

public interface IExplorerCloudSource
{
    Task<IReadOnlyList<CloudConnectionDto>?> CloudConnectionsAsync(CancellationToken cancellationToken);
    Task<CloudDirectoryDto> CloudEntriesAsync(Guid id, string? reference, string? cursor, CancellationToken cancellationToken);
    Task CreateCloudFolderAsync(Guid id, string? reference, string name, CancellationToken cancellationToken);
    Task MoveCloudEntryAsync(Guid id, string reference, CloudMoveRequest request, CancellationToken cancellationToken);
    Task DeleteCloudEntryAsync(Guid id, string reference, CancellationToken cancellationToken);
    Task RevokeCloudConnectionAsync(Guid id, CancellationToken cancellationToken);
}

public sealed class ExplorerCloudRequestException(bool credentialsRejected, bool timedOut) : IOException
{
    public bool CredentialsRejected { get; } = credentialsRejected;
    public bool TimedOut { get; } = timedOut;
}

public sealed record ExplorerCloudFilePickRequest(ServerFilePickerMode Mode, bool AllowMultiple = false, string? SuggestedFileName = null);

public interface IExplorerCloudBrowser
{
    Control Content { get; }
    Task OpenAsync(IExplorerCloudSource source, Guid? connection);
    Task ConnectionSavedAsync(Guid connection);
    void InvalidateConnection(Guid connection);
    void Reset();
    Func<ExplorerCloudFilePickRequest, Task<string[]?>>? PickHostFiles { get; set; }
    Func<StartFileOperationRequest, Action<FileOperationDto>, Action?, Task>? SubmitTransfer { get; set; }
    Func<string, string, string, Task<bool>>? RequestConfirmAsync { get; set; }
    event EventHandler? CloseRequested;
    event Action<CloudConnectionDto?, bool>? ConfigurationRequested;
    event Action<IReadOnlyList<CloudConnectionDto>>? ConnectionsChanged;
}

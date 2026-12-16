using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.UserExecution;

/// <summary>
/// Runs one closed user-execution operation in the Server's own process.
/// </summary>
/// <remarks>
/// This is the single mapping from <see cref="UserExecutionOperationKind"/> to
/// <see cref="LocalFileService"/> used by both in-process paths — User Mode, which has always
/// executed directly, and <see cref="UserExecutionBackend.LocalIdentity"/>, which may only do so
/// while the effective identity is the Server's own. Sharing the mapping keeps the two from drifting
/// apart; it deliberately does not add any operation, and every caller must have established that
/// in-process execution is allowed before calling it.
/// </remarks>
internal static class DirectUserExecutionOperations
{
    public static async Task<object?> ExecuteAsync(LocalFileService direct, UserExecutionRequest request, CancellationToken cancellationToken = default,
        Action<ArchiveExtractionProgress>? archiveProgress = null)
        => request.Operation switch
        {
            UserExecutionOperationKind.FileExtractArchive => await FileArchiveService.ExtractContentsAsync(new LocalArchiveFileSystem(),
                request.Path!, request.DestinationPath!, (_, _, _, _) => { }, request.ArchiveCredentials, cancellationToken, archiveProgress),
            UserExecutionOperationKind.FileGetSpecialLocations => direct.GetSpecialLocations(),
            UserExecutionOperationKind.GitTextRead => GitDirectoryIdentity.ReadText(request.Path!, request.GitRootIdentity!, request.FileName!),
            UserExecutionOperationKind.GitTextWrite => GitDirectoryIdentity.WriteText(request.Path!, request.GitRootIdentity!, request.FileName!,
                Convert.FromBase64String(request.ContentBase64!), request.ExpectedSha256!),
            UserExecutionOperationKind.GitDirectoryIdentity => GitDirectoryIdentity.Read(request.Path!),
            UserExecutionOperationKind.GitFileRevisions => GitDirectoryIdentity.FileRevisions(request.Path!, request.GitRootIdentity!, request.GitPaths!, cancellationToken),
            UserExecutionOperationKind.GitSearchDirectory => GitDirectoryIdentity.Search(request.Path!, request.GitRootIdentity!, (int?)request.Offset),
            UserExecutionOperationKind.GitPlainRevision => GitDirectoryIdentity.PlainRevision(request.Path!),
            UserExecutionOperationKind.GitConflictSnapshot => GitConflictFileAccess.Read(request.Path!, request.FileName!),
            UserExecutionOperationKind.GitConflictWrite => GitConflictFileAccess.Write(request.Path!, request.FileName!, Convert.FromBase64String(request.ContentBase64!), request.ExpectedSha256!),
            UserExecutionOperationKind.FileListDirectory => direct.GetDirectory(request.Path),
            UserExecutionOperationKind.FileGetInfo => direct.GetInfo(request.Path!),
            UserExecutionOperationKind.FileRead => ReadDirect(direct, request, cancellationToken),
            UserExecutionOperationKind.FileReadPinnedSet => await RelaxKonOS.Server.Files.PinnedInputSetReader.ReadAsync(request.Path!, request.PinnedPaths!, cancellationToken),
            UserExecutionOperationKind.FileReadText => new FileReadResult(Convert.ToBase64String(await direct.ReadTextBytesAsync(request.Path!)), Path.GetFileName(request.Path!), "text/plain"),
            UserExecutionOperationKind.FileWrite => await direct.WriteFileAsync(request.Path!, Bytes(request.ContentBase64!)),
            UserExecutionOperationKind.FileWriteIfMatch => await direct.WriteFileIfMatchAsync(request.Path!,
                Convert.FromBase64String(request.ContentBase64!), request.ExpectedSha256!),
            UserExecutionOperationKind.FileGetProperties => direct.GetProperties(request.Path!),
            UserExecutionOperationKind.FileSetUnixPermissions => direct.SetUnixPermissions(request.Path!, request.UnixMode!.Value, request.Recursive),
            UserExecutionOperationKind.FileDelete => DeleteDirect(direct, request.Path!),
            UserExecutionOperationKind.FileRename => direct.Rename(request.Path!, request.NewName!),
            UserExecutionOperationKind.FileMove => direct.Move(request.Path!, request.DestinationPath!, request.Overwrite),
            UserExecutionOperationKind.FileCopy => direct.Copy(request.Path!, request.DestinationPath!, request.Overwrite),
            UserExecutionOperationKind.FileUpload => await direct.UploadAsync(request.Path!, request.FileName!, Bytes(request.ContentBase64!)),
            UserExecutionOperationKind.FileCreateDirectory => CreateDirect(direct, request.Path!),
            UserExecutionOperationKind.FileCreateStaging => CreateStagingDirect(direct, request.Path!),
            UserExecutionOperationKind.FileAppendStaging => await direct.AppendStagingAsync(request.Path!, request.Offset!.Value,
                request.ExpectedBytes!.Value, Bytes(request.ContentBase64!)),
            UserExecutionOperationKind.FileGetStagingLength => direct.StagingLength(request.Path!),
            UserExecutionOperationKind.FileDeleteStaging => DeleteStagingDirect(direct, request.Path!),
            UserExecutionOperationKind.FileCommitStaging => direct.CommitStagingFile(request.Path!, request.DestinationPath!),
            _ => throw new ArgumentException("Unsupported user-execution operation."),
        };

    private static UserExecutionFileRead ReadDirect(LocalFileService direct, UserExecutionRequest request, CancellationToken cancellationToken)
    {
        var read = direct.OpenRead(request.Path!) ?? throw new FileNotFoundException("User-execution path not found.", request.Path);
        using (read.Stream)
            return UserExecutionFileReads.Read(read.Stream, read.FileName, read.ContentType,
                request.Offset!.Value, request.ExpectedBytes!.Value, cancellationToken);
    }

    private static bool DeleteDirect(LocalFileService direct, string path) { direct.Delete(path); return true; }
    private static bool CreateDirect(LocalFileService direct, string path) { direct.CreateDirectory(path); return true; }
    private static bool CreateStagingDirect(LocalFileService direct, string path) { direct.CreateStagingFile(path); return true; }
    private static bool DeleteStagingDirect(LocalFileService direct, string path) => direct.DeleteStagingFile(path);
    private static MemoryStream Bytes(string content) => new(Convert.FromBase64String(content), writable: false);

    internal sealed record FileReadResult(string ContentBase64, string FileName, string ContentType);

    /// <summary>
    /// Derives from <see cref="IOException"/> so that existing callers which classify in-process
    /// failures as I/O errors keep their behaviour, while a caller that can produce a protocol result
    /// distinguishes "too large" from a generic I/O conflict.
    /// </summary>
    internal sealed class ContentTooLargeException() : IOException("File content is too large.");
}

namespace RelaxKonOS.Protocol.UserExecution;

/// <summary>
/// Validates the closed shape of a user-execution request. Both the Server-side direct adapter
/// and every privileged Helper dispatcher use this policy so newly added fields cannot be
/// silently accepted by one transport and ignored by another.
/// </summary>
public static class UserExecutionRequestPolicy
{
    public static bool IsValid(UserExecutionRequest request, bool terminal)
    {
        if (request.Identity is null || request.Version != UserExecutionProtocol.Version
            || request.OperationId is not { } operationId || operationId == Guid.Empty
            || !Enum.IsDefined(request.Operation))
            return false;
        if (request.Operation != UserExecutionOperationKind.FileReadPinnedSet && request.PinnedPaths != null) return false;
        if (request.Operation != UserExecutionOperationKind.GitFileRevisions && request.GitPaths != null) return false;
        if (request.Operation is UserExecutionOperationKind.GitTextRead or UserExecutionOperationKind.GitTextWrite
            or UserExecutionOperationKind.GitSearchDirectory or UserExecutionOperationKind.GitFileRevisions)
        {
            if (request.GitRootIdentity is not { Length: > 0 and <= 128 }) return false;
        }
        else if (request.GitRootIdentity is not null) return false;
        if (request.Operation is not (UserExecutionOperationKind.FileWriteIfMatch or UserExecutionOperationKind.GitConflictWrite or UserExecutionOperationKind.GitTextWrite) && request.ExpectedSha256 is not null)
            return false;

        if (request.Recursive && request.Operation != UserExecutionOperationKind.FileSetUnixPermissions)
            return false;
        if (request.TerminalAdministrator && (!terminal || request.Operation != UserExecutionOperationKind.TerminalStart
            || request.Identity.Platform != Common.HostPlatformKind.Windows))
            return false;

        var noDestination = request.DestinationPath is null;
        var noName = request.NewName is null && request.FileName is null;
        var noContent = request.ContentBase64 is null;
        var noMode = request.UnixMode is null;
        var noGit = request.GitArguments is null;
        var noTerminal = request.TerminalShell is null && request.TerminalColumns is null
            && request.TerminalRows is null && request.TerminalWidthPixels is null
            && request.TerminalHeightPixels is null && request.TerminalEnvironment is null;
        if (request.TerminalEnvironment is { } environment && (!terminal || request.TerminalAdministrator
            || request.Operation != UserExecutionOperationKind.TerminalStart || !environment.IsValid(request.Identity.Platform == Common.HostPlatformKind.Windows)))
            return false;
        var noStaging = request.Offset is null && request.ExpectedBytes is null;
        if (request.ArchiveCredentials is not null && request.Operation != UserExecutionOperationKind.FileExtractArchive) return false;
        var noGitCredentials = request.GitCredentials is null;
        // A credential is meaningful only to the one operation that dials a remote.
        if (!noGitCredentials && request.Operation != UserExecutionOperationKind.GitExecute) return false;

        return request.Operation switch
        {
            UserExecutionOperationKind.FileExtractArchive => !terminal && request.Path is not null
                && request.DestinationPath is not null && noName && noContent && noMode && noGit
                && noTerminal && noStaging && !request.Overwrite,
            UserExecutionOperationKind.FileGetSpecialLocations => !terminal && request.Path is null
                && noDestination && noName && noContent && noMode && noGit && noTerminal && noStaging
                && !request.Overwrite,
            UserExecutionOperationKind.FileListDirectory or UserExecutionOperationKind.FileGetInfo
                or UserExecutionOperationKind.GitDirectoryIdentity or UserExecutionOperationKind.GitPlainRevision
                or UserExecutionOperationKind.FileReadText or UserExecutionOperationKind.FileDelete
                or UserExecutionOperationKind.FileCreateDirectory or UserExecutionOperationKind.FileGetProperties
                or UserExecutionOperationKind.FileDirectorySecurity
                => !terminal && request.Path is not null && noDestination && noName && noContent
                    && noMode && noGit && noTerminal && noStaging && !request.Overwrite,
            UserExecutionOperationKind.FileReadPinnedSet => !terminal && noDestination && noName && noContent &&
                noMode && noGit && noTerminal && noStaging && !request.Overwrite &&
                request.Identity.StableIdentity is { Length: > 0 } and not ("0" or "S-1-5-18") &&
                PinnedInputSet.ValidSelection(request.Path, request.PinnedPaths),
            UserExecutionOperationKind.FileRead => !terminal && request.Path is not null
                && noDestination && noName && noContent && noMode && noGit && noTerminal
                && request.Offset is >= 0 && request.ExpectedBytes is >= 0 and <= UserExecutionFileReads.MaximumChunkBytes
                && !request.Overwrite,
            UserExecutionOperationKind.FileWrite => !terminal && request.Path is not null
                && noDestination && noName && request.ContentBase64 is not null && noMode
                && noGit && noTerminal && noStaging && !request.Overwrite,
            UserExecutionOperationKind.FileWriteIfMatch => !terminal && request.Path is not null
                && noDestination && noName && request.ContentBase64 is not null && noMode
                && noGit && noTerminal && noStaging && !request.Overwrite
                && request.ExpectedSha256 is { Length: 64 } hash && hash.All(Uri.IsHexDigit),
            UserExecutionOperationKind.FileRename => !terminal && request.Path is not null
                && noDestination && request.NewName is not null && request.FileName is null
                && noContent && noMode && noGit && noTerminal && noStaging && !request.Overwrite,
            UserExecutionOperationKind.FileMove or UserExecutionOperationKind.FileCopy => !terminal
                && request.Path is not null && request.DestinationPath is not null && noName
                && noContent && noMode && noGit && noTerminal && noStaging,
            UserExecutionOperationKind.FileUpload => !terminal && request.Path is not null
                && noDestination && request.NewName is null && request.FileName is not null
                && request.ContentBase64 is not null && noMode && noGit && noTerminal && noStaging
                && !request.Overwrite,
            UserExecutionOperationKind.FileSetUnixPermissions => !terminal && request.Path is not null
                && noDestination && noName && noContent && request.UnixMode is not null
                && noGit && noTerminal && noStaging && !request.Overwrite,
            // Staging operations act on one path beside which the destination already lives, except the
            // commit that publishes a fully received staging file under its destination name.
            UserExecutionOperationKind.FileCreateStaging or UserExecutionOperationKind.FileGetStagingLength
                or UserExecutionOperationKind.FileDeleteStaging => !terminal && request.Path is not null
                    && noDestination && noName && noContent && noMode && noGit && noTerminal && noStaging
                    && !request.Overwrite,
            UserExecutionOperationKind.FileAppendStaging => !terminal && request.Path is not null
                && noDestination && noName && request.ContentBase64 is not null && noMode && noGit
                && noTerminal && request.Offset is >= 0 && request.ExpectedBytes is >= 0
                && !request.Overwrite,
            UserExecutionOperationKind.FileCommitStaging => !terminal && request.Path is not null
                && request.DestinationPath is not null && noName && noContent && noMode && noGit
                && noTerminal && noStaging && !request.Overwrite,
            UserExecutionOperationKind.GitFileRevisions => !terminal && request.Path is not null
                && noDestination && noName && noContent && noMode && noGit && noTerminal && noStaging
                && !request.Overwrite && GitDirectoryIdentity.ValidRevisionPaths(request.GitPaths),
            UserExecutionOperationKind.GitSearchDirectory => !terminal && request.Path is not null
                && noDestination && noName && noContent && noMode && noGit && noTerminal
                && request.ExpectedBytes is null && !request.Overwrite
                && request.Offset is null or >= 0 and < GitDirectoryIdentity.MaxDirectoryOffset,
            UserExecutionOperationKind.GitExecute => !terminal && request.Path is not null
                && noDestination && noName && noContent && noMode && request.GitArguments is not null
                && noTerminal && noStaging && !request.Overwrite
                && (noGitCredentials || request.GitCredentials!.IsValid()),
            UserExecutionOperationKind.GitTextRead or UserExecutionOperationKind.GitTextWrite =>
                !terminal && request.Path is not null && noDestination && request.NewName is null
                && GitDirectoryIdentity.ValidTextPath(request.FileName) && noMode && noGit && noTerminal && noStaging
                && !request.Overwrite && (request.Operation == UserExecutionOperationKind.GitTextRead ? noContent
                    : !noContent && request.ExpectedSha256 is { Length: 64 } textHash && textHash.All(Uri.IsHexDigit)),
            UserExecutionOperationKind.GitConflictSnapshot => !terminal && request.Path is not null
                && noDestination && request.NewName is null && Git.GitConflictFileAccess.IsRelativePath(request.FileName)
                && noContent && noMode && noGit && noTerminal && noStaging && !request.Overwrite,
            UserExecutionOperationKind.GitConflictWrite => !terminal && request.Path is not null
                && noDestination && request.NewName is null && Git.GitConflictFileAccess.IsRelativePath(request.FileName)
                && request.ContentBase64 is not null && noMode && noGit && noTerminal && noStaging && !request.Overwrite
                && (request.ExpectedSha256 == "deleted" || request.ExpectedSha256 is { Length: 64 } hash && hash.All(Uri.IsHexDigit)),
            UserExecutionOperationKind.TerminalStart => terminal && request.Path is not null
                && noDestination && noName && noContent && noMode && noGit && noStaging
                && request.TerminalColumns is not null && request.TerminalRows is not null
                && request.TerminalWidthPixels is not null && request.TerminalHeightPixels is not null
                && !request.Overwrite,
            _ => false,
        };
    }
}

using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.UserExecution;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Common;
using System.Text.Json;

namespace RelaxKonOS.Server.Privileged;

public sealed class PrivilegedFileService(IPrivilegedOperationTransport runner) : IPrivilegedFileService
{
    public Task<FilePropertiesDto> SetUnixOwnershipAsync(PrivilegedFileAuthorizationSource source, string path, string owner, string group, bool recursive, CancellationToken cancellationToken = default)
        => SendAsync<FilePropertiesDto>(new PrivilegedOperationRequest(PrivilegedOperationKind.FileSetUnixOwnership, Path: path,
            FileAuthorizationSource: source, UnixOwner: owner, UnixGroup: group, Recursive: recursive), path, cancellationToken);
    public async Task<IReadOnlyList<SpecialLocationDto>> GetSpecialLocationsAsync(PrivilegedFileAuthorizationSource source, string home, CancellationToken cancellationToken = default)
        => await SendAsync<SpecialLocationDto[]>(new PrivilegedOperationRequest(PrivilegedOperationKind.FileGetSpecialLocations,
            Path: home, FileAuthorizationSource: source), home, cancellationToken);

    public Task<FileSystemEntryDto?> GetInfoAsync(PrivilegedFileAuthorizationSource source, string path, CancellationToken cancellationToken = default)
        => SendAsync<FileSystemEntryDto?>(new PrivilegedOperationRequest(PrivilegedOperationKind.FileGetInfo,
            Path: path, FileAuthorizationSource: source), path, cancellationToken);

    public Task<FilePropertiesDto?> GetPropertiesAsync(PrivilegedFileAuthorizationSource source, string path, CancellationToken cancellationToken = default)
        => SendAsync<FilePropertiesDto?>(new PrivilegedOperationRequest(PrivilegedOperationKind.FileGetProperties,
            Path: path, FileAuthorizationSource: source), path, cancellationToken);

    public Task<FilePropertiesDto> SetUnixPermissionsAsync(PrivilegedFileAuthorizationSource source, string path, int unixMode, bool recursive, CancellationToken cancellationToken = default)
        => SendAsync<FilePropertiesDto>(new PrivilegedOperationRequest(PrivilegedOperationKind.FileSetUnixPermissions,
            Path: path, FileAuthorizationSource: source, UnixMode: unixMode, Recursive: recursive), path, cancellationToken);

    public async Task<DirectoryDto> ListDirectoryAsync(PrivilegedFileAuthorizationSource source, string path, CancellationToken cancellationToken = default)
    {
        return await SendAsync<DirectoryDto>(new PrivilegedOperationRequest(PrivilegedOperationKind.FileListDirectory,
            Path: path, FileAuthorizationSource: source), path, cancellationToken);
    }

    public async Task<(Stream Stream, string FileName)> OpenReadAsync(PrivilegedFileAuthorizationSource source, string path, CancellationToken cancellationToken = default)
    {
        var metadata = await ReadChunkAsync(0, 0, cancellationToken);
        return (new UserExecutionReadStream(metadata.Length, ReadChunkAsync), metadata.FileName);

        Task<UserExecutionFileRead> ReadChunkAsync(long offset, int count, CancellationToken ct)
            => SendAsync<UserExecutionFileRead>(new PrivilegedOperationRequest(PrivilegedOperationKind.FileRead,
                Path: path, FileAuthorizationSource: source, Offset: offset, ReadCount: count), path, ct);
    }

    public async Task<FileEntryDto> WriteAsync(PrivilegedFileAuthorizationSource source, string path, Stream content, CancellationToken cancellationToken = default)
    {
        using var bytes = await ReadContentAsync(content, cancellationToken);
        return await SendAsync<FileEntryDto>(new PrivilegedOperationRequest(PrivilegedOperationKind.FileWrite, Path: path,
            ContentBase64: Convert.ToBase64String(bytes.ToArray()), FileAuthorizationSource: source), path, cancellationToken);
    }

    public async Task DeleteAsync(PrivilegedFileAuthorizationSource source, string path, CancellationToken cancellationToken = default)
        => EnsureSuccess(await runner.ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.FileDelete,
            Path: path, FileAuthorizationSource: source), cancellationToken), path);

    public async Task<FileSystemEntryDto> RenameAsync(PrivilegedFileAuthorizationSource source, string sourcePath, string newName, CancellationToken cancellationToken = default)
    {
        return await SendAsync<FileSystemEntryDto>(new PrivilegedOperationRequest(PrivilegedOperationKind.FileRename,
            Path: sourcePath, NewName: newName, FileAuthorizationSource: source), sourcePath, cancellationToken);
    }

    public async Task<FileSystemEntryDto> MoveAsync(PrivilegedFileAuthorizationSource source, string sourcePath, string destinationPath, bool overwrite, CancellationToken cancellationToken = default)
    {
        return await SendAsync<FileSystemEntryDto>(new PrivilegedOperationRequest(PrivilegedOperationKind.FileMove, Path: sourcePath,
            DestinationPath: destinationPath, Overwrite: overwrite, FileAuthorizationSource: source), sourcePath, cancellationToken);
    }

    public async Task<FileSystemEntryDto> CopyAsync(PrivilegedFileAuthorizationSource source, string sourcePath, string destinationPath, bool overwrite, CancellationToken cancellationToken = default)
    {
        return await SendAsync<FileSystemEntryDto>(new PrivilegedOperationRequest(PrivilegedOperationKind.FileCopy, Path: sourcePath,
            DestinationPath: destinationPath, Overwrite: overwrite, FileAuthorizationSource: source), sourcePath, cancellationToken);
    }

    public async Task<FileEntryDto> UploadAsync(PrivilegedFileAuthorizationSource source, string targetDirectoryPath, string fileName, Stream content, CancellationToken cancellationToken = default)
    {
        using var bytes = await ReadContentAsync(content, cancellationToken);
        var path = Path.Combine(targetDirectoryPath, fileName);
        return await SendAsync<FileEntryDto>(new PrivilegedOperationRequest(PrivilegedOperationKind.FileUpload, Path: targetDirectoryPath,
            FileName: fileName, ContentBase64: Convert.ToBase64String(bytes.ToArray()),
            FileAuthorizationSource: source), path, cancellationToken);
    }

    public async Task CreateDirectoryAsync(PrivilegedFileAuthorizationSource source, string path, CancellationToken cancellationToken = default)
        => EnsureSuccess(await runner.ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.FileCreateDirectory,
            Path: path, FileAuthorizationSource: source), cancellationToken), path);

    public async Task CreateStagingAsync(PrivilegedFileAuthorizationSource source, string stagingPath, CancellationToken cancellationToken = default)
    {
        var result = await runner.ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.FileCreateStaging,
            Path: stagingPath, FileAuthorizationSource: source), cancellationToken);
        EnsureSuccess(result, stagingPath);
    }

    public async Task<long> AppendChunkAsync(PrivilegedFileAuthorizationSource source, string stagingPath, long offset, Stream content, CancellationToken cancellationToken = default)
    {
        using var bytes = await ReadContentAsync(content, cancellationToken);
        var result = await runner.ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.FileUploadChunk,
            Path: stagingPath, Offset: offset, ContentBase64: Convert.ToBase64String(bytes.ToArray()),
            FileAuthorizationSource: source), cancellationToken);
        if (!result.Success) throw ToException(result, stagingPath);
        // The Helper reports the length it actually flushed; failing back to arithmetic would let the
        // server confirm bytes that were never written.
        return result.Offset ?? throw new IOException("Privileged Helper did not confirm the flushed staging length.");
    }

    public async Task<FileEntryDto> CommitAsync(PrivilegedFileAuthorizationSource source, string stagingPath, string destinationFileName, CancellationToken cancellationToken = default)
    {
        return await SendAsync<FileEntryDto>(new PrivilegedOperationRequest(PrivilegedOperationKind.FileUploadCommit,
            Path: stagingPath, FileName: destinationFileName, FileAuthorizationSource: source), stagingPath, cancellationToken);
    }

    public Task<long> StagingLengthAsync(PrivilegedFileAuthorizationSource source, string stagingPath, CancellationToken cancellationToken = default)
        => SendAsync<long>(new PrivilegedOperationRequest(PrivilegedOperationKind.FileGetStagingLength,
            Path: stagingPath, FileAuthorizationSource: source), stagingPath, cancellationToken);

    public Task<bool> DeleteStagingAsync(PrivilegedFileAuthorizationSource source, string stagingPath, CancellationToken cancellationToken = default)
        => SendAsync<bool>(new PrivilegedOperationRequest(PrivilegedOperationKind.FileDeleteStaging,
            Path: stagingPath, FileAuthorizationSource: source), stagingPath, cancellationToken);

    private static void EnsureSuccess(RelaxKonOS.Protocol.Privileged.PrivilegedOperationResult result, string path)
    {
        if (!result.Success) throw ToException(result, path);
    }

    private async Task<T> SendAsync<T>(PrivilegedOperationRequest request, string path, CancellationToken cancellationToken)
    {
        var result = await runner.ExecuteAsync(request, cancellationToken);
        EnsureSuccess(result, path);
        try
        {
            return JsonSerializer.Deserialize<T>(Convert.FromBase64String(result.OutputBase64
                ?? throw new IOException("Privileged Helper returned no file result.")), RelaxKonOsJsonOptions.Default)!;
        }
        catch (Exception error) when (error is FormatException or JsonException)
        {
            throw new IOException("Privileged Helper returned an invalid file result.", error);
        }
    }

    private static Exception ToException(PrivilegedOperationResult result, string path) => result.ProblemCode switch
    {
        PrivilegedProblemCode.ContentTooLarge => new HostFileExecutionException(413, "content-too-large", "File content exceeds the single-operation limit."),
        PrivilegedProblemCode.NotFound => new FileNotFoundException(result.Error ?? "File not found", path),
        PrivilegedProblemCode.HelperUnavailable or PrivilegedProblemCode.TimedOut
            => new InvalidOperationException(result.Error ?? "Privileged helper unavailable"),
        PrivilegedProblemCode.AccessDenied or PrivilegedProblemCode.ResourceNotAllowed
            => new UnauthorizedAccessException(result.Error),
        PrivilegedProblemCode.InvalidRequest or PrivilegedProblemCode.InvalidProtocol
            => new ArgumentException(result.Error ?? "Invalid privileged file request"),
        _ => new IOException(result.Error ?? "Privileged file operation failed"),
    };

    private static async Task<MemoryStream> ReadContentAsync(Stream content, CancellationToken cancellationToken)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var read = await content.ReadAsync(chunk, cancellationToken);
            if (read == 0) return buffer;
            if (buffer.Length + read > PrivilegedOperationProtocol.MaximumFileContentBytes)
            {
                await buffer.DisposeAsync();
                throw new IOException("Privileged file content exceeds the Helper limit.");
            }
            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }
    }
}

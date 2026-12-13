using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Protocol.Files;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace RelaxKonOS.Client.Services.ServerCenter;

/// <summary>
/// Provides the subset of the remote file API needed by desktop editors while an SSH desktop
/// is active. Every operation creates an SFTP connection whose host key is checked against the
/// fingerprint accepted for the current SSH desktop session.
/// </summary>
public sealed class SshExplorerClient(SshDesktopSession session) : IExplorerClient
{
    private SshFileSource? Source { get; init; }
    private CancellationToken Lifetime { get; init; }
    private readonly Func<SshFileSource, ISftpClient> _connect = session.OpenFileClient;

    internal SshExplorerClient(SshDesktopSession session, Func<SshFileSource, ISftpClient> connect) : this(session) =>
        _connect = connect;

    internal SshExplorerClient Bind(SshFileSource source, CancellationToken lifetime) =>
        new(session, _connect) { Source = source, Lifetime = lifetime };

    public Task<IReadOnlyList<DriveDto>> GetDrivesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<DriveDto>>([new DriveDto("/", "/", null, null, true, true)]);

    public Task<IReadOnlyList<SpecialLocationDto>> GetSpecialLocationsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SpecialLocationDto>>([]);

    public Task<DirectoryDto> GetDirectoryAsync(string? path, CancellationToken ct = default) =>
        ExecuteAsync((client, check) =>
        {
            client.ChangeDirectory(string.IsNullOrWhiteSpace(path) ? "." : path);
            var directoryPath = client.WorkingDirectory;
            check();
            var entries = client.ListDirectory(directoryPath)
                .Where(entry => entry.Name is not ("." or ".."))
                .ToArray();
            var directories = entries.Where(entry => entry.IsDirectory && !entry.IsSymbolicLink)
                .Select(ToDirectoryEntry)
                .ToArray();
            var files = entries.Where(entry => !entry.IsDirectory || entry.IsSymbolicLink)
                .Select(ToFileEntry)
                .ToArray();
            return new DirectoryDto(directoryPath, DirectoryName(directoryPath), FileSystemEntryType.Directory,
                directories, files, null, null);
        }, ct);

    public Task<FileSystemEntryDto?> GetInfoAsync(string path, CancellationToken ct = default) =>
        ExecuteAsync<FileSystemEntryDto?>((client, check) =>
        {
            if (!client.Exists(path)) return null;
            check();
            var entry = client.Get(path);
            return entry.IsDirectory && !entry.IsSymbolicLink ? ToDirectoryEntry(entry) : ToFileSystemEntry(entry);
        }, ct);

    public async Task<(Stream Stream, string FileName)?> DownloadAsync(string path, CancellationToken ct = default, Func<bool>? isCurrent = null)
    {
        var stream = new MemoryStream();
        try
        {
            var found = await ExecuteAsync((client, check) =>
            {
                if (!client.Exists(path)) return false;
                check();
                client.DownloadFile(path, stream);
                return true;
            }, ct, isCurrent).ConfigureAwait(false);
            if (found)
            {
                stream.Position = 0;
                return (stream, Path.GetFileName(path));
            }
        }
        catch { stream.Dispose(); throw; }
        stream.Dispose();
        return null;
    }

    public Task<byte[]?> ReadFileAsync(string path, CancellationToken ct = default) =>
        ExecuteAsync<byte[]?>((client, check) =>
        {
            if (!client.Exists(path)) return null;
            check();
            using var stream = new MemoryStream();
            client.DownloadFile(path, stream);
            return stream.ToArray();
        }, ct);

    public Task<FileEntryDto> WriteFileAsync(string path, byte[] content, CancellationToken ct = default) =>
        ExecuteAsync((client, check) =>
        {
            // Never recreate a destination deleted after the editor's last read.
            return ToFileEntry(WriteEditorContent(client, path, content, FileMode.Truncate, check));
        }, ct);

    // The provider can request exclusive creation, but cannot compare a previous content digest.
    internal Task<string> CreateEditorFileAsync(string path, byte[] content, CancellationToken ct) =>
        ExecuteAsync((client, check) =>
        {
            if (client.Exists(path)) throw new RelaxKonOS.AppSDK.EditorWriteConflictException("Destination already exists.");
            check();
            WriteEditorContent(client, path, content, FileMode.CreateNew, check);
            return RelaxKonOS.Protocol.Git.GitTextFileWrite.Version(content);
        }, ct);

    private static ISftpFile WriteEditorContent(ISftpClient client, string path, byte[] content, FileMode mode, Action check)
    {
        // An OPEN rejection (e.g. an exclusive-create race) is not a lost WRITE receipt.
        var target = client.Open(path, mode, FileAccess.Write);
        try
        {
            using (target)
            {
                using var stream = new MemoryStream(content, writable: false);
                using var input = new TransferInput(stream, check);
                input.CopyTo(target);
            }
            check();
            var entry = client.Get(path);
            if (entry.Length != content.LongLength) throw new IOException("SFTP write was not confirmed.");
            return entry;
        }
        catch (Renci.SshNet.Common.SshException error)
        {
            throw new IOException("SFTP write was not confirmed.", error);
        }
    }

    public Task<FileSystemEntryDto> CreateDirectoryAsync(string path, CancellationToken ct = default) =>
        ExecuteAsync((client, check) =>
        {
            client.CreateDirectory(path);
            check();
            return ToDirectoryEntry(client.Get(path));
        }, ct);

    public Task DeleteAsync(string path, CancellationToken ct = default) =>
        ExecuteAsync((client, check) =>
        {
            var entry = client.Get(path);
            check();
            if (entry.IsDirectory && !entry.IsSymbolicLink) client.DeleteDirectory(path);
            else client.DeleteFile(path);
            return true;
        }, ct);

    public Task<FileSystemEntryDto> RenameAsync(string sourcePath, string newName, CancellationToken ct = default) =>
        ExecuteAsync((client, check) =>
        {
            var target = Combine(ParentPath(sourcePath), newName);
            client.RenameFile(sourcePath, target);
            check();
            var entry = client.Get(target);
            return entry.IsDirectory && !entry.IsSymbolicLink ? ToDirectoryEntry(entry) : ToFileSystemEntry(entry);
        }, ct);

    public Task<FileSystemEntryDto> MoveAsync(string sourcePath, string destinationPath, bool overwrite = false, CancellationToken ct = default) =>
        ExecuteAsync((client, check) =>
        {
            if (!overwrite && client.Exists(destinationPath)) throw new IOException("Destination already exists.");
            check();
            client.RenameFile(sourcePath, destinationPath);
            check();
            var entry = client.Get(destinationPath);
            return entry.IsDirectory && !entry.IsSymbolicLink ? ToDirectoryEntry(entry) : ToFileSystemEntry(entry);
        }, ct);

    public Task<FileEntryDto> UploadAsync(string targetDirectoryPath, string fileName, Stream content,
        IProgress<long>? progress = null, CancellationToken ct = default) =>
        ExecuteAsync((client, check) =>
        {
            var target = Combine(targetDirectoryPath, fileName);
            if (client.Exists(target)) throw new IOException("Destination already exists.");
            check();
            using var upload = new TransferInput(content, check);
            client.UploadFile(upload, target, canOverride: false, uploaded =>
            {
                try { check(); }
                catch (OperationCanceledException) { return; }
                progress?.Report((long)uploaded);
            });
            check();
            return ToFileEntry(client.Get(target));
        }, ct);

    public Task<FileOperationDto> StartOperationAsync(StartFileOperationRequest request, CancellationToken ct = default) => Unsupported<FileOperationDto>();
    public Task<IReadOnlyList<FileOperationDto>> ListOperationsAsync(CancellationToken ct = default) => Unsupported<IReadOnlyList<FileOperationDto>>();
    public Task<FileOperationDto> GetOperationAsync(Guid id, CancellationToken ct = default) => Unsupported<FileOperationDto>();
    public Task<FileOperationDto> CancelOperationAsync(Guid id, CancellationToken ct = default) => Unsupported<FileOperationDto>();
    public Task<FileOperationDto> DecideOperationAsync(Guid id, FileOperationDecisionRequest request, CancellationToken ct = default) => Unsupported<FileOperationDto>();
    public Task<FileElevationResult> ElevateFileAccessAsync(string path, FileElevationCapability capability, string? password = null, string? administratorUsername = null, CancellationToken ct = default) => Unsupported<FileElevationResult>();
    public Task<FileElevationResult> ElevateFileOperationAsync(IReadOnlyList<string> directoryPaths, FileElevationCapability capability, string? password = null, string? administratorUsername = null, CancellationToken ct = default) => Unsupported<FileElevationResult>();
    public Task<FilePropertiesDto?> GetPropertiesAsync(string path, CancellationToken ct = default) => Unsupported<FilePropertiesDto?>();
    public Task<FilePropertiesDto> SetUnixPermissionsAsync(string path, int unixMode, bool recursive, CancellationToken ct = default) => Unsupported<FilePropertiesDto>();
    public Task<FilePropertiesDto> SetUnixOwnershipAsync(string path, string owner, string group, bool recursive, CancellationToken ct = default) => Unsupported<FilePropertiesDto>();
    public Task<FileSystemEntryDto> CopyAsync(string sourcePath, string destinationPath, bool overwrite = false, CancellationToken ct = default) => Unsupported<FileSystemEntryDto>();

    private async Task<T> ExecuteAsync<T>(Func<ISftpClient, Action, T> action, CancellationToken ct,
        Func<bool>? isCurrent = null)
    {
        var source = Source ?? session.CaptureFileSource();
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            Lifetime.ThrowIfCancellationRequested();
            if (source.Endpoint is null || !session.IsFileSourceCurrent(source) || isCurrent?.Invoke() == false)
                throw new OperationCanceledException("SSH file source changed.");
        }

        Check();
        return await Task.Run(() =>
        {
            Check();
            using var client = _connect(source);
            Check();
            T result;
            try { result = action(client, Check); }
            catch { Check(); throw; }
            Check();
            return result;
        }, ct).ConfigureAwait(false);
    }

    // SSH.NET reads input synchronously. Do not consume another chunk after the binding expires.
    // The original stream belongs to the caller.
    private sealed class TransferInput(Stream input, Action check) : Stream
    {
        public override bool CanRead => input.CanRead;
        public override bool CanSeek => input.CanSeek;
        public override bool CanWrite => false;
        public override long Length => input.Length;
        public override long Position { get => input.Position; set => input.Position = value; }
        public override long Seek(long offset, SeekOrigin origin) => input.Seek(offset, origin);
        public override int Read(byte[] buffer, int offset, int count)
        {
            check();
            var read = input.Read(buffer, offset, count);
            check();
            return read;
        }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static Task<T> Unsupported<T>() => Task.FromException<T>(new NotSupportedException("This SFTP operation is not available in an SSH desktop."));

    private static FileSystemEntryDto ToDirectoryEntry(ISftpFile entry) =>
        new(entry.FullName, entry.Name, null, FileSystemEntryType.Directory, null, Modified(entry), null,
            IsHidden(entry.Name), false, null);

    private static FileSystemEntryDto ToFileSystemEntry(ISftpFile entry) =>
        new(entry.FullName, entry.Name, entry.Length, FileSystemEntryType.File, null, Modified(entry), null,
            IsHidden(entry.Name), false, MimeType(entry.Name));

    private static FileEntryDto ToFileEntry(ISftpFile entry) =>
        new(entry.FullName, entry.Name, Path.GetExtension(entry.Name), entry.Length, null, Modified(entry), null,
            IsHidden(entry.Name), false, MimeType(entry.Name));

    private static DateTimeOffset? Modified(ISftpFile entry) => entry.LastWriteTime == default
        ? null
        : new DateTimeOffset(entry.LastWriteTime.ToUniversalTime());

    private static bool IsHidden(string name) => name.StartsWith(".", StringComparison.Ordinal) && name.Length > 1;
    private static string MimeType(string name) => "application/octet-stream";
    private static string DirectoryName(string path) => path == "/" ? "/" : Path.GetFileName(path.TrimEnd('/'));
    private static string ParentPath(string path)
    {
        var trimmed = path.TrimEnd('/');
        var separator = trimmed.LastIndexOf('/');
        return separator <= 0 ? "/" : trimmed[..separator];
    }
    private static string Combine(string directory, string name) => directory.TrimEnd('/') + "/" + name;
}

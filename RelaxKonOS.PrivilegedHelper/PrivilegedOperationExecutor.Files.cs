using System.Text;
using System.Text.Json;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

public static partial class PrivilegedOperationExecutor
{
    static async Task<PrivilegedOperationResult> ReadFileAsync(string? path, IReadOnlyList<string> roots, long offset, int count)
    {
        var canonical = ValidatePath(path, roots);
        await using var file = OperatingSystem.IsLinux()
            ? RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.OpenRead(canonical)
            : new FileStream(canonical, FileMode.Open, FileAccess.Read, FileShare.Read);
        var chunk = RelaxKonOS.Protocol.UserExecution.UserExecutionFileReads.Read(file,
            Path.GetFileName(canonical), "application/octet-stream", offset, count);
        return new PrivilegedOperationResult(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(chunk, RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default)));
    }

    static async Task<PrivilegedOperationResult> WriteFileAsync(string? path, string? contentBase64, IReadOnlyList<string> roots)
    {
        var canonical = ValidatePath(path, roots);
        var content = DecodeContent(contentBase64);
        if (OperatingSystem.IsLinux())
        {
            RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.WriteAllBytes(canonical, content);
            return FileOutput(FileEntry(RequiredLinuxMetadata(canonical)));
        }
        var directory = Path.GetDirectoryName(canonical);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) throw new DirectoryNotFoundException();
        await File.WriteAllBytesAsync(canonical, content);
        return FileOutput(FileEntry(canonical));
    }

    static PrivilegedOperationResult Delete(string? path, IReadOnlyList<string> roots)
    {
        var canonical = ValidatePath(path, roots);
        if (OperatingSystem.IsLinux())
        {
            RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.Delete(canonical);
            return new PrivilegedOperationResult(true);
        }
        if (Directory.Exists(canonical)) Directory.Delete(canonical, recursive: true);
        else if (File.Exists(canonical)) File.Delete(canonical);
        else throw new FileNotFoundException();
        return new PrivilegedOperationResult(true);
    }

    static PrivilegedOperationResult Rename(string? sourcePath, string? newName, IReadOnlyList<string> roots)
    {
        var source = ValidatePath(sourcePath, roots);
        if (string.IsNullOrWhiteSpace(newName) || newName is "." or ".." || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || newName.Contains(Path.DirectorySeparatorChar) || newName.Contains(Path.AltDirectorySeparatorChar))
            throw new ArgumentException("invalid file name");
        var destination = ValidatePath(Path.Combine(Path.GetDirectoryName(source)!, newName), roots);
        if (OperatingSystem.IsLinux())
        {
            RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.Rename(source, newName);
            return FileOutput(SystemEntry(RequiredLinuxMetadata(destination)));
        }
        if (Directory.Exists(source)) new DirectoryInfo(source).MoveTo(destination);
        else if (File.Exists(source)) File.Move(source, destination);
        else throw new FileNotFoundException();
        return FileOutput(SystemEntry(destination));
    }

    static PrivilegedOperationResult Move(string? sourcePath, string? destinationPath, bool overwrite, IReadOnlyList<string> roots)
    {
        var source = ValidatePath(sourcePath, roots);
        var destination = ValidatePath(destinationPath, roots);
        if (OperatingSystem.IsLinux())
        {
            RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.Move(source, destination, overwrite);
            return FileOutput(SystemEntry(RequiredLinuxMetadata(destination)));
        }
        if (Directory.Exists(source))
        {
            if (Directory.Exists(destination) && overwrite) Directory.Delete(destination, recursive: true);
            Directory.Move(source, destination);
        }
        else if (File.Exists(source)) File.Move(source, destination, overwrite);
        else throw new FileNotFoundException();
        return FileOutput(SystemEntry(destination));
    }

    static PrivilegedOperationResult Copy(string? sourcePath, string? destinationPath, bool overwrite, IReadOnlyList<string> roots)
    {
        var source = ValidatePath(sourcePath, roots);
        var destination = ValidatePath(destinationPath, roots);
        if (OperatingSystem.IsLinux())
        {
            RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.Copy(source, destination, overwrite);
            return FileOutput(SystemEntry(RequiredLinuxMetadata(destination)));
        }
        if (Directory.Exists(source))
        {
            if (Directory.Exists(destination) && overwrite) Directory.Delete(destination, recursive: true);
            CopyDirectory(source, destination, roots);
        }
        else if (File.Exists(source)) File.Copy(source, destination, overwrite);
        else throw new FileNotFoundException();
        return FileOutput(SystemEntry(destination));
    }

    static async Task<PrivilegedOperationResult> UploadAsync(string? targetDirectoryPath, string? fileName, string? contentBase64, IReadOnlyList<string> roots)
    {
        var directory = ValidatePath(targetDirectoryPath, roots);
        if (string.IsNullOrWhiteSpace(fileName) || fileName is "." or ".." || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || fileName.Contains(Path.DirectorySeparatorChar) || fileName.Contains(Path.AltDirectorySeparatorChar))
            throw new ArgumentException("invalid file name");
        var target = ValidatePath(Path.Combine(directory, fileName), roots);
        if (OperatingSystem.IsLinux())
        {
            RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.WriteAllBytes(target, DecodeContent(contentBase64));
            return FileOutput(FileEntry(RequiredLinuxMetadata(target)));
        }
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException();
        await File.WriteAllBytesAsync(target, DecodeContent(contentBase64));
        return FileOutput(FileEntry(target));
    }

    static PrivilegedOperationResult CreateDirectory(string? path, IReadOnlyList<string> roots)
    {
        var canonical = ValidatePath(path, roots);
        if (OperatingSystem.IsLinux())
        {
            if (RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.GetMetadata(canonical) is not null)
                return Fail(17, PrivilegedProblemCode.Conflict, "directory already exists");
            RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.CreateDirectory(canonical);
            return new PrivilegedOperationResult(true);
        }
        if (Directory.Exists(canonical)) return Fail(17, PrivilegedProblemCode.Conflict, "directory already exists");
        Directory.CreateDirectory(canonical);
        return new PrivilegedOperationResult(true);
    }

// ---- Resumable upload staging --------------------------------------------------------------------
// These two operations exist so a large upload into a protected directory does not need a request that
// carries the whole file: the single-request route is capped by MaximumFileContentBytes. Their shapes are
// deliberately narrower than FileWrite/FileMove, so they cannot become a "write any path as
// administrator" primitive even if the Server side is compromised:
//   * the target of a chunk must be a staging file, recognisable by its own name;
//   * the destination of a commit is a file-name component inside the staging file's own directory.

    /// <summary>Suffix of a session staging file. Mirrors the shared protocol constant; the Helper does not
    /// reference the protocol project's file-upload types.</summary>
    const string StagingExtension = ".rkup";

    /// <summary>Hex length of the session id embedded in a staging file name.</summary>
    const int StagingSessionIdLength = 32;

    static async Task<PrivilegedOperationResult> AppendUploadChunkAsync(string? stagingPath, long? offset, string? contentBase64, IReadOnlyList<string> roots)
    {
        var canonical = ValidateStagingPath(stagingPath, roots);
        if (offset is null or < 0) throw new ArgumentException("a non-negative offset is required");
        var content = DecodeContent(contentBase64);
        if (OperatingSystem.IsLinux())
        {
            var length = RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.AppendStaging(canonical,
                offset.Value, content.Length, content);
            return new PrivilegedOperationResult(true, Offset: length);
        }
        await using (var file = new FileStream(canonical, FileMode.Open, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
        {
            // The offset is verified rather than trusted: a mismatch must not silently corrupt the file,
            // because the Server advances its session offset from the value returned here.
            if (file.Length > offset.Value)
            {
                // The Server may have stopped after a chunk write but before persisting its offset.
                // Discard only those unconfirmed bytes; a shorter file still signals lost confirmed data.
                file.SetLength(offset.Value);
                await file.FlushAsync();
            }
            if (file.Length != offset.Value) return Fail(74, PrivilegedProblemCode.Conflict, "staging length does not match the requested offset");
            file.Position = offset.Value;
            await file.WriteAsync(content);
            await file.FlushAsync();
            return new PrivilegedOperationResult(true, Offset: file.Length);
        }
    }

    static PrivilegedOperationResult CommitUpload(string? stagingPath, string? fileName, IReadOnlyList<string> roots)
    {
        var staging = ValidateStagingPath(stagingPath, roots);
        if (string.IsNullOrWhiteSpace(fileName) || fileName is "." or ".."
                                                || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                                                || fileName.Contains(Path.DirectorySeparatorChar) || fileName.Contains(Path.AltDirectorySeparatorChar))
            throw new ArgumentException("invalid file name");
        var directory = Path.GetDirectoryName(staging);
        if (string.IsNullOrEmpty(directory)) throw new ArgumentException("staging path has no directory");
        // The destination is derived from the staging file's own directory, never accepted as a path, so a
        // caller cannot aim the rename somewhere the staging file does not already live.
        var destination = ValidatePath(Path.Combine(directory, fileName), roots);
        if (OperatingSystem.IsLinux())
            return FileOutput(FileEntry(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.CommitStagingFile(staging, destination)));
        if (!File.Exists(staging)) throw new FileNotFoundException();
        File.Move(staging, destination, overwrite: true);
        return FileOutput(FileEntry(destination));
    }

    static string ValidateStagingPath(string? path, IReadOnlyList<string> roots)
    {
        var canonical = ValidatePath(path, roots);
        if (!IsStagingFileName(Path.GetFileName(canonical))) throw new UnauthorizedAccessException();
        return canonical;
    }

    static bool IsStagingFileName(string fileName)
    {
        if (fileName.Length <= StagingSessionIdLength + 1 || fileName[0] != '.'
                                                          || !fileName.EndsWith(StagingExtension, StringComparison.Ordinal)) return false;
        var body = fileName.AsSpan(1, fileName.Length - 1 - StagingExtension.Length);
        var dot = body.LastIndexOf('.');
        if (dot < 0) return false;
        var candidate = body[(dot + 1)..];
        if (candidate.Length != StagingSessionIdLength) return false;
        foreach (var character in candidate)
            if (!Uri.IsHexDigit(character) || char.IsUpper(character)) return false;
        return true;
    }

    static byte[] DecodeContent(string? contentBase64)
    {
        if (contentBase64 is null) throw new ArgumentException("content is required");
        if (contentBase64.Length > ((PrivilegedOperationProtocol.MaximumFileContentBytes + 2) / 3 * 4))
            throw new ArgumentException("content too large");
        var content = Convert.FromBase64String(contentBase64);
        if (content.Length > PrivilegedOperationProtocol.MaximumFileContentBytes) throw new ArgumentException("content too large");
        return content;
    }

    static string ValidatePath(string? path, IReadOnlyList<string> roots)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) throw new ArgumentException("absolute path is required");
        var canonical = Path.GetFullPath(path);
        var root = roots.FirstOrDefault(candidate => IsWithin(canonical, candidate));
        if (root is null) throw new UnauthorizedAccessException();
        EnsureNoReparsePoints(root, canonical);
        return canonical;
    }

    static void EnsureNoReparsePoints(string root, string path)
    {
        // Existing path components must all be real directories/files. This closes the common
        // "approved root/subdir -> symlink -> /etc" traversal before performing the mutation.
        var current = root;
        ThrowIfReparsePoint(current);
        var relative = Path.GetRelativePath(root, path);
        foreach (var segment in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (!File.Exists(current) && !Directory.Exists(current)) break;
            ThrowIfReparsePoint(current);
        }
    }

    static void ThrowIfReparsePoint(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new UnauthorizedAccessException();
    }

    static bool IsWithin(string path, string root) => string.Equals(path, root, GetPathComparison())
                                                      || path.StartsWith(root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar, GetPathComparison());

    static void CopyDirectory(string source, string destination, IReadOnlyList<string> roots)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            var target = ValidatePath(Path.Combine(destination, Path.GetFileName(file)), roots);
            if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) throw new UnauthorizedAccessException();
            File.Copy(file, target, overwrite: false);
        }
        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) throw new UnauthorizedAccessException();
            CopyDirectory(directory, ValidatePath(Path.Combine(destination, Path.GetFileName(directory)), roots), roots);
        }
    }

    static PrivilegedOperationResult ListDirectory(string? path, IReadOnlyList<string> roots)
    {
        var canonical = ValidatePath(path, roots);
        if (OperatingSystem.IsLinux())
        {
            var anchoredResult = RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.WithAnchoredDirectory(canonical, anchored =>
            {
                var directory = new DirectoryInfo(anchored);
                var directories = directory.EnumerateDirectories().Select(item => SystemEntry(RequiredLinuxMetadata(Path.Combine(canonical, item.Name)))).ToArray();
                var files = directory.EnumerateFiles().Select(item => FileEntry(RequiredLinuxMetadata(Path.Combine(canonical, item.Name)))).ToArray();
                var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(canonical));
                return new DirectoryDto(canonical, string.IsNullOrEmpty(name) ? canonical : name, FileSystemEntryType.Directory,
                    directories, files, directory.CreationTimeUtc, directory.LastWriteTimeUtc);
            });
            return FileOutput(anchoredResult);
        }
        var directory = new DirectoryInfo(canonical);
        if (!directory.Exists) throw new DirectoryNotFoundException(canonical);
        var directories = directory.EnumerateDirectories().Select(item => new FileSystemEntryDto(
            item.FullName, item.Name, null, FileSystemEntryType.Directory, item.CreationTimeUtc, item.LastWriteTimeUtc,
            item.LastAccessTimeUtc, item.Attributes.HasFlag(FileAttributes.Hidden), item.Attributes.HasFlag(FileAttributes.System), "inode/directory")).ToArray();
        var files = directory.EnumerateFiles().Select(item => new FileEntryDto(
            item.FullName, item.Name, string.IsNullOrEmpty(item.Extension) ? null : item.Extension[1..].ToLowerInvariant(), item.Length,
            item.CreationTimeUtc, item.LastWriteTimeUtc, item.LastAccessTimeUtc, item.Attributes.HasFlag(FileAttributes.Hidden),
            item.Attributes.HasFlag(FileAttributes.System), "application/octet-stream")).ToArray();
        var result = new DirectoryDto(directory.FullName, directory.Name, FileSystemEntryType.Directory, directories, files,
            directory.CreationTimeUtc, directory.LastWriteTimeUtc);
        return new PrivilegedOperationResult(true, OutputBase64: Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(result))));
    }

    static PrivilegedOperationResult GetSpecialLocations(string? home, IReadOnlyList<string> roots)
    {
        var canonical = ValidatePath(home, roots);
        if (OperatingSystem.IsLinux())
        {
            if (RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.GetMetadata(canonical) is not { IsDirectory: true })
                throw new DirectoryNotFoundException();
            var anchoredCandidates = new[]
            {
                (SpecialFolderKind.Home, "主目录", canonical), (SpecialFolderKind.Desktop, "桌面", Path.Combine(canonical, "Desktop")),
                (SpecialFolderKind.Documents, "文档", Path.Combine(canonical, "Documents")), (SpecialFolderKind.Downloads, "下载", Path.Combine(canonical, "Downloads")),
                (SpecialFolderKind.Pictures, "图片", Path.Combine(canonical, "Pictures")), (SpecialFolderKind.Music, "音乐", Path.Combine(canonical, "Music")),
                (SpecialFolderKind.Videos, "视频", Path.Combine(canonical, "Videos")),
            };
            return FileOutput(anchoredCandidates.Where(item => RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.GetMetadata(item.Item3) is { IsDirectory: true })
                .Select(item => new SpecialLocationDto(item.Item1, item.Item2, item.Item3)).ToArray());
        }
        if (!Directory.Exists(canonical)) throw new DirectoryNotFoundException();
        var candidates = new[]
        {
            (SpecialFolderKind.Home, "主目录", canonical),
            (SpecialFolderKind.Desktop, "桌面", Path.Combine(canonical, "Desktop")),
            (SpecialFolderKind.Documents, "文档", Path.Combine(canonical, "Documents")),
            (SpecialFolderKind.Downloads, "下载", Path.Combine(canonical, "Downloads")),
            (SpecialFolderKind.Pictures, "图片", Path.Combine(canonical, "Pictures")),
            (SpecialFolderKind.Music, "音乐", Path.Combine(canonical, "Music")),
            (SpecialFolderKind.Videos, "视频", Path.Combine(canonical, "Videos")),
        };
        return FileOutput(candidates.Where(item => Directory.Exists(item.Item3))
            .Select(item => new SpecialLocationDto(item.Item1, item.Item2, item.Item3)).ToArray());
    }

    static PrivilegedOperationResult GetInfo(string? path, IReadOnlyList<string> roots)
    {
        var canonical = ValidatePath(path, roots);
        if (OperatingSystem.IsLinux())
            return FileOutput(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.GetMetadata(canonical) is { } metadata
                ? SystemEntry(metadata) : null);
        return FileOutput(File.Exists(canonical) || Directory.Exists(canonical) ? SystemEntry(canonical) : null);
    }

    static PrivilegedOperationResult GetProperties(string? path, IReadOnlyList<string> roots)
    {
        var canonical = ValidatePath(path, roots);
        if (OperatingSystem.IsLinux())
            return FileOutput(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.GetMetadata(canonical) is { } metadata
                ? Properties(metadata) : null);
        if (!File.Exists(canonical) && !Directory.Exists(canonical)) return FileOutput<FilePropertiesDto?>(null);
        var info = new FileInfo(canonical);
        var attributes = File.GetAttributes(canonical);
        var isDirectory = attributes.HasFlag(FileAttributes.Directory);
        var mode = OperatingSystem.IsLinux() ? (int)File.GetUnixFileMode(canonical) : (int?)null;
        return FileOutput(new FilePropertiesDto(canonical, Path.GetFileName(canonical),
            isDirectory ? FileSystemEntryType.Directory : FileSystemEntryType.File,
            isDirectory ? null : info.Length, info.CreationTimeUtc, info.LastWriteTimeUtc, info.LastAccessTimeUtc,
            mode is { } value ? Convert.ToString(value, 8) : attributes.ToString(), attributes.ToString(), mode, null, null));
    }

    static PrivilegedOperationResult SetUnixOwnership(string? path, string owner, string group, bool recursive, IReadOnlyList<string> roots)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var canonical = ValidatePath(path, roots);
        return FileOutput(Properties(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.SetUnixOwnership(canonical, owner, group, recursive)));
    }

    static PrivilegedOperationResult SetUnixPermissions(string? path, int? unixMode, bool recursive, IReadOnlyList<string> roots)
    {
        if (!OperatingSystem.IsLinux() || unixMode is null or < 0 or > 0xFFF)
            throw new ArgumentException("invalid Unix mode");
        var canonical = ValidatePath(path, roots);
        if (OperatingSystem.IsLinux())
            return FileOutput(Properties(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.SetUnixFileMode(canonical,
                (UnixFileMode)unixMode.Value, recursive)));
        if (!File.Exists(canonical) && !Directory.Exists(canonical)) throw new FileNotFoundException();
        File.SetUnixFileMode(canonical, (UnixFileMode)unixMode.Value);
        return GetProperties(canonical, roots);
    }

    static PrivilegedOperationResult GetStagingLength(string? path, IReadOnlyList<string> roots)
    {
        var canonical = ValidateStagingPath(path, roots);
        if (OperatingSystem.IsLinux())
            return FileOutput(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.StagingLength(canonical));
        return FileOutput(File.Exists(canonical) ? new FileInfo(canonical).Length : -1L);
    }

    static PrivilegedOperationResult DeleteStaging(string? path, IReadOnlyList<string> roots)
    {
        var canonical = ValidateStagingPath(path, roots);
        return FileOutput(OperatingSystem.IsLinux()
            ? RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.DeleteStagingFile(canonical)
            : ResumableUploadStaging.TryDeleteFile(canonical));
    }

    static PrivilegedOperationResult CreateStaging(string? path, IReadOnlyList<string> roots)
    {
        var canonical = ValidateStagingPath(path, roots);
        if (OperatingSystem.IsLinux())
        {
            RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.CreateStagingFile(canonical);
            return new PrivilegedOperationResult(true);
        }
        if (!Directory.Exists(Path.GetDirectoryName(canonical))) throw new DirectoryNotFoundException();
        using var created = new FileStream(canonical, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        return new PrivilegedOperationResult(true);
    }

    static PrivilegedOperationResult FileOutput<T>(T value)
        => new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(value)));

    static FileEntryDto FileEntry(string path)
    {
        var file = new FileInfo(path);
        return new FileEntryDto(path, file.Name,
            string.IsNullOrEmpty(file.Extension) ? null : file.Extension[1..].ToLowerInvariant(),
            file.Length, file.CreationTimeUtc, file.LastWriteTimeUtc, file.LastAccessTimeUtc,
            file.Attributes.HasFlag(FileAttributes.Hidden), file.Attributes.HasFlag(FileAttributes.System),
            "application/octet-stream");
    }

    static FileEntryDto FileEntry(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.LinuxPathMetadata metadata)
        => new(metadata.Path, metadata.Name,
            string.IsNullOrEmpty(Path.GetExtension(metadata.Name)) ? null : Path.GetExtension(metadata.Name)[1..].ToLowerInvariant(),
            checked((long)metadata.Size), metadata.CreatedUtc, metadata.ModifiedUtc, metadata.AccessedUtc,
            metadata.Attributes.HasFlag(FileAttributes.Hidden), metadata.Attributes.HasFlag(FileAttributes.System),
            "application/octet-stream");

    static RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.LinuxPathMetadata RequiredLinuxMetadata(string path)
        => RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.GetMetadata(path) ?? throw new FileNotFoundException();

    static FileSystemEntryDto SystemEntry(string path)
    {
        if (Directory.Exists(path))
        {
            var item = new DirectoryInfo(path);
            return new FileSystemEntryDto(path, item.Name, null, FileSystemEntryType.Directory,
                item.CreationTimeUtc, item.LastWriteTimeUtc, item.LastAccessTimeUtc,
                item.Attributes.HasFlag(FileAttributes.Hidden), item.Attributes.HasFlag(FileAttributes.System), "inode/directory");
        }
        var file = FileEntry(path);
        return new FileSystemEntryDto(file.Path, file.Name, file.Size, FileSystemEntryType.File,
            file.Created, file.Modified, file.Accessed, file.IsHidden, file.IsSystem, file.MimeType);
    }

    static FileSystemEntryDto SystemEntry(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.LinuxPathMetadata metadata)
        => new(metadata.Path, metadata.Name, metadata.IsDirectory ? null : checked((long)metadata.Size),
            metadata.IsDirectory ? FileSystemEntryType.Directory : FileSystemEntryType.File,
            metadata.CreatedUtc, metadata.ModifiedUtc, metadata.AccessedUtc,
            metadata.Attributes.HasFlag(FileAttributes.Hidden), metadata.Attributes.HasFlag(FileAttributes.System),
            metadata.IsDirectory ? "inode/directory" : "application/octet-stream");

    static FilePropertiesDto Properties(RelaxKonOS.PrivilegedHelper.LinuxUserFileOperations.LinuxPathMetadata metadata)
    {
        var info = SystemEntry(metadata);
        var mode = (int)metadata.UnixMode;
        return new FilePropertiesDto(info.Path, info.Name, info.Type, info.Size, info.Created, info.Modified, info.Accessed,
            Convert.ToString(mode, 8).PadLeft(4, '0'), metadata.Attributes.ToString(), mode, metadata.Owner, metadata.Group);
    }

}

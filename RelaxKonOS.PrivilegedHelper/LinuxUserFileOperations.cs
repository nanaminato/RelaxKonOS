using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.PrivilegedHelper;

/// <summary>
/// File copy/move primitives used only after the Helper permanently assumes the authenticated
/// user's UID/GID. Copies are staged beside the destination so incomplete content is never
/// committed under the final name. Cross-filesystem moves fall back to staged copy then delete.
/// </summary>
public static class LinuxUserFileOperations
{
    private const int CrossDeviceLink = 18;
    private const int OpenReadOnly = 0;
    private const int OpenWriteOnly = 1;
    private const int OpenReadWrite = 2;
    private const int OpenCreate = 0x40;
    private const int OpenExclusive = 0x80;
    private const int OpenDirectory = 0x10000;
    private const int OpenNoFollow = 0x20000;
    private const int OpenCloseOnExec = 0x80000;
    private const int OpenPathOnly = 0x200000;
    private const int RemoveDirectory = 0x200;
    private const int AtEmptyPath = 0x1000;
    private const int AtSymlinkNoFollow = 0x100;
    private const uint StatxBasicStats = 0x7ff;
    private const uint StatxBirthTime = 0x800;
    private const uint RenameNoReplace = 1;
    private const ushort FileTypeMask = 0xf000;
    private const ushort DirectoryType = 0x4000;
    private const ushort SymbolicLinkType = 0xa000;
    private const ushort PermissionMask = 0x0fff;
    private const string TransactionPrefix = ".relaxkonos-stage-v1-";
    private const string TransactionSuffix = ".tmp";
    private const string ManifestName = "manifest";
    private const string PendingManifestName = "manifest.pending";
    private const string StagedName = "staged";
    private const string BackupName = "backup";
    // The user-execution worker deliberately preserves ordinary POSIX symlink semantics.  The
    // root-owned file Helper has a different boundary: its configured roots are the capability
    // boundary, so every component below them must stay bound to the directory handles opened
    // from those roots.  The scope is AsyncLocal because a Helper request is one async flow and
    // must never leak its roots to another request.
    private static readonly AsyncLocal<AllowedRootScope?> AllowedRoots = new();

    /// <summary>
    /// Pins the configured root directories for privileged file work. Existing and subsequently
    /// opened child directories are resolved with <c>openat(O_NOFOLLOW)</c>; replacing a checked
    /// parent with a symlink therefore cannot redirect a root-owned operation outside its policy.
    /// </summary>
    public static IDisposable AnchorAllowedRoots(IReadOnlyList<string> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        var previous = AllowedRoots.Value;
        var scope = new AllowedRootScope(roots);
        AllowedRoots.Value = scope;
        return new AllowedRootRestore(previous, scope);
    }

    /// <summary>
    /// Atomically replaces a file after its full content has been written beside the destination.
    /// An interrupted write therefore never exposes a partially-written final file. Any abandoned
    /// transaction for the same destination is recovered before the new write starts.
    /// </summary>
    public static void WriteAllBytes(string destination, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        using var transaction = BeginTransaction(destination);
        try
        {
            File.WriteAllBytes(transaction.Staged, content);
            if (OperatingSystem.IsLinux() && File.Exists(transaction.AnchoredDestination)
                && !File.GetAttributes(transaction.AnchoredDestination).HasFlag(FileAttributes.ReparsePoint))
                File.SetUnixFileMode(transaction.Staged,
                    File.GetUnixFileMode(transaction.AnchoredDestination));
            Commit(transaction, overwrite: true);
        }
        finally
        {
            FinishTransaction(transaction);
        }
    }

    /// <summary>
    /// Creates the zero-length staging file for a resumable upload. A leftover file at the same path
    /// means the session id was reused or an index entry was lost, so refusing is safer than appending
    /// to bytes whose origin is unknown.
    /// </summary>
    public static bool CreateStagingFile(string path)
    {
        using var parent = OpenParentDirectory(path, out var name);
        if (TryStatAt(parent, name, out _)) throw new IOException("Destination already exists.");
        var descriptor = openat(Descriptor(parent), name,
            OpenWriteOnly | OpenCreate | OpenExclusive | OpenNoFollow | OpenCloseOnExec,
            Convert.ToUInt32("666", 8));
        if (descriptor < 0)
            throw NativeIoException("Could not create the user-execution staging file");
        using var handle = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
        return true;
    }

    /// <summary>
    /// Appends exactly <paramref name="content"/> at <paramref name="offset"/> in the staging file and
    /// returns the length the file now has. Bytes beyond the confirmed offset are discarded first, and
    /// any failure truncates back to it, so a caller that only trusts this return value can never
    /// resume from a partially written chunk.
    /// </summary>
    public static long AppendStaging(string path, long offset, long expectedBytes, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (offset < 0 || expectedBytes < 0 || content.Length != expectedBytes)
            throw new ArgumentException("The staging chunk does not match the declared offset arithmetic.", nameof(content));
        using var parent = OpenParentDirectory(path, out var name);
        if (!TryStatAt(parent, name, out var stat)) throw new FileNotFoundException();
        if (IsDirectory(stat) || IsSymbolicLink(stat))
            throw new IOException("A staging file must be a regular file.");
        var descriptor = openat(Descriptor(parent), name, OpenReadWrite | OpenNoFollow | OpenCloseOnExec);
        if (descriptor < 0)
            throw NativeIoException("Could not open the user-execution staging file");
        using var handle = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
        using var file = new FileStream(handle, FileAccess.ReadWrite, 81920, isAsync: false);
        if (file.Length > offset) file.SetLength(offset);
        if (file.Length != offset)
            throw new IOException("The staging file length does not match the confirmed offset.");
        long written;
        try
        {
            file.Position = offset;
            file.Write(content, 0, content.Length);
            file.Flush(flushToDisk: true);
            written = file.Length;
        }
        catch
        {
            try { file.SetLength(offset); }
            catch (IOException) { }
            throw;
        }
        return written;
    }

    /// <summary>Current length of the staging file, or -1 when it is absent or unreadable.</summary>
    public static long StagingLength(string path)
    {
        try
        {
            using var parent = OpenParentDirectory(path, out var name);
            if (!TryStatAt(parent, name, out var stat) || IsDirectory(stat) || IsSymbolicLink(stat))
                return -1;
            return checked((long)stat.Size);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException)
        {
            return -1;
        }
    }

    /// <summary>
    /// Removes the staging file. A missing file, a permission failure or a busy file is not an error:
    /// the session sweep retries, and cleanup must never fail the caller's already-final operation.
    /// </summary>
    public static bool DeleteStagingFile(string path)
    {
        try
        {
            using var parent = OpenParentDirectory(path, out var name);
            if (!TryStatAt(parent, name, out var stat)) return true;
            if ((stat.Mode & FileTypeMask) != 0x8000) return false;
            UnlinkAt(parent, name, removeDirectory: false);
            return true;
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Publishes the fully received staging file as its destination by renaming it inside the same
    /// directory, so the destination is either the old file or the new one and never a partial copy.
    /// </summary>
    public static LinuxPathMetadata CommitStagingFile(string path, string destination)
    {
        using var staging = OpenPathReference(path);
        if (IsDirectory(staging.Stat))
            throw new IOException("A staging file must be a regular file.");
        using var destinationParent = OpenParentDirectory(destination, out var destinationName);
        RenameAt(staging.ParentHandle, staging.Name, destinationParent, destinationName);
        return GetMetadata(destination) ?? throw new FileNotFoundException();
    }

    public static bool Copy(string source, string destination, bool overwrite)
    {
        source = NormalizePath(source);
        destination = NormalizePath(destination);
        if (SamePath(source, destination))
        {
            using var sameReference = OpenPathReference(source);
            return IsDirectory(sameReference.Stat);
        }
        using var sourceReference = OpenPathReference(source);
        var directory = IsDirectory(sourceReference.Stat);
        if (directory && ContainsPath(source, destination))
            throw new ArgumentException("A directory cannot be copied into its own descendant.");
        if (Exists(destination) && !overwrite) throw new IOException("Destination already exists.");
        var parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
            throw new DirectoryNotFoundException("Destination directory does not exist.");

        using var transaction = BeginTransaction(destination);
        try
        {
            CopyEntry(sourceReference.ParentHandle, sourceReference.Name, sourceReference.Stat,
                transaction.Staged);
            Commit(transaction, overwrite);
            return directory;
        }
        finally
        {
            FinishTransaction(transaction);
        }
    }

    /// <summary>
    /// Recovers transactions whose creating process is no longer alive. Directory enumeration
    /// invokes this after identity drop so a killed Helper does not permanently expose staging
    /// entries in Explorer. Live concurrent operations are left untouched.
    /// </summary>
    public static void RecoverAbandonedInDirectory(string directory)
        => RecoverAbandoned(directory, requiredDestination: null);

    private static void RecoverAbandoned(string directory, string? requiredDestination)
    {
        directory = NormalizePath(directory);
        SafeFileHandle parent;
        try { parent = OpenDirectoryHandle(directory); }
        catch (NativeFileIoException exception) when (exception.Errno == 2) { return; }
        using (parent)
            RecoverAbandoned(parent, directory, requiredDestination);
    }

    private static void RecoverAbandoned(SafeFileHandle parent, string reportedDirectory,
        string? requiredDestination)
    {
        foreach (var candidate in Directory.EnumerateDirectories(DescriptorPath(parent),
                     $"{TransactionPrefix}*{TransactionSuffix}",
                     SearchOption.TopDirectoryOnly))
        {
            var rootName = Path.GetFileName(candidate);
            if (!TryReadTransaction(parent, reportedDirectory, rootName, out var transaction))
            {
                RecoverIncompleteInitialization(parent, rootName);
                continue;
            }
            using (transaction)
            {
                if (IsCreatingProcessAlive(transaction)) continue;
                if (!FinishTransaction(transaction) && requiredDestination is not null
                    && SamePath(transaction.Destination, requiredDestination))
                    throw new IOException("An interrupted destination transaction could not be recovered.");
            }
        }
    }

    public static bool Move(string source, string destination, bool overwrite)
    {
        source = NormalizePath(source);
        destination = NormalizePath(destination);
        using var sourceReference = OpenPathReference(source);
        var sourceIsDirectory = IsDirectory(sourceReference.Stat);
        if (SamePath(source, destination)) return sourceIsDirectory;
        if (sourceIsDirectory && ContainsPath(source, destination))
            throw new ArgumentException("A directory cannot be moved into its own descendant.");
        using var destinationParent = OpenParentDirectory(destination, out var destinationName);
        var destinationExists = TryStatAt(destinationParent, destinationName, out _);
        if (destinationExists && !overwrite) throw new IOException("Destination already exists.");

        // Directory.Move cannot replace an existing tree. Stage first so the old destination
        // remains intact until the replacement is complete.
        if (sourceIsDirectory && destinationExists)
        {
            var copiedIdentity = CopyReferenced(sourceReference, destination, overwrite: true);
            try { DeleteReferencedIfUnchanged(sourceReference, copiedIdentity); }
            catch (UnauthorizedAccessException error)
            { throw new IOException("The destination was committed before the source deletion failed.", error); }
            return true;
        }

        try
        {
            if (overwrite) RenameAt(sourceReference.ParentHandle, sourceReference.Name, destinationParent, destinationName);
            else RenameAtNoReplace(sourceReference.ParentHandle, sourceReference.Name, destinationParent, destinationName);
            return sourceIsDirectory;
        }
        catch (NativeFileIoException exception) when (exception.Errno == CrossDeviceLink)
        {
            var copiedIdentity = CopyReferenced(sourceReference, destination, overwrite);
            try { DeleteReferencedIfUnchanged(sourceReference, copiedIdentity); }
            catch (UnauthorizedAccessException error)
            { throw new IOException("The destination was committed before the source deletion failed.", error); }
            return sourceIsDirectory;
        }
    }

    public static bool Delete(string path)
    {
        using var reference = OpenPathReference(path);
        // A recursive unlink can fail after it has removed some descendants. First atomically
        // move the entry into the same-parent transaction directory: from that rename onward the
        // delete is committed from the caller's point of view, while any interrupted cleanup is
        // hidden and recovered by the existing transaction sweeper.
        using var transaction = BeginTransaction(path);
        try
        {
            RenameAt(reference.ParentHandle, reference.Name, transaction.RootHandle, StagedName);
            return true;
        }
        finally
        {
            FinishTransaction(transaction);
        }
    }

    public static bool Rename(string path, string newName)
    {
        using var reference = OpenPathReference(path);
        if (TryStatAt(reference.ParentHandle, newName, out _))
            throw new IOException("Destination already exists.");
        RenameAtNoReplace(reference.ParentHandle, reference.Name, reference.ParentHandle, newName);
        return IsDirectory(reference.Stat);
    }

    public static LinuxPathMetadata? GetMetadata(string path)
    {
        path = NormalizePath(path);
        if (Path.GetPathRoot(path) == path)
        {
            using var root = OpenDirectoryHandle(path);
            return Metadata(path, StatHandle(root), reparsePoint: false);
        }

        using var parent = OpenParentDirectory(path, out var name);
        if (!TryStatAt(parent, name, out var linkStat)) return null;
        var reparsePoint = IsSymbolicLink(linkStat);
        if (AllowedRoots.Value is not null && reparsePoint)
            return Metadata(path, linkStat, reparsePoint: true);
        if (!TryStatAtFollowing(parent, name, out var targetStat)) return null;
        return Metadata(path, targetStat, reparsePoint);
    }

    public static FileStream OpenRead(string path)
    {
        using var parent = OpenParentDirectory(path, out var name);
        var handle = AllowedRoots.Value is null
            ? OpenFileHandleAtFollowing(parent, name)
            : OpenFileWithinRoot(parent, name);
        try { return new FileStream(handle, FileAccess.Read, 64 * 1024, isAsync: false); }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public static bool CreateDirectory(string path)
    {
        path = NormalizePath(path);
        if (AllowedRoots.Value is { } scopedRoots)
            return scopedRoots.CreateDirectory(path);
        var root = Path.GetPathRoot(path)
            ?? throw new ArgumentException("An absolute path is required.", nameof(path));
        using var rootHandle = OpenDirectoryHandle(root);
        if (root == path) return true;

        SafeFileHandle current = rootHandle;
        var ownsCurrent = false;
        var created = false;
        try
        {
            foreach (var component in path[root.Length..].Split(Path.DirectorySeparatorChar,
                         StringSplitOptions.RemoveEmptyEntries))
            {
                SafeFileHandle next;
                if (!TryOpenDirectoryHandleAt(current, component, noFollow: false, out next))
                {
                    if (mkdirat(Descriptor(current), component, Convert.ToUInt32("777", 8)) != 0)
                    {
                        var error = Marshal.GetLastPInvokeError();
                        if (error != 17)
                            // mkdirat reports EACCES/EPERM as native errno values.  Preserve the
                            // permission classification so the Server can distinguish a safe
                            // administrator fallback from an ordinary I/O conflict.
                            throw NativeException("Could not create a user-execution directory", error);
                        next = OpenDirectoryHandleAtFollowing(current, component);
                    }
                    else
                    {
                        created = true;
                        next = OpenDirectoryHandleAt(current, component);
                    }
                }
                if (ownsCurrent) current.Dispose();
                current = next;
                ownsCurrent = true;
            }
            return true;
        }
        catch (UnauthorizedAccessException error) when (created)
        { throw new IOException("Directory creation stopped after a parent was created.", error); }
        finally
        {
            if (ownsCurrent) current.Dispose();
        }
    }

    public static LinuxPathMetadata SetUnixFileMode(string path, UnixFileMode mode, bool recursive)
    {
        path = NormalizePath(path);
        if (Path.GetPathRoot(path) == path)
        {
            using var root = OpenDirectoryHandle(path);
            if (recursive) ChangeDescendantModes(root, mode);
            ChangeMode(DescriptorPath(root), mode);
            return Metadata(path, StatHandle(root), reparsePoint: false);
        }
        using var parent = OpenParentDirectory(path, out var name);
        var reparsePoint = IsSymbolicLink(StatAt(parent, name));
        if (reparsePoint && (recursive || AllowedRoots.Value is not null))
            throw new UnauthorizedAccessException("Symbolic links cannot have their permissions changed.");
        using var handle = AllowedRoots.Value is null && !recursive
            ? OpenPathHandleAtFollowing(parent, name)
            : OpenPathWithinRoot(parent, name);
        switch (recursive)
        {
            case true when IsSymbolicLink(StatHandle(handle)):
                throw new UnauthorizedAccessException("A symbolic link cannot be changed recursively.");
            case true when IsDirectory(StatHandle(handle)):
            {
                using var directory = OpenDirectoryHandleUnrestricted(DescriptorPath(handle));
                ChangeDescendantModes(directory, mode);
                break;
            }
        }

        ChangeMode(DescriptorPath(handle), mode);
        return Metadata(path, StatHandle(handle), reparsePoint);
    }

    public static LinuxPathMetadata SetUnixOwnership(string path, string owner, string group, bool recursive)
    {
        var uid = LinuxFileOwnership.Resolve(owner, group: false);
        var gid = LinuxFileOwnership.Resolve(group, group: true);
        path = NormalizePath(path);
        if (Path.GetPathRoot(path) == path)
            throw new UnauthorizedAccessException("Ownership of the filesystem root cannot be changed.");
        using var parent = OpenParentDirectory(path, out var name);
        using var handle = OpenPathWithinRoot(parent, name);
        if (IsSymbolicLink(StatHandle(handle)))
            throw new UnauthorizedAccessException("Symbolic link ownership cannot be changed.");
        void Apply(SafeFileHandle entry)
        {
            var metadata = StatHandle(entry);
            if (recursive && IsDirectory(metadata))
            {
                using var directory = OpenDirectoryHandleUnrestricted(DescriptorPath(entry));
                foreach (var childPath in Directory.EnumerateFileSystemEntries(DescriptorPath(directory)))
                {
                    var childName = Path.GetFileName(childPath);
                    if (IsSymbolicLink(StatAt(directory, childName))) continue;
                    using var child = OpenPathWithinRoot(directory, childName);
                    var childMetadata = StatHandle(child);
                    if (IsSymbolicLink(childMetadata)) continue;
                    if (childMetadata.DeviceMajor != metadata.DeviceMajor || childMetadata.DeviceMinor != metadata.DeviceMinor)
                        throw new UnauthorizedAccessException("Recursive ownership cannot cross filesystems.");
                    Apply(child);
                }
            }
            if (chown(DescriptorPath(entry), uid, gid) != 0)
                throw NativeIoException("Could not change file ownership");
        }
        Apply(handle);
        return Metadata(path, StatHandle(handle), reparsePoint: false);
    }

    private static void ChangeDescendantModes(SafeFileHandle directory, UnixFileMode mode)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(DescriptorPath(directory)))
        {
            var name = Path.GetFileName(entry);
            var stat = StatAt(directory, name);
            if (IsSymbolicLink(stat)) continue;
            if (IsDirectory(stat))
            {
                using var child = OpenDirectoryHandleAt(directory, name);
                ChangeDescendantModes(child, mode);
                ChangeMode(DescriptorPath(child), mode);
            }
            else
            {
                using var child = OpenPathWithinRoot(directory, name);
                if (IsSymbolicLink(StatHandle(child))) continue;
                ChangeMode(DescriptorPath(child), mode);
            }
        }
    }

    internal static T WithAnchoredDirectory<T>(string path, Func<string, T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (AllowedRoots.Value is { } scopedRoots)
        {
            using var scopedHandle = scopedRoots.OpenDirectory(path);
            return action(DescriptorPath(scopedHandle));
        }
        using var handle = OpenDirectoryHandle(NormalizePath(path));
        return action(DescriptorPath(handle));
    }

    private static void Commit(Transaction transaction, bool overwrite)
    {
        if (!Exists(transaction.AnchoredDestination))
        {
            RenameAt(transaction.RootHandle, StagedName, transaction.ParentHandle,
                transaction.DestinationName);
            return;
        }
        if (!overwrite) throw new IOException("Destination already exists.");

        RenameAt(transaction.ParentHandle, transaction.DestinationName, transaction.RootHandle,
            BackupName);
        try
        {
            RenameAt(transaction.RootHandle, StagedName, transaction.ParentHandle,
                transaction.DestinationName);
        }
        catch
        {
            try
            {
                if (!Exists(transaction.AnchoredDestination) && Exists(transaction.Backup))
                    RenameAt(transaction.RootHandle, BackupName, transaction.ParentHandle,
                        transaction.DestinationName);
            }
            catch { }
            throw;
        }
        try { DeleteIfPresent(transaction.Backup); }
        catch
        {
            // Cleanup is part of the commit. If the old tree cannot be removed, restore it so a
            // reported failure never leaves the caller observing the new destination anyway.
            try
            {
                if (Exists(transaction.AnchoredDestination))
                    RenameAt(transaction.ParentHandle, transaction.DestinationName,
                        transaction.RootHandle, StagedName);
                if (Exists(transaction.Backup))
                    RenameAt(transaction.RootHandle, BackupName, transaction.ParentHandle,
                        transaction.DestinationName);
            }
            catch { }
            throw;
        }
    }

    private static Transaction BeginTransaction(string destination)
    {
        destination = NormalizePath(destination);
        var parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrWhiteSpace(parent))
            throw new DirectoryNotFoundException("Destination directory does not exist.");

        var parentHandle = OpenDirectoryHandle(parent);
        // Recovery of this exact destination is fail-closed. Starting a replacement while its old
        // backup cannot be restored could otherwise turn a recoverable interruption into data loss.
        try { RecoverAbandoned(parentHandle, parent, destination); }
        catch
        {
            parentHandle.Dispose();
            throw;
        }
        using var process = Process.GetCurrentProcess();
        var processStartUtcTicks = process.StartTime.ToUniversalTime().Ticks;
        var rootName = $"{TransactionPrefix}{Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}-"
            + $"{processStartUtcTicks.ToString(CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}{TransactionSuffix}";
        if (mkdirat(Descriptor(parentHandle), rootName, Convert.ToUInt32("700", 8)) != 0)
        {
            var exception = NativeIoException("Could not create the user-execution transaction directory");
            parentHandle.Dispose();
            throw exception;
        }
        SafeFileHandle? rootHandle = null;
        try
        {
            rootHandle = OpenDirectoryHandleAt(parentHandle, rootName);
        }
        catch
        {
            TryRemoveDirectoryAt(parentHandle, rootName);
            parentHandle.Dispose();
            throw;
        }
        var transaction = new Transaction(rootName, destination, Environment.ProcessId,
            processStartUtcTicks, parentHandle, rootHandle);
        try
        {
            // The manifest is intentionally small and contains no file content or credentials.
            // Flush it before staging begins so a later Helper can identify an interrupted owner.
            var pendingManifest = transaction.PendingManifest;
            using (var manifest = new FileStream(pendingManifest, FileMode.CreateNew, FileAccess.Write,
                       FileShare.None, 4096, FileOptions.WriteThrough))
            {
                using (var writer = new StreamWriter(manifest, new System.Text.UTF8Encoding(false), 4096,
                           leaveOpen: true))
                {
                    writer.WriteLine("2");
                    writer.WriteLine(transaction.ProcessId.ToString(CultureInfo.InvariantCulture));
                    writer.WriteLine(transaction.ProcessStartUtcTicks.ToString(CultureInfo.InvariantCulture));
                    writer.WriteLine(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(
                        transaction.DestinationName)));
                    writer.Flush();
                }
                manifest.Flush(flushToDisk: true);
            }
            RenameAt(transaction.RootHandle, PendingManifestName, transaction.RootHandle,
                ManifestName);
            return transaction;
        }
        catch
        {
            FinishTransaction(transaction);
            transaction.Dispose();
            throw;
        }
    }

    private static bool TryReadTransaction(SafeFileHandle anchoredParent, string reportedDirectory,
        string rootName, out Transaction transaction)
    {
        transaction = null!;
        SafeFileHandle? parentHandle = null;
        SafeFileHandle? rootHandle = null;
        try
        {
            var anchoredRoot = Path.Combine(DescriptorPath(anchoredParent), rootName);
            var attributes = File.GetAttributes(anchoredRoot);
            if (!attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint))
                return false;
            parentHandle = DuplicateHandle(anchoredParent);
            rootHandle = OpenDirectoryHandleAt(parentHandle, rootName);
            var manifestPath = Path.Combine(DescriptorPath(rootHandle), ManifestName);
            if (new FileInfo(manifestPath).Length > 4096) return false;
            var lines = File.ReadAllLines(manifestPath);
            if (lines.Length != 4 || lines[0] != "2"
                || !int.TryParse(lines[1], NumberStyles.None, CultureInfo.InvariantCulture, out var processId)
                || processId <= 0
                || !long.TryParse(lines[2], NumberStyles.None, CultureInfo.InvariantCulture, out var processStartUtcTicks)
                || processStartUtcTicks <= 0)
                return false;
            if (!TryReadOwnerFromTransactionName(rootName, out var namedProcessId,
                    out var namedProcessStartUtcTicks)
                || namedProcessId != processId || namedProcessStartUtcTicks != processStartUtcTicks)
                return false;
            var destinationName = System.Text.Encoding.UTF8.GetString(
                Convert.FromBase64String(lines[3]));
            if (string.IsNullOrEmpty(destinationName)
                || destinationName is "." or ".."
                || destinationName != Path.GetFileName(destinationName)) return false;
            var destination = Path.Combine(reportedDirectory, destinationName);
            transaction = new Transaction(rootName, destination, processId, processStartUtcTicks,
                parentHandle, rootHandle);
            parentHandle = null;
            rootHandle = null;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or FormatException or ArgumentException)
        {
            return false;
        }
        finally
        {
            rootHandle?.Dispose();
            parentHandle?.Dispose();
        }
    }

    private static bool IsCreatingProcessAlive(Transaction transaction)
        => IsCreatingProcessAlive(transaction.ProcessId, transaction.ProcessStartUtcTicks);

    private static bool IsCreatingProcessAlive(int processId, long processStartUtcTicks)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == processStartUtcTicks;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
            or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return false;
        }
    }

    private static void RecoverIncompleteInitialization(SafeFileHandle parentHandle,
        string rootName)
    {
        SafeFileHandle? rootHandle = null;
        try
        {
            var root = Path.Combine(DescriptorPath(parentHandle), rootName);
            var attributes = File.GetAttributes(root);
            if (!attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint)
                || !TryReadOwnerFromTransactionName(root, out var processId, out var processStartUtcTicks)
                || IsCreatingProcessAlive(processId, processStartUtcTicks))
                return;
            rootHandle = OpenDirectoryHandleAt(parentHandle, rootName);
            var anchoredRoot = DescriptorPath(rootHandle);
            var entries = Directory.EnumerateFileSystemEntries(anchoredRoot).ToArray();
            if (entries.Any(entry => Path.GetFileName(entry) is not (ManifestName or PendingManifestName)
                || (File.GetAttributes(entry) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0))
                return;
            foreach (var entry in entries) File.Delete(entry);
            RemoveDirectoryAt(parentHandle, rootName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or System.ComponentModel.Win32Exception)
        {
            // An invalid or inaccessible lookalike is not trusted as an application transaction.
        }
        finally
        {
            rootHandle?.Dispose();
        }
    }

    private static bool TryReadOwnerFromTransactionName(string root, out int processId,
        out long processStartUtcTicks)
    {
        processId = 0;
        processStartUtcTicks = 0;
        var name = Path.GetFileName(root);
        if (!name.StartsWith(TransactionPrefix, StringComparison.Ordinal)
            || !name.EndsWith(TransactionSuffix, StringComparison.Ordinal))
            return false;
        var value = name[TransactionPrefix.Length..^TransactionSuffix.Length];
        var parts = value.Split('-', StringSplitOptions.None);
        return parts.Length == 3
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out processId)
            && processId > 0
            && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture,
                out processStartUtcTicks)
            && processStartUtcTicks > 0
            && Guid.TryParseExact(parts[2], "N", out _);
    }

    private static bool FinishTransaction(Transaction transaction)
    {
        try
        {
            if (Exists(transaction.Backup))
            {
                if (Exists(transaction.AnchoredDestination)) DeleteIfPresent(transaction.Backup);
                else RenameAt(transaction.RootHandle, BackupName, transaction.ParentHandle,
                    transaction.DestinationName);
            }
            DeleteIfPresent(transaction.Staged);
            if (File.Exists(transaction.Manifest)) File.Delete(transaction.Manifest);
            if (File.Exists(transaction.PendingManifest)) File.Delete(transaction.PendingManifest);
            if (Directory.Exists(transaction.AnchoredRootAtParent))
                RemoveDirectoryAt(transaction.ParentHandle, transaction.RootName);
            return true;
        }
        catch
        {
            // Leave a valid transaction behind. A later operation or directory listing under the
            // same user identity will retry recovery without ever exposing an incomplete target.
            return false;
        }
    }

    private static NodeIdentity CopyReferenced(PathReference source, string destination,
        bool overwrite)
    {
        using var transaction = BeginTransaction(destination);
        try
        {
            var identity = CopyEntry(source.ParentHandle, source.Name, source.Stat,
                transaction.Staged);
            Commit(transaction, overwrite);
            return identity;
        }
        finally
        {
            FinishTransaction(transaction);
        }
    }

    private static NodeIdentity CopyEntry(SafeFileHandle sourceParent, string sourceName,
        StatxBuffer sourceStat, string destination)
    {
        if (IsDirectory(sourceStat))
        {
            using var source = OpenDirectoryHandleAt(sourceParent, sourceName);
            var openedStat = StatHandle(source);
            Directory.CreateDirectory(destination);
            foreach (var entry in Directory.EnumerateFileSystemEntries(DescriptorPath(source)))
            {
                var name = Path.GetFileName(entry);
                var stat = StatAt(source, name);
                CopyEntry(source, name, stat, Path.Combine(destination, name));
            }
            return Identity(openedStat);
        }

        if (IsSymbolicLink(sourceStat))
        {
            var target = ReadLinkAt(sourceParent, sourceName);
            File.CreateSymbolicLink(destination, target);
            return Identity(sourceStat);
        }

        using var sourceFile = OpenFileHandleAt(sourceParent, sourceName);
        var openedFileStat = StatHandle(sourceFile);
        using (var input = new FileStream(sourceFile, FileAccess.Read))
        using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write,
                   FileShare.None, 64 * 1024, FileOptions.SequentialScan))
            input.CopyTo(output);
        ChangeMode(destination, (UnixFileMode)(openedFileStat.Mode & PermissionMask));
        return Identity(openedFileStat);
    }

    private static void DeleteReferencedIfUnchanged(PathReference source,
        NodeIdentity copiedIdentity)
    {
        if (!TryStatAt(source.ParentHandle, source.Name, out var current)
            || Identity(current) != copiedIdentity)
            throw new IOException("Source changed while the move was in progress.");
        var changed = false;
        DeleteEntryAt(source.ParentHandle, source.Name, current, ref changed);
    }

    private static void DeleteEntryAt(SafeFileHandle parent, string name, StatxBuffer stat, ref bool changed)
    {
        if (!IsDirectory(stat))
        {
            UnlinkAt(parent, name, removeDirectory: false);
            changed = true;
            return;
        }

        using var directory = OpenDirectoryHandleAt(parent, name);
        foreach (var entry in Directory.EnumerateFileSystemEntries(DescriptorPath(directory)))
        {
            var childName = Path.GetFileName(entry);
            DeleteEntryAt(directory, childName, StatAt(directory, childName), ref changed);
        }
        UnlinkAt(parent, name, removeDirectory: true);
        changed = true;
    }

    private static void DeleteIfPresent(string path)
    {
        if (!Exists(path)) return;
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.Directory) && !attributes.HasFlag(FileAttributes.ReparsePoint))
            Directory.Delete(path, recursive: true);
        else
            File.Delete(path);
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }
    private static string NormalizePath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        return Path.GetPathRoot(fullPath) == fullPath
            ? fullPath
            : Path.TrimEndingDirectorySeparator(fullPath);
    }
    private static bool SamePath(string left, string right) => string.Equals(
        NormalizePath(left), NormalizePath(right), StringComparison.Ordinal);
    private static bool ContainsPath(string parent, string child)
    {
        var normalizedParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        var normalizedChild = Path.TrimEndingDirectorySeparator(Path.GetFullPath(child));
        return normalizedChild.StartsWith(normalizedParent + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static SafeFileHandle OpenDirectoryHandle(string path)
    {
        if (AllowedRoots.Value is { } scopedRoots)
            return scopedRoots.OpenDirectory(path);
        return OpenDirectoryHandleUnrestricted(path);
    }

    private static SafeFileHandle OpenDirectoryHandleUnrestricted(string path)
    {
        var descriptor = open(path, OpenReadOnly | OpenDirectory | OpenCloseOnExec);
        return descriptor < 0
            ? throw NativeIoException("Could not open the user-execution parent directory")
            : new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
    }

    private static SafeFileHandle DuplicateHandle(SafeFileHandle handle)
    {
        var descriptor = dup(Descriptor(handle));
        return descriptor < 0
            ? throw NativeIoException("Could not duplicate a user-execution directory handle")
            : new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
    }

    private static SafeFileHandle OpenDirectoryHandleAt(SafeFileHandle parent, string name)
    {
        var descriptor = openat(Descriptor(parent), name,
            OpenReadOnly | OpenDirectory | OpenNoFollow | OpenCloseOnExec);
        return descriptor < 0
            ? throw NativeIoException("Could not open the user-execution transaction directory")
            : new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
    }

    private static SafeFileHandle OpenDirectoryHandleAtFollowing(SafeFileHandle parent, string name)
    {
        if (TryOpenDirectoryHandleAt(parent, name, noFollow: false, out var handle)) return handle;
        throw NativeIoException("Could not open a user-execution directory");
    }

    private static bool TryOpenDirectoryHandleAt(SafeFileHandle parent, string name, bool noFollow,
        out SafeFileHandle handle)
    {
        var flags = OpenReadOnly | OpenDirectory | OpenCloseOnExec;
        if (noFollow) flags |= OpenNoFollow;
        var descriptor = openat(Descriptor(parent), name, flags);
        if (descriptor >= 0)
        {
            handle = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
            return true;
        }
        var error = Marshal.GetLastPInvokeError();
        handle = null!;
        if (error == 2) return false;
        // Do not collapse EACCES/EPERM into IOException here.  This is a normal path for a
        // host administrator entering a protected directory, and it must reach the routing
        // boundary as AccessDenied rather than being mistaken for a conflict.
        throw NativeException("Could not open a user-execution directory", error);
    }

    private static SafeFileHandle OpenFileHandleAt(SafeFileHandle parent, string name)
    {
        var descriptor = openat(Descriptor(parent), name,
            OpenReadOnly | OpenNoFollow | OpenCloseOnExec);
        return descriptor < 0
            ? throw NativeIoException("Could not open the user-execution source file")
            : new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
    }

    private static SafeFileHandle OpenFileHandleAtFollowing(SafeFileHandle parent, string name)
    {
        var descriptor = openat(Descriptor(parent), name, OpenReadOnly | OpenCloseOnExec);
        return descriptor < 0
            ? throw NativeIoException("Could not open the user-execution file")
            : new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
    }

    private static SafeFileHandle OpenFileWithinRoot(SafeFileHandle parent, string name)
    {
        var descriptor = openat(Descriptor(parent), name, OpenReadOnly | OpenNoFollow | OpenCloseOnExec);
        if (descriptor >= 0) return new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
        var error = Marshal.GetLastPInvokeError();
        if (error is 20 or 40) throw new UnauthorizedAccessException("A symbolic link cannot be read through a privileged file root.");
        throw NativeException("Could not open a privileged file", error);
    }

    private static SafeFileHandle OpenPathHandleAtFollowing(SafeFileHandle parent, string name)
    {
        var descriptor = openat(Descriptor(parent), name, OpenPathOnly | OpenCloseOnExec);
        return descriptor < 0
            ? throw NativeIoException("Could not open the user-execution path")
            : new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
    }

    private static SafeFileHandle OpenPathWithinRoot(SafeFileHandle parent, string name)
    {
        var descriptor = openat(Descriptor(parent), name, OpenPathOnly | OpenNoFollow | OpenCloseOnExec);
        if (descriptor >= 0) return new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
        var error = Marshal.GetLastPInvokeError();
        if (error is 20 or 40) throw new UnauthorizedAccessException("A symbolic link cannot be changed through a privileged file root.");
        throw NativeException("Could not open a privileged path", error);
    }

    private static SafeFileHandle OpenParentDirectory(string path, out string name)
    {
        path = NormalizePath(path);
        if (AllowedRoots.Value is { } scopedRoots)
            return scopedRoots.OpenParent(path, out name);
        var parent = Path.GetDirectoryName(path);
        name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(name))
            throw new ArgumentException("A filesystem root cannot be used for this operation.", nameof(path));
        return OpenDirectoryHandle(parent);
    }

    private static PathReference OpenPathReference(string path)
    {
        var handle = OpenParentDirectory(path, out var name);
        try
        {
            var stat = StatAt(handle, name);
            if (AllowedRoots.Value is not null && IsSymbolicLink(stat))
                throw new UnauthorizedAccessException("A symbolic link cannot be used through a privileged file root.");
            return new PathReference(handle, name, stat);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static void RenameAt(SafeFileHandle oldDirectory, string oldName,
        SafeFileHandle newDirectory, string newName)
    {
        if (renameat(Descriptor(oldDirectory), oldName, Descriptor(newDirectory), newName) != 0)
            throw NativeIoException("Could not atomically rename a user-execution path");
    }

    private static void RenameAtNoReplace(SafeFileHandle oldDirectory, string oldName,
        SafeFileHandle newDirectory, string newName)
    {
        if (renameat2(Descriptor(oldDirectory), oldName, Descriptor(newDirectory), newName,
                RenameNoReplace) != 0)
            throw NativeIoException("Could not atomically rename a user-execution path");
    }

    private static void UnlinkAt(SafeFileHandle parent, string name, bool removeDirectory)
    {
        if (unlinkat(Descriptor(parent), name, removeDirectory ? RemoveDirectory : 0) != 0)
            throw NativeIoException("Could not delete a user-execution path");
    }

    private static void RemoveDirectoryAt(SafeFileHandle parent, string name)
    {
        if (unlinkat(Descriptor(parent), name, RemoveDirectory) != 0)
            throw NativeIoException("Could not remove the user-execution transaction directory");
    }

    private static void TryRemoveDirectoryAt(SafeFileHandle parent, string name)
    {
        try { RemoveDirectoryAt(parent, name); }
        catch { }
    }

    private static int Descriptor(SafeFileHandle handle) => handle.DangerousGetHandle().ToInt32();
    private static string DescriptorPath(SafeFileHandle handle) => $"/proc/self/fd/{Descriptor(handle)}";
    private static StatxBuffer StatAt(SafeFileHandle parent, string name)
        => TryStatAt(parent, name, out var stat)
            ? stat
            : throw NativeIoException("Could not inspect a user-execution path");

    private static bool TryStatAt(SafeFileHandle parent, string name, out StatxBuffer stat)
    {
        if (statx(Descriptor(parent), name, AtSymlinkNoFollow,
                StatxBasicStats | StatxBirthTime, out stat) == 0)
            return true;
        var error = Marshal.GetLastPInvokeError();
        if (error is 2 or 20) return false;
        throw NativeException("Could not inspect a user-execution path", error);
    }

    private static bool TryStatAtFollowing(SafeFileHandle parent, string name,
        out StatxBuffer stat)
    {
        if (statx(Descriptor(parent), name, 0, StatxBasicStats | StatxBirthTime, out stat) == 0)
            return true;
        var error = Marshal.GetLastPInvokeError();
        if (error is 2 or 20 or 40) return false;
        throw NativeException("Could not inspect a user-execution path", error);
    }

    private static StatxBuffer StatHandle(SafeFileHandle handle)
    {
        if (statx(Descriptor(handle), string.Empty, AtEmptyPath,
                StatxBasicStats | StatxBirthTime, out var stat) != 0)
            throw NativeIoException("Could not inspect an opened user-execution path");
        return stat;
    }

    private static bool IsDirectory(StatxBuffer stat)
        => (stat.Mode & FileTypeMask) == DirectoryType;
    private static bool IsSymbolicLink(StatxBuffer stat)
        => (stat.Mode & FileTypeMask) == SymbolicLinkType;
    private static NodeIdentity Identity(StatxBuffer stat)
        => new(stat.DeviceMajor, stat.DeviceMinor, stat.Inode);

    private static LinuxPathMetadata Metadata(string path, StatxBuffer stat,
        bool reparsePoint)
    {
        var attributes = IsDirectory(stat) ? FileAttributes.Directory : 0;
        if (reparsePoint) attributes |= FileAttributes.ReparsePoint;
        if ((stat.Mode & FileTypeMask) is not (0x4000 or 0x8000 or 0xa000)) attributes |= FileAttributes.Device;
        if (Path.GetFileName(path).StartsWith(".", StringComparison.Ordinal))
            attributes |= FileAttributes.Hidden;
        if (attributes == 0) attributes = FileAttributes.Normal;
        var created = (stat.Mask & StatxBirthTime) != 0
            ? ToDateTimeUtc(stat.BirthTime)
            : ToDateTimeUtc(stat.ChangeTime);
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        if (string.IsNullOrEmpty(name)) name = path;
        return new LinuxPathMetadata(path, name,
            IsDirectory(stat), stat.Size, created, ToDateTimeUtc(stat.ModificationTime),
            ToDateTimeUtc(stat.AccessTime), attributes,
            (UnixFileMode)(stat.Mode & PermissionMask), stat.Owner, stat.Group);
    }

    private static DateTime ToDateTimeUtc(StatxTimestamp timestamp)
        => DateTimeOffset.FromUnixTimeSeconds(timestamp.Seconds).UtcDateTime
            .AddTicks(timestamp.Nanoseconds / 100);

    private static string ReadLinkAt(SafeFileHandle parent, string name)
    {
        var buffer = new byte[4096];
        var length = readlinkat(Descriptor(parent), name, buffer, (nuint)buffer.Length);
        if (length < 0) throw NativeIoException("Could not read a user-execution symbolic link");
        if (length == buffer.Length) throw new IOException("Symbolic link target is too long.");
        return System.Text.Encoding.UTF8.GetString(buffer, 0, checked((int)length));
    }

    private static void ChangeMode(string path, UnixFileMode mode)
    {
        if (chmod(path, (uint)mode) != 0)
            throw NativeIoException("Could not change user-execution path permissions");
    }

    private static Exception NativeIoException(string message)
        => NativeException(message, Marshal.GetLastPInvokeError());

    private static Exception NativeException(string message, int errno)
        => errno is 1 or 13 ? new UnauthorizedAccessException(message)
            : new NativeFileIoException(message, errno);

    private sealed class NativeFileIoException(string message, int errno)
        : IOException($"{message} (errno {errno}).")
    {
        public int Errno { get; } = errno;
    }

    private sealed class AllowedRootRestore(AllowedRootScope? previous, AllowedRootScope scope) : IDisposable
    {
        public void Dispose()
        {
            if (AllowedRoots.Value == scope) AllowedRoots.Value = previous;
            scope.Dispose();
        }
    }

    /// <summary>Per-request capability roots held open for the lifetime of a privileged operation.</summary>
    private sealed class AllowedRootScope : IDisposable
    {
        private readonly Root[] _roots;

        public AllowedRootScope(IReadOnlyList<string> configuredRoots)
        {
            var paths = configuredRoots
                .Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
                .Select(NormalizePath)
                .Distinct(StringComparer.Ordinal)
                .OrderByDescending(path => path.Length)
                .ToArray();
            if (paths.Length == 0) throw new UnauthorizedAccessException("No privileged file root is configured.");
            var opened = new List<Root>(paths.Length);
            try
            {
                foreach (var path in paths) opened.Add(new Root(path, OpenAbsoluteDirectoryNoFollow(path)));
                _roots = opened.ToArray();
            }
            catch
            {
                foreach (var root in opened) root.Handle.Dispose();
                throw;
            }
        }

        public SafeFileHandle OpenParent(string path, out string name)
        {
            var (root, components) = Split(path);
            if (components.Length == 0)
                throw new UnauthorizedAccessException("The configured file root itself is not mutable.");
            name = components[^1];
            var current = DuplicateHandle(root.Handle);
            try
            {
                for (var index = 0; index < components.Length - 1; index++)
                {
                    var next = OpenDirectoryWithinRoot(current, components[index]);
                    current.Dispose();
                    current = next;
                }
                return current;
            }
            catch
            {
                current.Dispose();
                throw;
            }
        }

        public SafeFileHandle OpenDirectory(string path)
        {
            var (root, components) = Split(path);
            var current = DuplicateHandle(root.Handle);
            try
            {
                foreach (var component in components)
                {
                    var next = OpenDirectoryWithinRoot(current, component);
                    current.Dispose();
                    current = next;
                }
                return current;
            }
            catch
            {
                current.Dispose();
                throw;
            }
        }

        public bool CreateDirectory(string path)
        {
            var (root, components) = Split(path);
            if (components.Length == 0) return true;
            var current = DuplicateHandle(root.Handle);
            var created = false;
            try
            {
                foreach (var component in components)
                {
                    SafeFileHandle next;
                    if (!TryOpenDirectoryWithinRoot(current, component, out next))
                    {
                        if (mkdirat(Descriptor(current), component, Convert.ToUInt32("777", 8)) != 0)
                        {
                            var error = Marshal.GetLastPInvokeError();
                            if (error != 17)
                                throw NativeException("Could not create a privileged directory", error);
                            next = OpenDirectoryWithinRoot(current, component);
                        }
                        else
                        {
                            created = true;
                            next = OpenDirectoryWithinRoot(current, component);
                        }
                    }
                    current.Dispose();
                    current = next;
                }
                return true;
            }
            catch (UnauthorizedAccessException error) when (created)
            {
                throw new IOException("Directory creation stopped after a parent was created.", error);
            }
            finally { current.Dispose(); }
        }

        private (Root Root, string[] Components) Split(string path)
        {
            path = NormalizePath(path);
            var root = _roots.FirstOrDefault(candidate => IsWithinRoot(path, candidate.Path));
            if (root is null) throw new UnauthorizedAccessException("Path is outside the configured privileged roots.");
            var relative = Path.GetRelativePath(root.Path, path);
            if (relative == ".") return (root, []);
            if (relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || relative == "..") throw new UnauthorizedAccessException("Path is outside the configured privileged root.");
            return (root, relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries));
        }

        public void Dispose()
        {
            foreach (var root in _roots) root.Handle.Dispose();
        }

        private static bool IsWithinRoot(string path, string root)
            => path == root || path.StartsWith(root == Path.DirectorySeparatorChar.ToString()
                ? root : root + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private sealed class Root(string path, SafeFileHandle handle)
    {
        public string Path { get; } = path;
        public SafeFileHandle Handle { get; } = handle;
    }

    private static SafeFileHandle OpenAbsoluteDirectoryNoFollow(string path)
    {
        path = NormalizePath(path);
        var filesystemRoot = Path.GetPathRoot(path)
            ?? throw new ArgumentException("An absolute path is required.", nameof(path));
        var current = OpenDirectoryHandleUnrestricted(filesystemRoot);
        try
        {
            foreach (var component in path[filesystemRoot.Length..].Split(Path.DirectorySeparatorChar,
                         StringSplitOptions.RemoveEmptyEntries))
            {
                var next = OpenDirectoryWithinRoot(current, component);
                current.Dispose();
                current = next;
            }
            return current;
        }
        catch
        {
            current.Dispose();
            throw;
        }
    }

    private static SafeFileHandle OpenDirectoryWithinRoot(SafeFileHandle parent, string name)
    {
        var descriptor = openat(Descriptor(parent), name,
            OpenReadOnly | OpenDirectory | OpenNoFollow | OpenCloseOnExec);
        if (descriptor >= 0) return new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
        var error = Marshal.GetLastPInvokeError();
        // O_NOFOLLOW commonly surfaces a swapped symlink as ELOOP, while O_DIRECTORY can
        // surface it as ENOTDIR. Both mean the path has left the descriptor-anchored directory
        // chain and must be a policy denial, not a retryable filesystem conflict.
        if (error is 20 or 40) throw new UnauthorizedAccessException("A privileged path component is not a real directory.");
        throw NativeException("Could not open a privileged directory", error);
    }

    private static bool TryOpenDirectoryWithinRoot(SafeFileHandle parent, string name,
        out SafeFileHandle handle)
    {
        var descriptor = openat(Descriptor(parent), name,
            OpenReadOnly | OpenDirectory | OpenNoFollow | OpenCloseOnExec);
        if (descriptor >= 0)
        {
            handle = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
            return true;
        }
        var error = Marshal.GetLastPInvokeError();
        handle = null!;
        switch (error)
        {
            case 2:
                return false;
            case 20 or 40:
                throw new UnauthorizedAccessException("A privileged path component is not a real directory.");
            default:
                throw NativeException("Could not open a privileged directory", error);
        }
    }

    private sealed class PathReference(SafeFileHandle parentHandle, string name, StatxBuffer stat)
        : IDisposable
    {
        public SafeFileHandle ParentHandle { get; } = parentHandle;
        public string Name { get; } = name;
        public StatxBuffer Stat { get; } = stat;
        public void Dispose() => ParentHandle.Dispose();
    }

    private readonly record struct NodeIdentity(uint DeviceMajor, uint DeviceMinor, ulong Inode);

    public sealed record LinuxPathMetadata(string Path, string Name, bool IsDirectory, ulong Size,
        DateTime CreatedUtc, DateTime ModifiedUtc, DateTime AccessedUtc, FileAttributes Attributes,
        UnixFileMode UnixMode, uint Owner, uint Group);

    [StructLayout(LayoutKind.Sequential)]
    private struct StatxTimestamp
    {
        public long Seconds;
        public uint Nanoseconds;
        private int Reserved;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct StatxBuffer
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(20)] public uint Owner;
        [FieldOffset(24)] public uint Group;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public ulong Size;
        [FieldOffset(64)] public StatxTimestamp AccessTime;
        [FieldOffset(80)] public StatxTimestamp BirthTime;
        [FieldOffset(96)] public StatxTimestamp ChangeTime;
        [FieldOffset(112)] public StatxTimestamp ModificationTime;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }

    private sealed class Transaction(string rootName, string destination, int processId,
        long processStartUtcTicks, SafeFileHandle parentHandle, SafeFileHandle rootHandle) : IDisposable
    {
        public string RootName { get; } = rootName;
        public string Destination { get; } = destination;
        public string DestinationName { get; } = Path.GetFileName(destination);
        public int ProcessId { get; } = processId;
        public long ProcessStartUtcTicks { get; } = processStartUtcTicks;
        public SafeFileHandle ParentHandle { get; } = parentHandle;
        public SafeFileHandle RootHandle { get; } = rootHandle;
        public string AnchoredRootAtParent => Path.Combine(DescriptorPath(ParentHandle), RootName);
        public string AnchoredDestination => Path.Combine(DescriptorPath(ParentHandle), DestinationName);
        public string Manifest => Path.Combine(DescriptorPath(RootHandle), ManifestName);
        public string PendingManifest => Path.Combine(DescriptorPath(RootHandle), PendingManifestName);
        public string Staged => Path.Combine(DescriptorPath(RootHandle), StagedName);
        public string Backup => Path.Combine(DescriptorPath(RootHandle), BackupName);
        public void Dispose()
        {
            RootHandle.Dispose();
            ParentHandle.Dispose();
        }
    }

    [DllImport("libc.so.6", SetLastError = true)] private static extern int open(string path, int flags);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int dup(int descriptor);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int chmod(string path, uint mode);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int chown(string path, uint owner, uint group);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int openat(int directory, string path, int flags);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int openat(int directory, string path, int flags, uint mode);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int mkdirat(int directory, string path, uint mode);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int renameat(int oldDirectory, string oldPath, int newDirectory, string newPath);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int renameat2(int oldDirectory, string oldPath, int newDirectory, string newPath, uint flags);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int unlinkat(int directory, string path, int flags);
    [DllImport("libc.so.6", SetLastError = true)] private static extern long readlinkat(int directory, string path, byte[] buffer, nuint bufferSize);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int statx(int directory, string path, int flags, uint mask, out StatxBuffer stat);
}

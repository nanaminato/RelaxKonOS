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
public static partial class LinuxUserFileOperations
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

}

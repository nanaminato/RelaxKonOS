using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.PrivilegedHelper;

public static partial class LinuxUserFileOperations
{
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
}

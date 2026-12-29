using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.WebServer;

// Shared with the Windows Helper. A component receipt covers the binary only.
// Bind the retained tree independently, including empty directories and file
// identities. No path from the document is ever used to find a resource.
[SupportedOSPlatform("windows")]
internal sealed class NginxRetainedTree(string parent) : PinnedDirectoryReader([parent])
{
    internal const string Witness = ".helper-retained.json";
    internal const string Prefix = "nginx-retained-";
    internal const long MaximumBytes = 256L * 1024 * 1024;
    internal const int MaximumEntries = 4096;
    internal sealed record Entry(string Relative, string Stamp, string? Digest, long Size);
    internal sealed record Summary(string RootStamp, string Revision, int Files, int Directories, long Bytes);
    internal sealed record Receipt(Guid Id, Summary Tree);
    internal sealed record Snapshot(Summary Tree, IReadOnlyList<Entry> Entries);

    internal string RetainedPath(Guid id) => id == Guid.Empty ? throw new InvalidDataException()
        : Path.Combine(parent, Prefix + id.ToString("N"));

    // Accept only the unnamed data stream. Directory ADS also disappear on
    // directory removal and cannot be silently omitted from a review.
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind,
        [Out] byte[] buffer, uint length);

    private static void RequirePlainStreams(SafeFileHandle handle, bool directory)
    {
        const int FileStreamInfo = 7, HandleEof = 38;
        var buffer = new byte[128];
        if (!GetFileInformationByHandleEx(handle, FileStreamInfo, buffer, (uint)buffer.Length))
        {
            if (directory && Marshal.GetLastWin32Error() == HandleEof) return;
            throw new IOException("Cannot verify retained streams.");
        }
        if (BitConverter.ToInt32(buffer) != 0 || BitConverter.ToInt32(buffer, 4) != 14 ||
            Encoding.Unicode.GetString(buffer, 24, 14) != "::$DATA")
            throw new IOException("Unexpected retained stream.");
    }

    internal static void RequireProtected(string path, bool directory)
    {
        FileSystemSecurity security = directory ? new DirectoryInfo(path).GetAccessControl() : new FileInfo(path).GetAccessControl();
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var owner = security.GetOwner(typeof(SecurityIdentifier));
        if (!administrators.Equals(owner) && !system.Equals(owner)) throw new UnauthorizedAccessException();
        const FileSystemRights writable = FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles
            | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if (rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & writable) != 0
                && !administrators.Equals(rule.IdentityReference) && !system.Equals(rule.IdentityReference))
                throw new UnauthorizedAccessException();
    }

    internal Snapshot Capture(string root, bool installed, bool witnessed, CancellationToken ct = default)
    {
        if (Path.GetDirectoryName(root) != parent || installed && witnessed) throw new InvalidDataException();
        var entries = new List<Entry>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long bytes = 0;
        int files = 0;
        using var top = Authorized(root, true);
        var encoding = new UTF8Encoding(false, true);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Include(string field) => digest.AppendData(encoding.GetBytes(field + "\0"));
        Include(top.Stamp);

        void Visit(string folder, int depth)
        {
            if (depth > 32) throw new InvalidDataException();
            using var held = Authorized(folder, true);
            RequirePlainStreams(held.Handle, true);
            if (folder != root) entries.Add(new(Path.GetRelativePath(root, folder), held.Stamp, null, 0));
            var items = Directory.EnumerateFileSystemEntries(folder).Take(MaximumEntries + 2).ToArray();
            if (items.Length > MaximumEntries + 1) throw new InvalidDataException();
            Array.Sort(items, StringComparer.Ordinal);
            foreach (var path in items)
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(path);
                if (folder == root && name.Equals("nginx.exe", StringComparison.OrdinalIgnoreCase))
                {
                    if (installed && name == "nginx.exe") continue;
                    throw new InvalidDataException();
                }
                if (folder == root && name.Equals(Witness, StringComparison.OrdinalIgnoreCase))
                {
                    if (witnessed && name == Witness) continue;
                    throw new InvalidDataException();
                }
                if (entries.Count >= MaximumEntries || !names.Add(path)) throw new InvalidDataException();
                var attributes = File.GetAttributes(path);
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Encrypted |
                                   FileAttributes.Offline | FileAttributes.ReadOnly)) != 0) throw new InvalidDataException();
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    Visit(path, depth + 1);
                    continue;
                }
                using var leaf = Authorized(path, false);
                RequirePlainStreams(leaf.Handle, false);
                using var input = new FileStream(leaf.Handle, FileAccess.Read);
                var size = input.Length;
                if (size > MaximumBytes - bytes) throw new InvalidDataException();
                var hash = Convert.ToHexString(SHA256.HashData(input));
                if (input.Position != size || input.Length != size) throw new IOException("Retained data changed.");
                entries.Add(new(Path.GetRelativePath(root, path), leaf.Stamp, hash, size));
                bytes += size;
                files++;
            }
        }
        Visit(root, 0);
        foreach (var item in entries)
        {
            Include(item.Relative);
            Include(item.Stamp);
            Include(item.Digest ?? "directory");
        }
        return new(new(top.Stamp, Convert.ToHexString(digest.GetHashAndReset()), files, entries.Count - files, bytes), entries);
    }

    // Reserve every file for deletion before the first irreversible step.
    // A sharing violation on the last file must not destroy the first one.
    internal bool Remove(Receipt approved, Func<bool> stillApproved, Action starting, CancellationToken ct)
    {
        var root = RetainedPath(approved.Id);
        if (ReadReceipt(approved.Id) != approved) return false;
        var snapshot = Capture(root, installed: false, witnessed: true, ct);
        if (snapshot.Tree != approved.Tree) return false;
        var pending = new List<Opened>();
        var buffer = new byte[16384];
        try
        {
            void Reserve(Entry item)
            {
                ct.ThrowIfCancellationRequested();
                var path = Path.Combine(root, item.Relative);
                RequireProtected(path, item.Digest == null);
                if (item.Digest == null) return;
                var leaf = Authorized(path, false, name => CreateFileW(name, 0x80010000, 1, 0, 3, 0x00200000, 0));
                pending.Add(leaf);
                RequirePlainStreams(leaf.Handle, false);
                if (leaf.Stamp != item.Stamp || RandomAccess.GetLength(leaf.Handle) != item.Size)
                    throw new IOException("Retained file replaced.");
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long offset = 0;
                while (offset < item.Size)
                {
                    ct.ThrowIfCancellationRequested();
                    var count = RandomAccess.Read(leaf.Handle, buffer, offset);
                    if (count == 0) throw new IOException("Retained file truncated.");
                    hash.AppendData(buffer.AsSpan(0, count));
                    offset += count;
                }
                if (Convert.ToHexString(hash.GetHashAndReset()) != item.Digest)
                    throw new IOException("Retained file changed.");
            }

            foreach (var item in snapshot.Entries) Reserve(item);
            var document = JsonSerializer.SerializeToUtf8Bytes(approved);
            Reserve(new(Witness, Identify(Path.Combine(root, Witness)), Convert.ToHexString(SHA256.HashData(document)), document.Length));
            // Re-enumerate while the original leaves and their ancestors are pinned.
            var expected = snapshot.Entries.Select(e => e.Relative).Append(Witness).ToHashSet(StringComparer.Ordinal);
            foreach (var folder in snapshot.Entries.Where(e => e.Digest == null).Prepend(new("", approved.Tree.RootStamp, null, 0)))
            {
                var path = folder.Relative == "" ? root : Path.Combine(root, folder.Relative);
                using var hold = Authorized(path, true);
                if (hold.Stamp != folder.Stamp) return false;
                RequirePlainStreams(hold.Handle, true);
                foreach (var child in Directory.EnumerateFileSystemEntries(path))
                    if (!expected.Remove(Path.GetRelativePath(root, child))) return false;
            }
            if (expected.Count != 0 || !stillApproved()) return false;
            ct.ThrowIfCancellationRequested();
            starting();
            byte delete = 1;
            foreach (var file in pending)
                if (!SetFileInformationByHandle(file.Handle, 4, ref delete, 1)) return false;
        }
        finally { foreach (var leaf in pending) leaf.Dispose(); }

        foreach (var item in snapshot.Entries.Reverse())
            if (item.Digest == null && !RemoveEmptyChild(Path.Combine(root, item.Relative), item.Stamp)) return false;
        return RemoveEmptyChild(root, approved.Tree.RootStamp) &&
            !Directory.EnumerateFileSystemEntries(parent).Any(p => string.Equals(p, root, StringComparison.OrdinalIgnoreCase));
    }

    internal Receipt ReadReceipt(Guid id)
    {
        var root = RetainedPath(id);
        var marker = Path.Combine(root, Witness);
        using var opened = Authorized(marker, false);
        RequireProtected(parent, true);
        RequireProtected(root, true);
        RequireProtected(marker, false);
        RequirePlainStreams(opened.Handle, false);
        var file = ReadPinned(marker, 1024);
        var value = JsonSerializer.Deserialize<Receipt>(file.Bytes.Span);
        if (file.PathStamp != opened.Stamp || value?.Id != id || value.Tree is not { } summary ||
            summary.RootStamp != IdentifyDirectory(root) || summary.Files is < 1 or > MaximumEntries ||
            summary.Directories < 0 || summary.Directories > MaximumEntries - summary.Files ||
            summary.Bytes is < 1 or > MaximumBytes || summary.Revision is not { Length: 64 } ||
            !summary.Revision.All(char.IsAsciiHexDigitUpper) ||
            !file.Bytes.Span.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(value)))
            throw new InvalidDataException();
        return value;
    }
}

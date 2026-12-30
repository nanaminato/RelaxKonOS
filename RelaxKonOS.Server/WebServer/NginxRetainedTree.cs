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
internal sealed partial class NginxRetainedTree(string parent) : PinnedDirectoryReader([parent])
{
    internal static string PersonalRoot(string sid)
    {
        var account = new SecurityIdentifier(sid);
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (account.Value != sid || !account.IsAccountSid() || !Path.IsPathFullyQualified(programs))
            throw new InvalidDataException();
        return Path.Combine(programs, "RelaxKonOS-Personal", sid);
    }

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

    internal Snapshot Capture(string root, bool installed, bool witnessed, CancellationToken ct = default,
        bool checkRemovalAccess = false)
    {
        if (Path.GetDirectoryName(root) != parent || installed && (witnessed || checkRemovalAccess)) throw new InvalidDataException();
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
                    if (witnessed && name == Witness)
                    {
                        if (checkRemovalAccess)
                        {
                            using var marker = Authorized(path, false, OpenRemovalCandidate);
                            RequirePlainStreams(marker.Handle, false);
                        }
                        continue;
                    }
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
                using var leaf = Authorized(path, false, checkRemovalAccess ? OpenRemovalCandidate : null);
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

    private static bool ValidSummary(Summary? summary) =>
        summary is { RootStamp.Length: 64, Revision.Length: 64, Files: >= 1 and <= MaximumEntries,
            Directories: >= 0, Bytes: >= 1 and <= MaximumBytes } &&
        summary.Directories <= MaximumEntries - summary.Files && summary.Revision.All(char.IsAsciiHexDigitUpper);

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
            summary.RootStamp != IdentifyDirectory(root) || !ValidSummary(summary) ||
            !file.Bytes.Span.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(value)))
            throw new InvalidDataException();
        return value;
    }
}

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.WebServer;

// The package manager never owns this storage. Only the original directory
// created empty by the system installer can receive a Helper inventory.
[SupportedOSPlatform("linux")]
internal sealed partial class LinuxNginxRetention : PinnedDirectoryReader
{
    internal const string Platform = "/var/lib/relaxkonos";
    internal const string DefaultRoot = Platform + "/webserver/nginx";
    internal const string Witness = ".helper-retained.json";
    internal const string Marker = ".relaxkonos-managed";
    internal const string Content = "RelaxKonOS owns this Nginx installation. Do not move this marker.\n";
    internal const int Limit = 4096;
    internal const long Budget = 256L * 1024 * 1024;
    internal sealed record Entry(string Relative, string Identity, string? Digest, long Size);
    internal sealed record Summary(string Storage, string Revision, int Files, int Directories, long Bytes);
    internal sealed record Snapshot(Summary Tree, Entry[] Entries, string? MarkerIdentity);
    internal sealed record Receipt(Guid Id, Summary Tree, string Members);
    private const int WitnessLimit = 300 * 1024;

    // No names or file contents are stored in the root-owned witness. Recheck
    // each remaining entry against this original set after an interruption.
    private static string Fingerprint(Entry entry) => Hash(JsonSerializer.SerializeToUtf8Bytes(entry));
    private static string Members(Snapshot snapshot) => string.Concat(snapshot.Entries.Select(Fingerprint));

    private readonly string _parent, _proof, _storage;
    private readonly uint _uid, _gid;
    internal string Root { get; }

    internal LinuxNginxRetention(string platform) : base([platform])
    {
        _parent = Path.Combine(platform, "webserver");
        Root = Path.Combine(_parent, "nginx");
        _proof = Path.Combine(_parent, ".nginx-storage");
        using var top = Authorized(platform, true);
        using var parent = Authorized(_parent, true);
        using var child = Authorized(Root, true);
        var storage = Metadata(child);
        _uid = storage.Uid;
        _gid = storage.Gid;
        if (_uid == 0 || _gid == 0 || Metadata(top).Uid != 0 ||
            Metadata(parent) is not { Uid: 0 } web || web.Gid != _gid) throw new InvalidDataException();
        _storage = CheckStorage();
    }

    private static bool Present(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    internal static bool HasProof(string platform) => Present(Path.Combine(platform, "webserver", ".nginx-storage"));

    internal static bool BinaryPresent() => Present("/usr/sbin/nginx");

    internal async Task<PrivilegedOperationResult> RemovePackageAsync(Func<Task<PrivilegedOperationResult>> remove,
        Func<bool> binaryPresent)
    {
        var before = Capture(true, false);
        if (!binaryPresent()) throw new InvalidDataException();
        var result = await remove();
        if (!result.Success) return result;
        if (binaryPresent()) throw new InvalidDataException();
        var after = Capture(true, false);
        if (before.MarkerIdentity == null || before.MarkerIdentity != after.MarkerIdentity || before.Tree != after.Tree)
            throw new InvalidDataException();
        if (after.Tree.Bytes > 0) Publish(after);
        return result;
    }

    private static Stat Metadata(Opened file)
    {
        const uint mask = 0x1fff;
        if (statx(file.Handle, "", 0x1000, mask, out var info) != 0 || (info.Mask & mask) != mask ||
            info.BirthSeconds <= 0 || info.BirthNanos >= 1000000000 || (info.Mode & 0xe12) != 0)
            throw new IOException("Unverified Nginx storage metadata.");
        return info;
    }

    private static string Identity(Stat info) => FormattableString.Invariant(
        $"{info.Uid}:{info.Gid}:{info.Major}:{info.Minor}:{info.Inode}:{info.BirthSeconds}:{info.BirthNanos}");

    private Stat Owned(Opened item)
    {
        var info = Metadata(item);
        if (info.Uid != _uid || info.Gid != _gid) throw new UnauthorizedAccessException();
        return info;
    }

    private byte[] ReadProtected(string path, int limit)
    {
        using var opened = Authorized(path, false);
        var info = Metadata(opened);
        var file = ReadPinned(path, limit);
        if (file.PathStamp != opened.Stamp || info.Uid != 0 || info.Gid != _gid || (info.Mode & 0xfff) != 0x120)
            throw new InvalidDataException();
        return file.Bytes.ToArray();
    }

    private string CheckStorage()
    {
        using var child = Authorized(Root, true);
        var value = Identity(Owned(child));
        if (!ReadProtected(_proof, 256).AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(value + "\n")))
            throw new InvalidDataException();
        return value;
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    internal Snapshot Capture(bool installed, bool witnessed, CancellationToken ct = default)
    {
        if (installed && witnessed || CheckStorage() != _storage) throw new InvalidDataException();
        var entries = new List<Entry>();
        long bytes = 0;
        int count = 0;
        string? marker = null;
        bool found = false;
        void Visit(string folder, int depth)
        {
            if (depth > 32) throw new InvalidDataException();
            using var pinned = Authorized(folder, true);
            var before = Owned(pinned);
            // Enumerate the opened directory. Names are validated again when
            // walking from the original parent, never followed through a link.
            var names = Directory.EnumerateFileSystemEntries("/proc/self/fd/" + pinned.Handle.DangerousGetHandle())
                .Take(Limit + 2).Select(x => Path.GetFileName(x)).ToArray();
            if (names.Length > Limit + 1) throw new InvalidDataException();
            Array.Sort(names, StringComparer.Ordinal);
            foreach (var name in names)
            {
                ct.ThrowIfCancellationRequested();
                var path = Validate(Path.Combine(folder, name));
                if (depth == 0 && name == Marker)
                {
                    using var pinnedMarker = Authorized(path, false);
                    var file = ReadPinned(path, 128);
                    if (!installed || pinnedMarker.Stamp != file.PathStamp ||
                        !file.Bytes.Span.SequenceEqual(Encoding.UTF8.GetBytes(Content))) throw new InvalidDataException();
                    marker = Identity(Owned(pinnedMarker));
                    continue;
                }
                if (depth == 0 && name == Witness)
                {
                    if (!witnessed) throw new InvalidDataException();
                    found = true;
                    continue;
                }
                if (entries.Count >= Limit || name is "." or "..") throw new InvalidDataException();
                var relative = Path.GetRelativePath(Root, path);
                if (statx(pinned.Handle, name, 0x100, 1, out var item) != 0 || (item.Mask & 1) != 1 ||
                    (item.Mode & 0xf000) is not (0x4000 or 0x8000)) throw new InvalidDataException();
                if ((item.Mode & 0xf000) == 0x4000)
                {
                    using var child = Authorized(path, true);
                    var identity = Identity(Owned(child));
                    entries.Add(new(relative, identity, null, 0));
                    Visit(path, depth + 1);
                    if (IdentifyDirectory(path) != child.Stamp) throw new InvalidDataException();
                }
                else
                {
                    using var file = Authorized(path, false);
                    var info = Owned(file);
                    if (info.Size > (ulong)(Budget - bytes)) throw new InvalidDataException();
                    var size = (long)info.Size;
                    var digest = Digest(path, file.Stamp, size);
                    if (!info.Equals(Owned(file)) || Identify(path) != file.Stamp) throw new InvalidDataException();
                    entries.Add(new(relative, Identity(info), digest, size));
                    bytes += size;
                    count++;
                }
            }
            if (!before.Equals(Owned(pinned)) || IdentifyDirectory(folder) != pinned.Stamp)
                throw new InvalidDataException();
        }
        Visit(Root, 0);
        if (installed != (marker != null) || found != witnessed || CheckStorage() != _storage)
            throw new InvalidDataException();
        var revision = Hash(JsonSerializer.SerializeToUtf8Bytes(new { Storage = _storage, Entries = entries }));
        return new(new(_storage, revision, count, entries.Count - count, bytes), entries.ToArray(), marker);
    }

    internal Receipt ReadReceipt()
    {
        var bytes = ReadProtected(Path.Combine(Root, Witness), WitnessLimit);
        var receipt = JsonSerializer.Deserialize<Receipt>(bytes);
        if (receipt is not { Tree: { Files: > 0 and <= Limit, Directories: >= 0 and <= Limit,
                Bytes: > 0 and <= Budget, Revision.Length: 64 } tree } || receipt.Id == Guid.Empty ||
            tree.Files + tree.Directories > Limit || !tree.Revision.All(char.IsAsciiHexDigitUpper) ||
            receipt.Members == null || receipt.Members.Length != (tree.Files + tree.Directories) * 64 ||
            !receipt.Members.All(char.IsAsciiHexDigitUpper) ||
            tree.Storage != _storage || CheckStorage() != _storage ||
            !bytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(receipt))) throw new InvalidDataException();
        return receipt;
    }

    [DllImport("libc")]
    private static extern int fchown(SafeFileHandle file, uint owner, uint group);
    [DllImport("libc")]
    private static extern int fchmod(SafeFileHandle file, uint mode);

    private void Publish(Snapshot snapshot)
    {
        var receipt = new Receipt(Guid.NewGuid(), snapshot.Tree, Members(snapshot));
        var path = Path.Combine(Root, Witness);
        using var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
        var stamp = Identify(path);
        VerifySharedFile(path, stream.SafeFileHandle, stamp);
        stream.Write(JsonSerializer.SerializeToUtf8Bytes(receipt));
        if (fchown(stream.SafeFileHandle, 0, _gid) != 0 || fchmod(stream.SafeFileHandle, 0x120) != 0)
            throw new IOException("Cannot protect Nginx inventory.");
        stream.Flush(true);
        LinuxDirectorySync.Flush(Root);
        VerifySharedFile(path, stream.SafeFileHandle, stamp);
        if (ReadReceipt() != receipt) throw new InvalidDataException();
    }
}

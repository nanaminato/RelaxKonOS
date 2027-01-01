using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.Stateless;

// The expected digest comes from authenticated frames, never from a rescan of staging.
// Settings keep their file identity when moved out of the engine's data directory.
[SupportedOSPlatform("linux")]
internal sealed class RestoredClusterTree : PinnedDirectoryReader
{
    private sealed record Identity(uint Major, uint Minor, ulong Mount, ulong Inode, uint Owner);
    private sealed record Member(Identity Id, long Size, byte[] Digest);
    private readonly Dictionary<string, Member> members = new(StringComparer.Ordinal);
    private readonly string root;

    internal RestoredClusterTree(string root, string data, string settings) : base([root])
    {
        this.root = root;
        AddDirectory(root);
        AddDirectory(data);
        AddDirectory(settings);
    }

    private static Identity IdentifyHandle(SafeFileHandle handle, bool directory)
    {
        const uint mask = 0x110f; // type, mode, link count, uid, inode, mount
        if (statx(handle, "", 0x1000, mask, out var info) != 0 || (info.Mask & mask) != mask ||
            info.Mode != (directory ? 0x41c0 : 0x8180) || !directory && info.Links != 1)
            throw new InvalidDataException();
        return new(info.Major, info.Minor, info.Mount, info.Inode, info.Uid);
    }

    internal void AddDirectory(string path)
    {
        using var opened = Authorized(path, true);
        members.Add(path, new(IdentifyHandle(opened.Handle, true), -1, []));
    }

    internal void AddFile(string path, SafeFileHandle handle, long size, byte[] digest) =>
        members.Add(path, new(IdentifyHandle(handle, false), size, digest));

    internal void Separate(string source, string destination)
    {
        if (!members.TryGetValue(source, out var member)) return;
        using var opened = Authorized(source, false);
        if (IdentifyHandle(opened.Handle, false) != member.Id) throw new InvalidDataException();
        File.Move(source, destination);
        members.Remove(source);
        members.Add(destination, member);
    }

    internal void Verify()
    {
        var count = 0;
        void Check(string path)
        {
            if (!members.TryGetValue(path, out var expected)) throw new InvalidDataException();
            var folder = expected.Size == -1;
            using var opened = Authorized(path, folder);
            if (IdentifyHandle(opened.Handle, folder) != expected.Id) throw new InvalidDataException();
            count++;
            if (folder)
            {
                foreach (var child in Directory.EnumerateFileSystemEntries(path)) Check(child);
                return;
            }
            using var stream = new FileStream(opened.Handle, FileAccess.Read);
            if (stream.Length != expected.Size || !SHA256.HashData(stream).AsSpan().SequenceEqual(expected.Digest)
                || stream.Position != expected.Size || stream.Length != expected.Size) throw new InvalidDataException();
        }
        Check(root);
        if (count != members.Count) throw new InvalidDataException();
    }
}

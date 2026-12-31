using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.Server.Storage;

// Abstract sockets cover different filesystem views in one network namespace.
// The additional flock covers different network namespaces sharing /dev/shm.
// Keep a separate empty directory per effective UID: in a sticky directory a
// foreign user must never own (and be able to unlink) our live lock object.
internal sealed class LinuxEngineLease : IDisposable
{
    private const string Root = "/dev/shm";
    private const string Prefix = "RelaxKonOS.LocalEngineWrites.";
    private const string NativeSuffix = ".native";
    internal static string NativeDirectory => Path.Combine(Root, Prefix + geteuid().ToString(CultureInfo.InvariantCulture) + NativeSuffix);

    // O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC, with the platform's UAPI bits.
    private static int DirectoryFlags => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X64 => 0x10000 | 0x20000 | 0x80000,
        Architecture.Arm64 => 0x4000 | 0x8000 | 0x80000,
        _ => throw new PlatformNotSupportedException(),
    };
    private const int ExclusiveNonblocking = 2 | 4;
    private const int EmptyPath = 0x1000;
    private const uint Required = 0x01 | 0x02 | 0x08 | 0x100; // TYPE, MODE, UID, INO
    private const uint ReadOnlyDirectory = 0x16d; // 0555

    private readonly Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private SafeFileHandle? owned;

    private LinuxEngineLease() { }

    internal static LinuxEngineLease? TryEnter()
    {
        var lease = new LinuxEngineLease();
        try
        {
            lease.socket.Bind(new UnixDomainSocketEndPoint("\0RelaxKonOS.LocalEngineWrites"));
            if (lease.LockSharedView()) return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
        lease.Dispose();
        return null;
    }

    private bool LockSharedView()
    {
        using var root = new SafeFileHandle(open(Root, DirectoryFlags), ownsHandle: true);
        if (!Inspect(root, 0, out var parent) || (parent.Mode & 0x200) == 0) return false; // sticky
        var uid = geteuid();
        var ownName = Prefix + uid.ToString(CultureInfo.InvariantCulture);
        owned = OpenOrPublish(root, ownName, uid);
        if (owned == null || !Inspect(owned, uid, out var mine) || !SameDevice(parent, mine) ||
            flock(owned, ExclusiveNonblocking) != 0) return false;

        using var native = OpenOrPublish(root, ownName + NativeSuffix, uid);
        if (native == null || !Inspect(native, uid, out var child) || !SameDevice(parent, child)) return false;

        // Probe ALL host locks before any native locks. An exiting host can
        // start its child between these scans only if we missed its host lock.
        return Probe(root, parent, uid, mine, "") && Probe(root, parent, uid, child, NativeSuffix);
    }

    private static SafeFileHandle? OpenOrPublish(SafeFileHandle root, string ownName, uint uid)
    {
        var fd = openat(root, ownName, DirectoryFlags);
        if (fd < 0)
        {
            if (Marshal.GetLastPInvokeError() != 2 || !Publish(root, ownName, uid)) return null; // ENOENT
            fd = openat(root, ownName, DirectoryFlags);
        }
        return new SafeFileHandle(fd, ownsHandle: true);
    }

    private static bool Probe(SafeFileHandle root, Metadata parent, uint uid, Metadata mine, string suffix)
    {
        // Publish and lock our own entry before looking at others. A later
        // arrival must see this entry and cannot pass its nonblocking probe.
        var found = false;
        foreach (var path in Directory.EnumerateFileSystemEntries(Root, Prefix + "*"))
        {
            var name = Path.GetFileName(path);
            if (!name.StartsWith(Prefix, StringComparison.Ordinal) ||
                name.Length <= Prefix.Length + suffix.Length || !name.EndsWith(suffix, StringComparison.Ordinal) ||
                !uint.TryParse(name.AsSpan(Prefix.Length, name.Length - Prefix.Length - suffix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var peer) ||
                name != Prefix + peer.ToString(CultureInfo.InvariantCulture) + suffix) continue;
            using var handle = new SafeFileHandle(openat(root, name, DirectoryFlags), ownsHandle: true);
            if (!Inspect(handle, peer, out var entry) || !SameDevice(parent, entry) ||
                (entry.Mode & 0xfff) != ReadOnlyDirectory) return false;
            if (peer == uid)
            {
                if (mine.Inode != entry.Inode) return false;
                found = true;
                if (suffix.Length == 0) continue; // Already held exclusively by this host.
            }
            if (flock(handle, ExclusiveNonblocking) != 0) return false;
        }
        return found;
    }

    // With a service umask of 0077 the initial mode is 0500. A crash here
    // must not publish an entry that other UIDs can never inspect.
    private static bool Publish(SafeFileHandle root, string name, uint uid)
    {
        const uint noReplace = 1;
        const int removeDirectory = 0x200;
        var pending = "." + name + "." + Guid.NewGuid().ToString("N");
        if (mkdirat(root, pending, ReadOnlyDirectory) != 0) return false;
        var published = false;
        try
        {
            using var handle = new SafeFileHandle(openat(root, pending, DirectoryFlags), ownsHandle: true);
            if (!Inspect(handle, uid, out _) || fchmod(handle, ReadOnlyDirectory) != 0 ||
                !Inspect(handle, uid, out var ready) || (ready.Mode & 0xfff) != ReadOnlyDirectory) return false;
            published = renameat2(root, pending, root, name, noReplace) == 0;
            // A concurrent creator won. Its entry gets the same checks as any
            // existing lock; never replace it or change its permissions.
            return published || Marshal.GetLastPInvokeError() == 17; // EEXIST
        }
        finally
        {
            if (!published) unlinkat(root, pending, removeDirectory);
        }
    }

    private static bool Inspect(SafeFileHandle handle, uint owner, out Metadata info)
    {
        info = default;
        return !handle.IsInvalid && statx(handle, "", EmptyPath, Required, out info) == 0 &&
            (info.Mask & Required) == Required && info.Inode != 0 && info.Owner == owner &&
            (info.Mode & 0xf000) == 0x4000;
    }

    private static bool SameDevice(Metadata a, Metadata b) => a.Major == b.Major && a.Minor == b.Minor;

    public void Dispose()
    {
        owned?.Dispose();
        socket.Dispose();
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Metadata
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(20)] public uint Owner;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(136)] public uint Major;
        [FieldOffset(140)] public uint Minor;
    }

    [DllImport("libc")] private static extern uint geteuid();
    [DllImport("libc")] private static extern int open(string path, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int renameat2(SafeFileHandle source, string from,
        SafeFileHandle destination, string to, uint flags);
    [DllImport("libc")] private static extern int unlinkat(SafeFileHandle parent, string path, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int openat(SafeFileHandle parent, string name, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int mkdirat(SafeFileHandle parent, string name, uint mode);
    [DllImport("libc")] private static extern int fchmod(SafeFileHandle fd, uint mode);
    [DllImport("libc")] private static extern int flock(SafeFileHandle fd, int operation);
    [DllImport("libc")] private static extern int statx(SafeFileHandle fd, string path, int flags, uint mask, out Metadata info);
}

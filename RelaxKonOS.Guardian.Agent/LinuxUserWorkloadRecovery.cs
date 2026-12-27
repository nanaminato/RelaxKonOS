using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace RelaxKonOS.Guardian.Agent;

// The user installation keeps Guardian in its own directory even when the
// platform and the other XDG roots have been removed.
internal static class LinuxUserWorkloadRecovery
{
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Stat
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public uint Owner;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public long Size;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int statx(int fd, string path, int flags, uint mask, out Stat info);
    [DllImport("libc")] private static extern uint getuid();
    [DllImport("libc")] private static extern uint geteuid();
    [DllImport("libc")] private static extern int setsid();
    [DllImport("libc", SetLastError = true)] private static extern int kill(int group, int signal);

    private static Stat Owned(string path, bool directory = false, bool restricted = false)
    {
        const uint mask = 0x30f; // type, permissions, link count, uid, inode, size
        if (statx(-100, path, 0x100, mask, out var item) != 0 || (item.Mask & mask) != mask ||
            item.Owner != getuid() || getuid() == 0 || geteuid() != getuid() ||
            (item.Mode & 0xf000) != (directory ? 0x4000 : 0x8000) ||
            (!directory && item.Links != 1) ||
            (restricted && (item.Mode & 0xfff) != (directory ? 0x1c0 : 0x180)))
            throw new InvalidDataException();
        return item;
    }

    private static string Line(string path, bool restricted = false)
    {
        if (Owned(path, restricted: restricted).Size is <= 0 or > 128) throw new InvalidDataException();
        var text = File.ReadAllText(path);
        if (!text.EndsWith('\n')) throw new InvalidDataException();
        return text[..^1];
    }

    private static readonly string? Root = Directory.GetParent(AppContext.BaseDirectory.TrimEnd('/'))?.FullName;
    internal static bool Installed => OperatingSystem.IsLinux() && geteuid() != 0 && Root != null &&
        Path.GetFileName(Root) == "guardian" &&
        Environment.ProcessPath == Path.Combine(Root, "program", "RelaxKonOS.Guardian.Agent");

    private static string Scope()
    {
        if (!Installed) throw new InvalidDataException();
        var root = Owned(Root!, directory: true, restricted: true);
        var owner = Line(Path.Combine(Root!, "owner"), restricted: true);
        var ns = new FileInfo("/proc/self/ns/pid").LinkTarget;
        if (owner.Length != 64 || !owner.All(char.IsAsciiHexDigitLower) || string.IsNullOrEmpty(ns))
            throw new InvalidDataException();
        return FormattableString.Invariant($"user:{getuid()}:{ns}:{owner}:{root.Inode}:{Root}");
    }

    internal static readonly Lazy<string> LaunchScope = new(Scope);

    internal static GuardianAgentOptions Registration()
    {
        _ = Scope();
        Owned(Path.Combine(Root!, "program"), directory: true);
        Owned(Environment.ProcessPath!);
        Owned(Path.Combine(Root!, "run"), directory: true, restricted: true);
        var state = Path.Combine(Root!, "state");
        Owned(state, directory: true, restricted: true);
        foreach (var file in new[] { ".owner.lock", "workloads.json", "workload-runs.db" })
            Owned(Path.Combine(state, file));
        var secret = Line(Path.Combine(Root!, "ipc.secret"), restricted: true);
        if (secret.Length != 44 || Convert.FromBase64String(secret).Length != 32) throw new InvalidDataException();
        return new("", secret, state, true, new());
    }

    internal static string StoppedScope(GuardianAgentOptions expected)
    {
        if (Registration() != expected) throw new InvalidDataException();
        var dir = Path.Combine(Root!, "run");
        var names = Directory.GetFileSystemEntries(dir).Select(Path.GetFileName).ToArray();
        if (names.Contains("guardian.pid") || names.Contains("guardian.starttime"))
        {
            if (!int.TryParse(Line(Path.Combine(dir, "guardian.pid")), NumberStyles.None, CultureInfo.InvariantCulture,
                    out var pid) || pid <= 1 ||
                !ulong.TryParse(Line(Path.Combine(dir, "guardian.starttime")), NumberStyles.None, CultureInfo.InvariantCulture,
                    out _)) throw new InvalidDataException();
            RequireGone(pid);
        }
        return Scope();
    }

    internal static void BindGroup(WorkloadJournal.Reservation ticket, FileStream handle)
    {
        if (!Installed) return;
        if (ticket.Root != Path.Combine(Root!, "state") || setsid() != Environment.ProcessId)
            throw new InvalidDataException();
        // The run lock is created exclusively and is already held. Persist the
        // authenticated, dedicated session leader before starting the child.
        var group = Environment.ProcessId;
        var tag = GroupTag(ticket.Key, ticket.Boot, LaunchScope.Value, group);
        Span<byte> record = stackalloc byte[36];
        BinaryPrimitives.WriteInt32LittleEndian(record, group);
        tag.CopyTo(record[4..]);
        handle.Write(record);
        handle.Flush(flushToDisk: true);
    }

    private static byte[] GroupTag(byte[] key, string boot, string scope, int group) =>
        WorkloadJournal.Proof(key, FormattableString.Invariant($"group:{boot}:{scope}:{group}"));

    internal static void RequireEmptyGroup(string run, byte[] key, string boot, string scope)
    {
        var path = Path.Combine(Root!, "state", ".run-" + run);
        if (Owned(path).Size != 36) throw new InvalidDataException();
        using var handle = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Span<byte> record = stackalloc byte[36];
        handle.ReadExactly(record);
        var group = BinaryPrimitives.ReadInt32LittleEndian(record);
        if (group <= 1 || !CryptographicOperations.FixedTimeEquals(record[4..], GroupTag(key, boot, scope, group)))
            throw new InvalidDataException();
        RequireGone(-group);
    }

    // Signal zero performs a kernel existence check only. A negative target
    // checks every member of the process group, even after its leader exits.
    internal static void RequireGone(int target)
    {
        const int noSuchProcess = 3;
        if (kill(target, 0) != -1 || Marshal.GetLastPInvokeError() != noSuchProcess)
            throw new InvalidDataException();
    }
}

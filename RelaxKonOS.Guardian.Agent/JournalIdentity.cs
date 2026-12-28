using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.Guardian.Agent;

internal sealed partial class WorkloadJournal
{
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxJournalFile
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public uint Owner;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct WindowsJournalFile
    {
        [FieldOffset(0)] public uint Attributes;
        [FieldOffset(28)] public uint Volume;
        [FieldOffset(40)] public uint Links;
        [FieldOffset(44)] public uint High;
        [FieldOffset(48)] public uint Low;
    }

    [DllImport("libc", EntryPoint = "statx")]
    private static extern int JournalStat(int fd, string path, int flags, uint mask, out LinuxJournalFile info);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out WindowsJournalFile info);

    private static (ulong Device, ulong Id) JournalIdentity(string path)
    {
        if (OperatingSystem.IsLinux())
        {
            const uint fields = 0x10f;
            if (JournalStat(-100, path, 0x100, fields, out var info) != 0 || (info.Mask & fields) != fields ||
                info.Owner != geteuid() || info.Links != 1 || (info.Mode & 0xf000) != 0x8000 ||
                (info.Mode & 0x12) != 0) throw new InvalidDataException();
            return (((ulong)info.DeviceMajor << 32) | info.DeviceMinor, info.Inode);
        }
        if (!OperatingSystem.IsWindows() || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException();
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (!GetFileInformationByHandle(handle, out var item) || item.Links != 1 ||
            (item.Attributes & (uint)(FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new InvalidDataException();
        return (item.Volume, ((ulong)item.High << 32) | item.Low);
    }
}

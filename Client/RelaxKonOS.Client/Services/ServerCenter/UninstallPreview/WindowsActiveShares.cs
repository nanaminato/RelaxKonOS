using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;

namespace RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;

// Local observation only. A missing hit never establishes absence.
[SupportedOSPlatform("windows")]
internal static class WindowsActiveShares
{
    // SHARE_INFO_503 includes all scopes. Only copy the strings needed to test
    // disk paths and the default drive exception while the NetAPI page is alive.
    [StructLayout(LayoutKind.Sequential)]
    private struct Share
    {
        internal IntPtr Name;
        internal uint Type;
        internal IntPtr Remark;
        internal uint Permissions, MaxUses, CurrentUses;
        internal IntPtr Path, Password, ServerName;
        internal uint Reserved;
        internal IntPtr Descriptor;
    }

    [DllImport("netapi32.dll", ExactSpelling = true)]
    private static extern int NetShareEnum(IntPtr server, int level, out IntPtr buffer, uint limit,
        out uint entries, out uint total, ref uint cursor);

    [DllImport("netapi32.dll", ExactSpelling = true)]
    private static extern int NetApiBufferFree(IntPtr buffer);

    internal static (bool Program, bool Data) Read(string program, string data, CancellationToken ct)
    {
        var programHit = false;
        var dataHit = false;
        var cursors = new HashSet<uint>();
        uint cursor = 0;
        var remaining = 256;
        var size = Marshal.SizeOf<Share>();
        while (remaining > 0 && cursors.Add(cursor))
        {
            ct.ThrowIfCancellationRequested();
            var status = NetShareEnum(IntPtr.Zero, 503, out var buffer, 64 * 1024, out var count, out _, ref cursor);
            try
            {
                if (status is not (0 or 234) || buffer == IntPtr.Zero || count == 0) break;
                for (var i = 0; i < count && remaining > 0; i++, remaining--)
                {
                    ct.ThrowIfCancellationRequested();
                    var row = Marshal.PtrToStructure<Share>(IntPtr.Add(buffer, i * size));
                    if ((row.Type & 0xffff) != 0 || Marshal.PtrToStringUni(row.Path) is not { } path) continue;
                    if (row.Type == 0x80000000 && Marshal.PtrToStringUni(row.ServerName) == "*" &&
                        Marshal.PtrToStringUni(row.Name) is { Length: 2 } name && name[1] == '$' &&
                        char.IsAsciiLetter(name[0]) && path.Equals(name[0] + @":\", StringComparison.OrdinalIgnoreCase))
                        continue;
                    try
                    {
                        programHit |= ShareOverlaps(path, program);
                        dataHit |= ShareOverlaps(path, data);
                    }
                    catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) { }
                    if (programHit && dataHit) return (true, true);
                }
                if (status == 0) break;
            }
            finally { if (buffer != IntPtr.Zero) NetApiBufferFree(buffer); }
        }
        return (programHit, dataHit);
    }

    internal static bool ShareOverlaps(string path, string root)
    {
        if (path.Length is < 3 or > 4096 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\'
            || path.AsSpan(2).Contains(':')) return false;
        var folder = Path.GetFullPath(path).TrimEnd('\\') + "\\";
        var target = Path.GetFullPath(root).TrimEnd('\\') + "\\";
        return folder.StartsWith(target, StringComparison.OrdinalIgnoreCase) ||
               target.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
    }
}

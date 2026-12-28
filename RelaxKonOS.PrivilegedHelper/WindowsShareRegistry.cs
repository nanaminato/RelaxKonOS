using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.PrivilegedHelper;

// An invalidation signal shared by all local shares. Equality is not proof
// of ownership, so it must never authorize deletion or adoption.
[SupportedOSPlatform("windows")]
internal static class WindowsShareRegistry
{
    internal static WindowsShareGeneration Read()
    {
        using var shares = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\LanmanServer\Shares")
            ?? throw new IOException("Share registry unavailable.");
        var before = LastWrite(shares.Handle);
        using var security = shares.OpenSubKey("Security");
        var acl = security == null ? null : (long?)LastWrite(security.Handle);
        if (before != LastWrite(shares.Handle)) throw new IOException("Share registry changed.");
        return new(before, acl);
    }

    private static long LastWrite(SafeRegistryHandle key)
    {
        if (RegQueryInfoKeyW(key, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, out var written) != 0 || written <= 0)
            throw new IOException("Share registry metadata unavailable.");
        return written;
    }

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern int RegQueryInfoKeyW(SafeRegistryHandle key, nint className, nint classLength,
        nint reserved, nint subKeys, nint maxKey, nint maxClass, nint values, nint maxName, nint maxValue,
        nint descriptor, out long written);
}

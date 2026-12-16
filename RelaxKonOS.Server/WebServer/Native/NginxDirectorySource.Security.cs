using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.Server.WebServer.Native;

internal sealed record NginxFileSecurity(string Owner, string Group, uint Attributes, string Access);
internal sealed record NginxFileImage(string Identity, string PathStamp, NginxFileSecurity Security, byte[] Bytes);

internal sealed partial class NginxDirectorySource
{
    internal async Task<NginxFileImage> CaptureAsync(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var opened = Authorized(path, false);
        using var file = new FileStream(opened.Handle, FileAccess.Read);
        if (file.Length is <= 0 or > 16 * 1024 * 1024) throw new InvalidDataException("nginx.snapshot_size");
        var security = Security(file);
        var bytes = new byte[checked((int)file.Length)];
        await file.ReadExactlyAsync(bytes, ct);
        if (file.Length != bytes.Length || Security(file) != security || Identify(path) != opened.Stamp)
            throw new IOException("nginx.snapshot_changed");
        return new(opened.Identity, opened.Stamp, security, bytes);
    }

    private static NginxFileSecurity Security(FileStream file)
    {
        var handle = file.SafeFileHandle;
        if (OperatingSystem.IsWindows())
        {
            if (!GetFileInformationByHandle(handle, out var info) || info.Links != 1
                || (info.Attributes & (FileAttributes.Encrypted | FileAttributes.ReparsePoint
                    | FileAttributes.SparseFile | FileAttributes.Offline | FileAttributes.Compressed)) != 0)
                throw new NotSupportedException("nginx.snapshot_attributes");
            var acl = file.GetAccessControl();
            var owner = acl.GetOwner(typeof(SecurityIdentifier))?.Value ?? throw new UnauthorizedAccessException();
            var group = acl.GetGroup(typeof(SecurityIdentifier))?.Value ?? throw new UnauthorizedAccessException();
            return new(owner, group, (uint)info.Attributes,
                Convert.ToBase64String(acl.GetSecurityDescriptorBinaryForm()));
        }
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        const uint mask = 0x1e;
        if (statx(handle, "", 0x1000, mask, out var stat) != 0 || (stat.Mask & mask) != mask || stat.Links != 1)
            throw new IOException("nginx.snapshot_security");
        // Refuse unmodelled security labels, capabilities and user attributes. POSIX ACLs
        // are binary and must survive restoration without translation to mode bits.
        var names = new byte[4096];
        var count = flistxattr(handle, names, (nuint)names.Length);
        var aclBytes = "";
        if (count != 0)
        {
            if (count < 0 || !names.AsSpan(0, checked((int)count)).SequenceEqual("system.posix_acl_access\0"u8))
                throw new NotSupportedException("nginx.snapshot_xattrs");
            var value = new byte[65536];
            var size = fgetxattr(handle, "system.posix_acl_access", value, (nuint)value.Length);
            if (size <= 0) throw new IOException("nginx.snapshot_acl");
            aclBytes = Convert.ToBase64String(value, 0, checked((int)size));
        }
        return new(stat.Uid.ToString(System.Globalization.CultureInfo.InvariantCulture),
            stat.Gid.ToString(System.Globalization.CultureInfo.InvariantCulture), (uint)(stat.Mode & 0xfff), aclBytes);
    }

    [DllImport("libc")] private static extern nint flistxattr(SafeFileHandle fd, byte[] list, nuint size);
    [DllImport("libc")] private static extern nint fgetxattr(SafeFileHandle fd, string name, byte[] value, nuint size);
}

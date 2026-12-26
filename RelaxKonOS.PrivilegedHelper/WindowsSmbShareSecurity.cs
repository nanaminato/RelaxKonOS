using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

[SupportedOSPlatform("windows")]
internal static class WindowsSmbShareSecurity
{
    public static byte[] CreateDescriptor(IReadOnlyList<SmbSharePermissionRequest> permissions, bool readOnly, bool guest)
    {
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var acl = new DiscretionaryAcl(false, false, permissions.Count + 1);
        foreach (var permission in permissions)
        {
            var sid = new SecurityIdentifier(permission.Principal);
            var write = permission.Access == "ReadWrite" && !readOnly;
            // A data writer must not receive WRITE_DAC or WRITE_OWNER.
            var rights = (write ? FileSystemRights.Modify : FileSystemRights.Read) | FileSystemRights.Synchronize;
            acl.AddAccess(AccessControlType.Allow, sid, (int)rights, InheritanceFlags.None, PropagationFlags.None);
        }
        if (guest)
        {
            // Deny only mutation rights, leaving the read/synchronize rights shared by generic masks intact.
            foreach (var type in new[] { WellKnownSidType.AnonymousSid, WellKnownSidType.BuiltinGuestsSid })
            {
                var sid = new SecurityIdentifier(type, null);
                acl.AddAccess(AccessControlType.Deny, sid, 0x000D0156, InheritanceFlags.None, PropagationFlags.None);
                acl.AddAccess(AccessControlType.Allow, sid, 0x00120089, InheritanceFlags.None, PropagationFlags.None);
            }
        }
        // NetShareGetInfo(502) packs the DACL before the owner and group. The .NET
        // serializer puts the SIDs first. Predict the native byte layout so the full
        // descriptor digest remains meaningful without normalizing observed evidence.
        const int daclOffset = 20; // SECURITY_DESCRIPTOR_RELATIVE header
        var ownerOffset = daclOffset + acl.BinaryLength;
        var groupOffset = ownerOffset + administrators.BinaryLength;
        var bytes = new byte[groupOffset + administrators.BinaryLength];
        bytes[0] = GenericSecurityDescriptor.Revision;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2),
            (ushort)(ControlFlags.DiscretionaryAclPresent | ControlFlags.SelfRelative));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), ownerOffset);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), groupOffset);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), daclOffset);
        acl.GetBinaryForm(bytes, daclOffset);
        administrators.GetBinaryForm(bytes, ownerOffset);
        administrators.GetBinaryForm(bytes, groupOffset);
        return bytes;
    }
}

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.Stateless;

// Keep every ancestor pinned while checking and reading the same single-link file.
// The configured directory is trusted by the operator, never selected by an API caller.
internal sealed class BusinessRecoveryKeyFile(string directory) : PinnedDirectoryReader([directory])
{
    internal void Read(string path, Span<byte> key)
    {
        using var opened = Authorized(path, false);
        using var file = new FileStream(opened.Handle, FileAccess.Read, bufferSize: 1);
        if (key.Length != 32 || file.Length != key.Length) throw new IOException("Invalid recovery key length.");
        if (OperatingSystem.IsWindows())
        {
            RequirePrivateAcl(file);
            file.ReadExactly(key);
            RequirePrivateAcl(file);
        }
        else
        {
            var before = PrivateStat(file);
            file.ReadExactly(key);
            var after = PrivateStat(file);
            if (before.ChangeSeconds != after.ChangeSeconds || before.ChangeNanos != after.ChangeNanos)
                throw new IOException("Recovery key changed.");
        }
        if (file.ReadByte() != -1 || file.Length != key.Length || Identify(path) != opened.Stamp)
            throw new IOException("Recovery key binding changed.");
    }

    [SupportedOSPlatform("windows")]
    private static void RequirePrivateAcl(FileStream file)
    {
        using var caller = WindowsIdentity.GetCurrent();
        var account = caller.User ?? throw new UnauthorizedAccessException();
        var reader = account;
        if (account.IsWellKnown(WellKnownSidType.LocalServiceSid))
        {
            // A shared LocalService grant would also expose keys to unrelated services.
            reader = (SecurityIdentifier)new NTAccount("NT SERVICE", "RelaxKonOSServer").Translate(typeof(SecurityIdentifier));
            if (!new WindowsPrincipal(caller).IsInRole(reader)) throw new UnauthorizedAccessException();
        }
        bool Trusted(SecurityIdentifier sid) => sid == reader || sid.IsWellKnown(WellKnownSidType.LocalSystemSid)
            || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
        var descriptor = new RawSecurityDescriptor(file.GetAccessControl().GetSecurityDescriptorBinaryForm(), 0);
        if (descriptor.Owner == null || !Trusted(descriptor.Owner) || descriptor.DiscretionaryAcl is not { Count: > 0 } acl)
            throw new UnauthorizedAccessException();
        foreach (GenericAce entry in acl)
        {
            if (entry is not CommonAce { IsCallback: false } ace ||
                ace.AceQualifier != AceQualifier.AccessDenied &&
                (ace.AceQualifier != AceQualifier.AccessAllowed || !Trusted(ace.SecurityIdentifier)))
                throw new UnauthorizedAccessException();
        }
    }

    private static Stat PrivateStat(FileStream file)
    {
        const uint mask = 0x8f; // type, mode, links, uid, change time
        if (statx(file.SafeFileHandle, "", 0x1000, mask, out var info) != 0 || (info.Mask & mask) != mask ||
            info.Links != 1 || info.Uid != geteuid() || info.Mode is not (0x8100 or 0x8180))
            throw new UnauthorizedAccessException();
        return info;
    }

    [DllImport("libc")] private static extern uint geteuid();
}

using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace RelaxKonOS.Server.Startup;

[SupportedOSPlatform("windows")]
internal static class WindowsMachinePolicy
{
    // The callers supply fixed machine paths. An absent value disables the
    // optional policy. Access errors and untrusted sources must never do so.
    internal static T? Read<T>(string path, string name, RegistryValueKind kind) where T : class
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(path, RegistryKeyPermissionCheck.ReadSubTree, RegistryRights.ReadKey);
        return key is null ? null : Read<T>(key, name, kind);
    }

    internal static T? Read<T>(RegistryKey key, string name, RegistryValueKind kind) where T : class
    {
        const AccessControlSections sections = AccessControlSections.Access | AccessControlSections.Owner;
        if (!Trusted(key.GetAccessControl(sections))) throw new InvalidDataException();
        if (!key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase)) return null;
        if (key.GetValueKind(name) != kind ||
            key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not T value ||
            key.GetValueKind(name) != kind || !Trusted(key.GetAccessControl(sections)))
            throw new InvalidDataException();
        return value;
    }

    internal static bool Trusted(RegistrySecurity acl)
    {
        static bool Administrator(SecurityIdentifier sid) => sid.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
            sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
            sid.Value == "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"; // TrustedInstaller
        if (acl.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !Administrator(owner)) return false;
        var descriptor = new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(), 0);
        if (descriptor.DiscretionaryAcl == null) return false;
        foreach (GenericAce ace in descriptor.DiscretionaryAcl)
        {
            if ((ace.AceFlags & AceFlags.InheritOnly) != 0) continue;
            if (ace is not CommonAce rule || rule.IsCallback) return false;
            if (rule.AceQualifier == AceQualifier.AccessDenied) continue;
            if (rule.AceQualifier != AceQualifier.AccessAllowed ||
                (rule.AccessMask & ~(int)RegistryRights.ReadKey) != 0 && !Administrator(rule.SecurityIdentifier))
                return false;
        }
        return true;
    }
}

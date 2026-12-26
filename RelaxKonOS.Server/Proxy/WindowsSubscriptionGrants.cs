using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace RelaxKonOS.Server.Proxy;

// Machine policy is outside the operator-writable profile and subscription stores.
// Only the value contents are used, never registry paths supplied by a client.
[SupportedOSPlatform("windows")]
internal static class WindowsSubscriptionGrants
{
    private const string Policy = @"SOFTWARE\Policies\RelaxKonOS";
    private const string Value = "SubscriptionRefresh";

    internal static Guid[] Read()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(Policy, RegistryKeyPermissionCheck.ReadSubTree, RegistryRights.ReadKey);
        if (key == null || !key.GetValueNames().Contains(Value, StringComparer.OrdinalIgnoreCase)) return [];
        if (key.GetValueKind(Value) != RegistryValueKind.String ||
            !Trusted(key.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner)) ||
            key.GetValue(Value, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string json ||
            Encoding.UTF8.GetByteCount(json) is 0 or > 4096)
            throw new InvalidDataException();
        return SubscriptionSchedule.Parse(Encoding.UTF8.GetBytes(json));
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

using System.Runtime.Versioning;
using RelaxKonOS.Server.Startup;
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
        var json = WindowsMachinePolicy.Read<string>(Policy, Value, RegistryValueKind.String);
        if (json is null) return [];
        if (Encoding.UTF8.GetByteCount(json) is 0 or > 4096) throw new InvalidDataException();
        return SubscriptionSchedule.Parse(Encoding.UTF8.GetBytes(json));
    }
}

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Microsoft.Win32;
using RelaxKonOS.Protocol.Firewall;

namespace RelaxKonOS.PrivilegedHelper;

// CIM leaves IsNegated unset even for simple rules. Resolve the positive
// predicate only when the *entire* local definition is independently known.
[SupportedOSPlatform("windows")]
internal static class WindowsFirewallLocalRule
{
    internal const string Store = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";
    internal const string Prefix = "RelaxKonOS-Rule-";
    internal static bool ValidId(string id) => id.StartsWith(Prefix, StringComparison.Ordinal) &&
        Guid.TryParseExact(id.AsSpan(Prefix.Length), "N", out var value) && value != Guid.Empty && id == Prefix + value.ToString("N");

    internal static bool Address(string value) => IPAddress.TryParse(value, out var address) &&
        address.AddressFamily == AddressFamily.InterNetwork && address.ToString() == value &&
        address.GetAddressBytes()[0] is > 0 and < 224 and not 127;

    internal static string Definition(string action, string source, string port) =>
        $"v2.33|Action={action switch { "allow" => "Allow", "deny" => "Block", _ => throw new InvalidDataException() }}" +
        $"|Active=TRUE|Dir=In|Protocol=6|LPort={port}|RA4={source}|Name=RelaxKonOS TCP {port}|";

    internal static WindowsNativeRule Resolve(WindowsNativeRule row)
    {
        if (!ValidId(row.Id)) return row;
        using var store = Registry.LocalMachine.OpenSubKey(Store);
        return store?.GetValue(row.Id, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string native &&
            store.GetValueKind(row.Id) == RegistryValueKind.String ? Resolve(row, native) : row;
    }

    internal static WindowsNativeRule Resolve(WindowsNativeRule row, string native)
    {
        if (!Matches(row, native)) return row;
        return row with
        {
            Application = row.Application! with { Negated = false }, Service = row.Service! with { Negated = false },
            Ports = row.Ports! with { Negated = false }, Addresses = row.Addresses! with { Negated = false },
            Interfaces = row.Interfaces! with { Negated = false }, InterfaceType = row.InterfaceType! with { Negated = false }
        };
    }

    internal static bool Matches(WindowsNativeRule row, string native)
    {
        if (!ValidId(row.Id) || row is not
            {
                Store: "PersistentStore", StoreType: 1, DuplicateId: false, Action: 2 or 4, Direction: 1, Enabled: 1, Profiles: 0,
                Application: { Program: null, Package: null, Negated: not true },
                Service: { Service: null, Negated: not true },
                Ports: { Protocol: "TCP", Local: [var port], Remote: ["Any"], Icmp: null or [], DynamicTransport: 0, Negated: not true },
                Addresses: { Local: ["Any"], Remote: [var source], Negated: not true },
                Interfaces: { Aliases: ["Any"], Negated: not true },
                InterfaceType: { Types: 0, Negated: not true }
            } || !Address(source) || !ushort.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
            number < 1024 || number.ToString(CultureInfo.InvariantCulture) != port || row.DisplayName != "RelaxKonOS TCP " + port ||
            native != Definition(row.Action == 2 ? "allow" : "deny", source, port)) return false;
        return true;
    }
}

namespace RelaxKonOS.Protocol.Firewall;

// Helper evidence only. A missing filter is unknown, never a wildcard.
[Flags]
public enum WindowsFilterSources
{
    None = 0, Application = 1, Service = 2, Port = 4, Address = 8, Interface = 16, InterfaceType = 32,
    All = Application | Service | Port | Address | Interface | InterfaceType
}

public sealed record WindowsFirewallSnapshot(WindowsPolicyProfile[]? Profiles, WindowsNativeRule[] Rules,
    WindowsFilterSources ReadFilters, WindowsFilterSources DeniedFilters);

public sealed record WindowsPolicyProfile(string Id, ushort? Enabled, ushort? Incoming, ushort? Outgoing,
    ushort? AllowLocalRules, ushort? AllowInboundRules, string[]? ExcludedInterfaces);

public sealed record WindowsNativeRule(string Id, string? DisplayName, string? Store, ushort? StoreType,
    ushort? Enabled, ushort? Action, ushort? Direction, ushort? Profiles, bool DuplicateId,
    WindowsApplicationFilter? Application, WindowsServiceFilter? Service, WindowsPortFilter? Ports,
    WindowsAddressFilter? Addresses, WindowsInterfaceFilter? Interfaces, WindowsInterfaceTypeFilter? InterfaceType);

public sealed record WindowsApplicationFilter(string? Program, string? Package, bool? Negated);
public sealed record WindowsServiceFilter(string? Service, bool? Negated);
public sealed record WindowsPortFilter(string? Protocol, string[]? Local, string[]? Remote, string[]? Icmp,
    uint? DynamicTransport, bool? Negated);
public sealed record WindowsAddressFilter(string[]? Local, string[]? Remote, bool? Negated);
public sealed record WindowsInterfaceFilter(string[]? Aliases, bool? Negated);
public sealed record WindowsInterfaceTypeFilter(uint? Types, bool? Negated);

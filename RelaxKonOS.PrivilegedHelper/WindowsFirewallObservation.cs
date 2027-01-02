using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using RelaxKonOS.Protocol.Firewall;

namespace RelaxKonOS.PrivilegedHelper;

[SupportedOSPlatform("windows")]
internal static class WindowsFirewallObservation
{
    private const int MaxRows = 16384;

    internal static WindowsFirewallSnapshot Read()
    {
        var scope = new ManagementScope(@"\\.\root\StandardCimv2");
        scope.Connect();
        var unresolvedAddresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rules = Query(scope, "MSFT_NetFirewallRule", r =>
        {
            var id = Id(r);
            // Dynamic keywords live on the rule, outside the address filter.
            // Never publish the static part as the entire remote scope.
            if (!StaticRemoteScope(r)) unresolvedAddresses.Add(id);
            return new WindowsNativeRule(id, DisplayName(r["DisplayName"] as string),
                Text(r, "PolicyStoreSource"), r["PolicyStoreSourceType"] as ushort?, r["Enabled"] as ushort?,
                r["Action"] as ushort?, r["Direction"] as ushort?, r["Profiles"] as ushort?, false,
                null, null, null, null, null, null);
        });

        var profiles = Optional(scope, "MSFT_NetFirewallProfile", r => new WindowsPolicyProfile(
            // InstanceID includes a provider prefix. Name identifies the Windows network profile.
            Text(r, "Name") is { Length: > 0 } name && !string.IsNullOrWhiteSpace(name) ? name : throw new InvalidDataException(),
            r["Enabled"] as ushort?, r["DefaultInboundAction"] as ushort?, r["DefaultOutboundAction"] as ushort?,
            r["AllowLocalFirewallRules"] as ushort?, r["AllowInboundRules"] as ushort?, Values(r, "DisabledInterfaceAliases")), out _);
        WindowsFilterSources available = WindowsFilterSources.None, denied = WindowsFilterSources.None;
        var apps = Filters(scope, ref available, ref denied, WindowsFilterSources.Application, "MSFT_NetApplicationFilter", r =>
            new WindowsApplicationFilter(Text(r, "AppPath"), Text(r, "Package"), r["IsNegated"] as bool?));
        var services = Filters(scope, ref available, ref denied, WindowsFilterSources.Service, "MSFT_NetServiceFilter", r =>
            new WindowsServiceFilter(Text(r, "ServiceName"), r["IsNegated"] as bool?));
        var ports = Filters(scope, ref available, ref denied, WindowsFilterSources.Port, "MSFT_NetProtocolPortFilter", r => new WindowsPortFilter(Text(r, "Protocol"),
            Scope(r, "LocalPort"), Scope(r, "RemotePort"), Values(r, "IcmpType"),
            r["DynamicTransport"] as uint?, r["IsNegated"] as bool?));
        var addresses = Filters(scope, ref available, ref denied, WindowsFilterSources.Address, "MSFT_NetAddressFilter", r =>
            new WindowsAddressFilter(Scope(r, "LocalAddress"), Scope(r, "RemoteAddress"), r["IsNegated"] as bool?));
        var interfaces = Filters(scope, ref available, ref denied, WindowsFilterSources.Interface, "MSFT_NetInterfaceFilter", r =>
            new WindowsInterfaceFilter(Scope(r, "InterfaceAlias"), r["IsNegated"] as bool?));
        var types = Filters(scope, ref available, ref denied, WindowsFilterSources.InterfaceType, "MSFT_NetInterfaceTypeFilter", r =>
            new WindowsInterfaceTypeFilter(r["InterfaceType"] as uint?, r["IsNegated"] as bool?));

        return new(profiles?.OrderBy(p => p.Id, StringComparer.Ordinal).ToArray(),
            Join(rules, id => new(apps.GetValueOrDefault(id), services.GetValueOrDefault(id),
                ports.GetValueOrDefault(id), unresolvedAddresses.Contains(id) ? null : addresses.GetValueOrDefault(id),
                interfaces.GetValueOrDefault(id),
                types.GetValueOrDefault(id))).Select(WindowsFirewallLocalRule.Resolve).ToArray(), available, denied);
    }

    internal sealed record RuleFilters(WindowsApplicationFilter? Application, WindowsServiceFilter? Service,
        WindowsPortFilter? Ports, WindowsAddressFilter? Addresses, WindowsInterfaceFilter? Interfaces,
        WindowsInterfaceTypeFilter? InterfaceType);

    internal static WindowsNativeRule[] Join(IEnumerable<WindowsNativeRule> rules, Func<string, RuleFilters> find)
    {
        var result = new List<WindowsNativeRule>();
        foreach (var group in rules.GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() != 1)
            {
                result.AddRange(group.Select(row => row with { DuplicateId = true }));
                continue;
            }
            var filters = find(group.Key);
            result.Add(group.Single() with { Application = filters.Application, Service = filters.Service,
                Addresses = filters.Addresses, Ports = filters.Ports, Interfaces = filters.Interfaces,
                InterfaceType = filters.InterfaceType });
        }
        return result.OrderBy(r => r.Id, StringComparer.Ordinal).ToArray();
    }

    private static Dictionary<string, T> Filters<T>(ManagementScope scope, ref WindowsFilterSources available,
        ref WindowsFilterSources denied, WindowsFilterSources source, string table, Func<ManagementObject, T> project) where T : class
    {
        var rows = Optional(scope, table, row => (Id: Id(row), Value: project(row)), out var accessDenied);
        if (accessDenied) denied |= source;
        if (rows == null) return new(StringComparer.OrdinalIgnoreCase);
        available |= source;
        return rows
            .GroupBy(f => f.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single().Value, StringComparer.OrdinalIgnoreCase);
    }

    private static T[]? Optional<T>(ManagementScope scope, string table, Func<ManagementObject, T> project,
        out bool accessDenied)
    {
        accessDenied = false;
        try { return Query(scope, table, project); }
        catch (Exception error) when (error is ManagementException or UnauthorizedAccessException or COMException
            or InvalidDataException or TimeoutException)
        {
            accessDenied = error is UnauthorizedAccessException or ManagementException { ErrorCode: ManagementStatus.AccessDenied }
                or COMException { HResult: unchecked((int)0x80070005) or unchecked((int)0x80041003) };
            return null;
        }
    }

    private static T[] Query<T>(ManagementScope scope, string table, Func<ManagementObject, T> project)
    {
        using var search = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM " + table),
            new System.Management.EnumerationOptions { Rewindable = false, Timeout = TimeSpan.FromSeconds(5) });
        using var rows = search.Get();
        var result = new List<T>();
        foreach (ManagementObject row in rows)
        {
            using (row)
            {
                if (result.Count >= MaxRows) throw new InvalidDataException();
                result.Add(project(row));
            }
        }
        return result.ToArray();
    }

    // Display text is not an identity. A broken localized name must not hide unrelated rules.
    internal static string? DisplayName(string? value) =>
        value is { Length: > 0 and <= 4096 } && !value.Any(char.IsControl) ? value : null;

    private static string Id(ManagementObject row) =>
        Text(row, "InstanceID") is { } id && !string.IsNullOrWhiteSpace(id) ? id : throw new InvalidDataException();

    private static string? Text(ManagementObject row, string name) =>
        row[name] is string s ? Bounded(s) : null;

    private static string Bounded(string s) =>
        s.Length <= 4096 && !s.Any(char.IsControl) ? s : throw new InvalidDataException();

    private static bool StaticRemoteScope(ManagementObject row)
    {
        try
        {
            var property = row.Properties["RemoteDynamicKeywordAddresses"];
            return property is { Type: CimType.String, IsArray: true, Value: null or string[] { Length: 0 } };
        }
        catch (ManagementException e) when (e.ErrorCode == ManagementStatus.NotFound) { return false; }
    }

    // NetSecurity projects a null string array on these specific filter members as Any.
    // A failed query, missing property or missing join must never go through this conversion.
    private static string[] Scope(ManagementObject row, string name)
    {
        var property = row.Properties[name];
        return FilterRange(property.Type == CimType.String && property.IsArray, property.Value);
    }

    internal static string[] FilterRange(bool stringArray, object? value)
    {
        if (!stringArray) throw new InvalidDataException();
        if (value == null) return ["Any"];
        if (value is not string[] { Length: > 0 and <= 1024 } values || values.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException();
        return values.Select(Bounded).Order(StringComparer.Ordinal).ToArray();
    }

    private static string[]? Values(ManagementObject row, string name) =>
        row[name] is string[] values ? values.Length <= 1024
            ? values.Select(Bounded).Order(StringComparer.Ordinal).ToArray() : throw new InvalidDataException() : null;
}

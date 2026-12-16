using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Registry;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.Registry;

/// <summary>Only schema-owned, genuinely absent roots can be projected at revision zero.</summary>
internal static class RegistrySettingsReader
{
    public static RegistryEntry? Read(IRegistryRepository registry, Guid user, RegistryScope scope, Guid scopeId, string root)
    {
        const string name = WorkspaceConfigurationRegistry.DefaultValueName;
        if (RegistrySchema.Find(scope, root, name) is null) return null;
        var stored = registry.Find(user, scope, scopeId, root, name);
        if (stored is null)
        {
            var defaults = RegistryConfigurationFields.Defaults(root)
                ?? throw new InvalidOperationException("Missing registry schema defaults.");
            return new RegistryEntry
            {
                UserId = user, Scope = scope, ScopeId = scopeId, Path = root, Name = name,
                ValueType = RegistryValueType.Json, Revision = 0,
                ValueJson = JsonSerializer.Serialize(defaults, RelaxKonOsJsonOptions.Default),
            };
        }
        if (stored.Revision <= 0 || stored.ValueType != RegistryValueType.Json) return null;
        try
        {
            return RegistryConfigurationFields.Normalize(root, stored.ValueJson) is null ? null : stored;
        }
        catch (JsonException) { return null; }
    }

    public static IEnumerable<RegistryKeyDto> Children(RegistryScope scope, string path)
    {
        var prefix = path + "\\";
        return RegistrySchema.Definitions
            .Where(item => item.Scope == scope && item.Path.StartsWith(prefix, StringComparison.Ordinal))
            .Select(item => new RegistryKeyDto(scope, prefix + item.Path[prefix.Length..].Split('\\')[0]));
    }
}

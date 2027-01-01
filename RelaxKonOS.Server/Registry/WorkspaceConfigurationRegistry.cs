using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Registry;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.Registry;

/// <summary>Workspace presentation settings live exclusively in the configuration registry.</summary>
public static class WorkspaceConfigurationRegistry
{
    public const string TerminalPath = "Workspace\\Terminal";
    public const string DesktopPath = "Workspace\\Desktop";
    public const string DesktopDisplayPath = DesktopPath + "\\desktopDisplay";
    public const string ExplorerPath = "Workspace\\Explorer";
    public const int ExplorerSchemaVersion = 3;
    public static object ExplorerDefaults => new Dictionary<string, object> { ["SortField"] = 0, ["SortDescending"] = false, ["ShowHiddenFiles"] = false, ["IsCompactView"] = false, ["ViewMode"] = 0, ["FileListCacheEnabled"] = false };
    public const string BrowserPath = "Workspace\\Browser";
    public const string WindowManagerPath = "Workspace\\WindowManager";
    public const string DefaultValueName = "(Default)";

    public static T Read<T>(IRegistryRepository registry, Workspace workspace, string path)
    {
        var entry = RegistrySettingsReader.Read(registry, workspace.UserId, RegistryScope.Workspace, workspace.Id, path)
            ?? throw new InvalidDataException("Invalid workspace settings.");
        return JsonSerializer.Deserialize<T>(entry.ValueJson, RelaxKonOsJsonOptions.Default)
            ?? throw new InvalidDataException("Invalid workspace settings.");
    }

    public static void Write<T>(Action requireControl, IRegistryRepository registry, Workspace workspace, string path, T value, string updatedBy)
    {
        registry.Upsert(requireControl, new RegistryEntry
        {
            UserId = workspace.UserId, Scope = RegistryScope.Workspace, ScopeId = workspace.Id,
            Path = path, Name = DefaultValueName, ValueType = RegistryValueType.Json,
            ValueJson = JsonSerializer.Serialize(value, RelaxKonOsJsonOptions.Default),
            DesiredUpdatedAt = DateTimeOffset.UtcNow, DesiredUpdatedBy = updatedBy,
        });
    }
}

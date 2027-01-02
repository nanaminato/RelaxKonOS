using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Browser;

namespace RelaxKonOS.Settings.Contracts;

public interface ISettingsInstalledAppsSource
{
    IReadOnlyList<ApplicationInfo> Registered { get; }
    event EventHandler? RegistryChanged;
    bool Launch(AppId id);
    bool CanUninstall(AppId id);
    Task<bool> UninstallAsync(AppId id);
    Task<BrowserSettingsDto> GetBrowserSettingsAsync();
    Task<BrowserSettingsDto> SaveBrowserSettingsAsync(BrowserSettingsDto settings);
}

public interface ISettingsInstalledAppsEditor : IAppsPage, IDisposable
{
    Func<ApplicationInfo, Task>? RequestPermissionEditorAsync { get; set; }
    Action<string>? RequestDetailsNavigation { get; set; }
    Action? RequestApplicationsNavigation { get; set; }
    Func<ApplicationInfo, Task<bool>>? RequestUninstallConfirmationAsync { get; set; }
    Func<ApplicationInfo, Func<bool>, Task<SettingsAppDataClearResult?>>? RequestClearDataAsync { get; set; }
    bool SelectApplication(string appId);
    void SelectList();
    Task EditSelectedPermissionsAsync();
    Task OpenPermissionsAsync(string appId);
}

public sealed record SettingsAppDataClearResult(bool PermissionDecisionsCleared, bool ServerDataCleared);

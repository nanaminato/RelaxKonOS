using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Runtime;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.Client.Apps.Settings;

internal sealed class SettingsInstalledAppsSource(ApplicationManager apps, DeveloperPackageManager packages, IBrowserData browser)
    : ISettingsInstalledAppsSource
{
    public IReadOnlyList<ApplicationInfo> Registered => apps.Registered.ToArray();
    public event EventHandler? RegistryChanged
    {
        add => apps.RegistryChanged += value;
        remove => apps.RegistryChanged -= value;
    }

    public bool Launch(AppId id) => apps.Launch(id);
    public bool CanUninstall(AppId id) => !id.Value.StartsWith("relaxkonos.", StringComparison.Ordinal)
        && packages.FindInstalled(id.Value) is not null;
    public Task<bool> UninstallAsync(AppId id) => CanUninstall(id) ? packages.UninstallAsync(id.Value) : Task.FromResult(false);
    public Task<BrowserSettingsDto> GetBrowserSettingsAsync() => browser.GetSettingsAsync();
    public Task<BrowserSettingsDto> SaveBrowserSettingsAsync(BrowserSettingsDto settings) => browser.SaveSettingsAsync(settings);
}

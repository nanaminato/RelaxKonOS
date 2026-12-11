using RelaxKonOS.Client.Services;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.Client.Apps.Settings.ViewModels;

public sealed class AppsPageViewModel(ShellSettings settings, ISettingsPageContentFactory pages,
    ISettingsInstalledAppsSource source, LocalizationService localization) : SettingsPageViewModel(settings, null)
{
    public ISettingsInstalledAppsEditor Editor { get; } = pages.CreateInstalledApps(source, localization, localization.Get);
    public override string Route => "apps";
    public override string DisplayNameKey => "settings.page.applications";
    public override string DisplayName => "Applications";
    public override object Presentation => Editor;

    protected override void DisposeCore() => Editor.Dispose();
}

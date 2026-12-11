using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.Client.Apps.Settings.ViewModels;

public sealed class AccessibilityPageViewModel : SettingsPageViewModel
{
    public AccessibilityPageViewModel(ShellSettings settings, DesktopDevicePreferences preferences, ISettingsPageContentFactory pages)
        : base(settings, null)
    {
        Content = pages.CreateAccessibility(preferences, T);
    }

    public override string Route => "accessibility";
    public override string DisplayNameKey => "settings.page.accessibility";
    public override string DisplayName => "Accessibility";
    public ISettingsDevicePageContent Content { get; }
    public override object Presentation => Content;

    protected override void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs e)
    {
        Content.RefreshLanguage();
        base.OnLanguageChanged(sender, e);
    }

    protected override void DisposeCore() => Content.Dispose();
}

public sealed class DailySettingsPageViewModel : SettingsPageViewModel
{
    public DailySettingsPageViewModel(ShellSettings settings, DesktopDevicePreferences preferences, ISettingsPageContentFactory pages,
        DesktopDevicePreferences? sshPreferences = null) : base(settings, null)
    {
        Content = pages.CreateDailySettings(preferences, sshPreferences, T);
    }

    public override string Route => "system/preferences";
    public override string DisplayNameKey => "settings.page.daily";
    public override string DisplayName => "Notifications and startup";
    public ISettingsDevicePageContent Content { get; }
    public override object Presentation => Content;

    protected override void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs e)
    {
        Content.RefreshLanguage();
        base.OnLanguageChanged(sender, e);
    }

    protected override void DisposeCore() => Content.Dispose();
}

using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.Client.Apps.Settings.ViewModels;

public sealed class AboutPageViewModel(ShellSettings settings, LocalizationService localization, ISettingsPageContentFactory pages)
    : SettingsPageViewModel(settings, save: null)
{
    public override string Route => "about";
    public override string DisplayNameKey => "settings.page.about";
    public override string DisplayName => "About RelaxKonOS";

    public ISettingsAboutContent Content { get; } = pages.CreateAbout(key => localization.Get(key, key));
    public override object Presentation => Content;

    protected override void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs e)
    {
        Content.RefreshLanguage();
        base.OnLanguageChanged(sender, e);
    }
}

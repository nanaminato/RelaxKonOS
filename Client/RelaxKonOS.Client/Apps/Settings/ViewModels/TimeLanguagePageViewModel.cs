using RelaxKonOS.Client.Services;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.Client.Apps.Settings.ViewModels;

public sealed class TimeLanguagePageViewModel : SettingsPageViewModel
{
    public TimeLanguagePageViewModel(ShellSettings settings, LocalizationService localization,
        ISettingsPageContentFactory pages, Action? save, HostTimeEditorViewModel hostTime) : base(settings, save)
    {
        HostTime = hostTime;
        Editor = pages.CreateTimeLanguage(new SettingsTimeLanguageSource(settings, localization),
            localization, localization.Get, Save, hostTime);
    }

    public ISettingsTimeLanguageEditor Editor { get; }
    public HostTimeEditorViewModel HostTime { get; }
    public override string Route => "time-language";
    public override string DisplayNameKey => "settings.page.time_language";
    public override string DisplayName => "Time & language";
    public override object Presentation => Editor;

    protected override void DisposeCore()
    {
        Editor.Dispose();
        HostTime.Dispose();
    }
}

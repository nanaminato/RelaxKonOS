using System.ComponentModel;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Diagnostics;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.Client.Apps.Settings;

internal sealed class SettingsTimeLanguageSource(ShellSettings settings, LocalizationService localization)
    : ISettingsTimeLanguageSource
{
    public string TimeFormat { get => settings.TimeFormat; set => settings.TimeFormat = value; }
    public string DateFormat { get => settings.DateFormat; set => settings.DateFormat = value; }
    public string Language { get => settings.Language; set => settings.Language = value; }
    public string Region { get => settings.Region; set => settings.Region = value; }
    public IReadOnlyList<SystemLanguageOption> AvailableLanguages => localization.AvailableLanguages;

    public event PropertyChangedEventHandler? PropertyChanged
    {
        add => settings.PropertyChanged += value;
        remove => settings.PropertyChanged -= value;
    }

    public void RecordLanguageInteraction(string stage, string? requested)
    {
        object detail = stage switch
        {
            "selection.options.rebuild" => new { requested, effective = localization.CurrentLanguage },
            "selection.language" => new { previous = Language, requested },
            "selection.completed" => new { requested, actual = Language, effective = localization.CurrentLanguage },
            _ => new { requested, actual = Language },
        };
        LanguageSwitchDiagnostics.Record(stage, detail);
    }
}

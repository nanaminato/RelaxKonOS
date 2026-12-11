using System.ComponentModel;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.Settings.Contracts;

public interface ISettingsTimeLanguageSource : INotifyPropertyChanged
{
    string TimeFormat { get; set; }
    string DateFormat { get; set; }
    string Language { get; set; }
    string Region { get; set; }
    IReadOnlyList<SystemLanguageOption> AvailableLanguages { get; }
    void RecordLanguageInteraction(string stage, string? requested);
}

public interface ISettingsTimeLanguageEditor : ITimeLanguagePage, IDisposable
{
}

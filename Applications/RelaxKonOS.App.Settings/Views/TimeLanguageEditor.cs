using System.Windows.Input;
using RelaxKonOS.AppSDK;
using CommunityToolkit.Mvvm.Input;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;

/// <summary>Workspace display formats and a separate, explicitly targeted remote host time editor.</summary>
internal sealed partial class TimeLanguageEditor : ObservableObject, ISettingsTimeLanguageEditor
{
    private readonly ISettingsTimeLanguageSource _source;
    private readonly ISystemLanguage _language;
    private readonly Func<string, string, string> _localize;
    private readonly Action _save;
    private bool _refreshingLanguageOptions;
    private bool _disposed;

    public TimeLanguageEditor(ISettingsTimeLanguageSource source, ISystemLanguage language,
        Func<string, string, string> localize, Action save, IHostTimeEditor hostTime)
    {
        _source = source;
        _language = language;
        _localize = localize;
        _save = save;
        HostTime = hostTime;
        LanguageOptions = BuildLanguageOptions();
        _source.PropertyChanged += OnSettingsChanged;
        _language.LanguageChanged += OnLanguageChanged;
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.PropertyName)) OnPropertyChanged(e.PropertyName);
        if (e.PropertyName is nameof(TimeFormat) or nameof(DateFormat)) ResetTimeFormatsCommand.NotifyCanExecuteChanged();
        if (e.PropertyName is nameof(TimeFormat) or nameof(Language)) OnPropertyChanged(nameof(TimeSample));
        if (e.PropertyName is nameof(DateFormat) or nameof(Language)) OnPropertyChanged(nameof(DateSample));
        if (e.PropertyName == nameof(Language)) OnPropertyChanged(nameof(SelectedLanguage));
    }

    private void OnLanguageChanged(object? sender, RelaxKonOS.AppSDK.SystemLanguageChangedEventArgs e)
    {
        // Let the active TwoWay selection write finish before replacing its ItemsSource.
        // Otherwise the control can replay the previous item or lose the new selection.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            _source.RecordLanguageInteraction("selection.options.rebuild", Language);
            _refreshingLanguageOptions = true;
            try
            {
                LanguageOptions = BuildLanguageOptions();
                OnPropertyChanged(string.Empty);
                OnPropertyChanged(nameof(SelectedLanguage));
                OnPropertyChanged(nameof(Labels));
            }
            finally { _refreshingLanguageOptions = false; }
        });
    }


    public Func<string, string> Labels => key => _localize(key, key);
    IReadOnlyList<string> ITimeLanguagePage.TimeFormats => TimeFormats;
    IReadOnlyList<string> ITimeLanguagePage.DateFormats => DateFormats;
    IReadOnlyList<string> ITimeLanguagePage.Regions => Regions;
    IHostTimeEditor ITimeLanguagePage.HostTime => HostTime;
    ICommand ITimeLanguagePage.ResetTimeFormatsCommand => ResetTimeFormatsCommand;

    public static IReadOnlyList<string> TimeFormats { get; } = new[] { "24h", "12h" };

    public static IReadOnlyList<string> DateFormats { get; } = new[]
    {
        "yyyy/M/d",
        "yyyy-MM-dd",
        "M/d/yyyy",
        "dddd, M/d",
    };

    public IReadOnlyList<SystemLanguageOption> LanguageOptions { get; private set; }

    public static IReadOnlyList<string> Regions { get; } = new[] { "zh-CN", "en-US", "ja-JP" };

    public string TimeFormat
    {
        get => _source.TimeFormat;
        set
        {
            if (value == _source.TimeFormat || !TimeFormats.Contains(value)) return;
            _source.TimeFormat = value;
            _save();
        }
    }

    public string DateFormat
    {
        get => _source.DateFormat;
        set
        {
            if (value == _source.DateFormat || !DateFormats.Contains(value)) return;
            _source.DateFormat = value;
            _save();
        }
    }

    public string Language
    {
        get => _source.Language;
        set
        {
            _source.RecordLanguageInteraction("selection.language", value);
            _source.Language = value;
            _save();
            _source.RecordLanguageInteraction("selection.completed", value);
        }
    }

    public SystemLanguageOption? SelectedLanguage
    {
        get => LanguageOptions.FirstOrDefault(option => string.Equals(option.Culture, Language, StringComparison.OrdinalIgnoreCase));
        set
        {
            _source.RecordLanguageInteraction("selection.item", value?.Culture);
            if (_refreshingLanguageOptions)
            {
                _source.RecordLanguageInteraction("selection.item.ignored_refresh", value?.Culture);
                return;
            }
            if (value is not null && !string.Equals(value.Culture, Language, StringComparison.OrdinalIgnoreCase))
                Language = value.Culture;
        }
    }

    public string Region
    {
        get => _source.Region;
        set
        {
            if (value == _source.Region || !Regions.Contains(value)) return;
            _source.Region = value;
            _save();
        }
    }

    public IHostTimeEditor HostTime { get; }

    public void Dispose()
    {
        _disposed = true;
        _source.PropertyChanged -= OnSettingsChanged;
        _language.LanguageChanged -= OnLanguageChanged;
    }

    public string TimeSample => FormatTime(DateTime.Now);
    public string DateSample => FormatDate(DateTime.Now);

    private string FormatTime(DateTime t)
    {
        var culture = SafeCulture(_language.CurrentLanguage);
        var fmt = TimeFormat == "12h" ? "h:mm tt" : "HH:mm";
        return t.ToString(fmt, culture);
    }

    private string FormatDate(DateTime t)
        => t.ToString(string.IsNullOrWhiteSpace(DateFormat) ? "yyyy/M/d" : DateFormat, SafeCulture(_language.CurrentLanguage));

    private IReadOnlyList<SystemLanguageOption> BuildLanguageOptions() =>
    [
        new SystemLanguageOption(WorkspacePreferencesDto.LanguageFollowSystem,
            _localize("settings.language.follow_system", "Follow system")),
        .. _source.AvailableLanguages,
    ];

    private bool CanResetTimeFormats => TimeFormat != WorkspacePreferencesDto.Default.TimeFormat
        || DateFormat != WorkspacePreferencesDto.Default.DateFormat;

    [RelayCommand(CanExecute = nameof(CanResetTimeFormats))]
    private void ResetTimeFormats()
    {
        if (!CanResetTimeFormats) return;
        _source.TimeFormat = WorkspacePreferencesDto.Default.TimeFormat;
        _source.DateFormat = WorkspacePreferencesDto.Default.DateFormat;
        _save();
    }

    private static CultureInfo SafeCulture(string name)
    {
        try { return CultureInfo.GetCultureInfo(name); }
        catch { return CultureInfo.InvariantCulture; }
    }
}

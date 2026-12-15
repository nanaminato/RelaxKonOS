using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;

public sealed partial class DefaultAppsPageContent(Action save, Func<string, string> labels) : ObservableObject, ISettingsDefaultAppsContent
{
    private IReadOnlyList<SettingsApplicationOption> _apps = [];
    private DefaultAppMappingDto? _editing;
    public Func<string, string> Labels { get; } = labels;
    public ObservableCollection<DefaultAppMappingDto> Mappings { get; } = [];
    public IReadOnlyList<string> AvailableSchemes { get; private set; } = [];
    public IReadOnlyList<SettingsApplicationOption> CompatibleApps { get; private set; } = [];
    public IEnumerable<MappingRow> Rows => Mappings.Select(mapping => new MappingRow(mapping,
        _apps.FirstOrDefault(app => app.Id == mapping.AppId)?.DisplayName ?? mapping.AppId));
    public sealed record MappingRow(DefaultAppMappingDto Mapping, string Name);

    [ObservableProperty] private string _scheme = "";
    [ObservableProperty] private SettingsApplicationOption? _selectedApp;
    [ObservableProperty] private bool _confirmReset;
    public bool HasMappings => Mappings.Count != 0;
    public bool CanChoose => CompatibleApps.Count != 0 && Hint.Length == 0;
    public bool HasDraft => _editing is not null || !string.IsNullOrEmpty(Scheme);
    public string ApplyLabel => Labels(_editing is null ? "settings.add" : "common.save");
    private string Key => Scheme?.Trim().ToLowerInvariant() ?? "";
    private bool IsExtension => Key.StartsWith('.');
    private bool ValidKey => Key.Length is > 0 and <= 32 && (IsExtension
        ? Key.Length > 1 && Key.LastIndexOf('.') == 0 && !Key.Any(char.IsWhiteSpace) && Key.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        : Uri.CheckSchemeName(Key));

    private DefaultAppMappingDto? Duplicate => Mappings.FirstOrDefault(item =>
        item != _editing && item.Scheme.Equals(Key, StringComparison.OrdinalIgnoreCase));
    public bool CanEditExisting => _editing is null && ValidKey && Duplicate is not null;

    [RelayCommand]
    private void EditExisting()
    {
        if (!ConfirmReset && CanEditExisting && Duplicate is { } mapping) Edit(mapping);
    }

    public string Hint
    {
        get
        {
            if (_editing is null && Mappings.Count >= 64 && !CanEditExisting) return Labels("settings.mapping.limit");
            if (Key.Length == 0) return "";
            if (!ValidKey) return Labels("settings.mapping.invalid");
            if (Duplicate is not null)
                return Labels("settings.mapping.duplicate");
            return CompatibleApps.Count == 0 ? Labels("settings.mapping.unsupported") : "";
        }
    }

    public void RefreshLanguage() => OnPropertyChanged(string.Empty);

    public void SetApplications(IReadOnlyList<SettingsApplicationOption> apps)
    {
        _apps = apps;
        RefreshSchemes();
        OnPropertyChanged(nameof(Rows));
        RefreshChoices(SelectedApp?.Id);
    }

    private void RefreshChoices(string? selected)
    {
        var key = Key;
        CompatibleApps = !ValidKey ? [] : _apps.Where(app =>
            (IsExtension ? app.SupportedFileExtensions : app.SupportedUriSchemes)
            .Contains(key, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (ValidKey && IsExtension && CompatibleApps.Count == 0)
            CompatibleApps = _apps.Where(app => app.SupportsTextFiles).ToArray();
        OnPropertyChanged(nameof(CompatibleApps));
        SelectedApp = CompatibleApps.FirstOrDefault(app => app.Id == selected);
        OnPropertyChanged(nameof(HasDraft));
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(CanChoose));
        OnPropertyChanged(nameof(CanEditExisting));
        OnPropertyChanged(nameof(ApplyLabel));
        ApplyCommand.NotifyCanExecuteChanged();
    }

    partial void OnSchemeChanged(string value) => RefreshChoices(null);
    partial void OnSelectedAppChanged(SettingsApplicationOption? value) => ApplyCommand.NotifyCanExecuteChanged();

    private bool CanApply() => !ConfirmReset && ValidKey && Hint.Length == 0 &&
        SelectedApp is { } app && CompatibleApps.Contains(app) && app.Id.Length is > 0 and <= 128 &&
        (_editing is null || !_editing.Scheme.Equals(Key, StringComparison.OrdinalIgnoreCase) || _editing.AppId != app.Id);

    [RelayCommand(CanExecute = nameof(CanApply))]
    private void Apply()
    {
        if (!CanApply()) return;
        var next = new DefaultAppMappingDto(Key, SelectedApp!.Id);
        if (_editing is null) Mappings.Add(next);
        else Mappings[Mappings.IndexOf(_editing)] = next;
        FinishChange();
    }

    [RelayCommand]
    private void Edit(DefaultAppMappingDto item)
    {
        if (!Mappings.Contains(item)) return;
        _editing = item;
        Scheme = item.Scheme;
        RefreshChoices(item.AppId);
    }

    [RelayCommand]
    private void Cancel()
    {
        _editing = null;
        Scheme = "";
        RefreshChoices(null);
    }

    [RelayCommand]
    private void Remove(DefaultAppMappingDto item)
    {
        if (!Mappings.Remove(item)) return;
        if (_editing == item) Cancel();
        NotifyMappings();
        save();
    }

    [RelayCommand] private void RequestReset() => ConfirmReset = HasMappings;
    [RelayCommand] private void CancelReset() => ConfirmReset = false;
    partial void OnConfirmResetChanged(bool value) => ApplyCommand.NotifyCanExecuteChanged();

    [RelayCommand]
    private void ResetMappings()
    {
        if (!ConfirmReset || !HasMappings) return;
        Mappings.Clear();
        FinishChange();
    }

    private void FinishChange()
    {
        ConfirmReset = false;
        Cancel();
        NotifyMappings();
        save();
    }

    private void RefreshSchemes()
    {
        AvailableSchemes = _apps.SelectMany(app => app.SupportedUriSchemes.Concat(app.SupportedFileExtensions))
            .Concat(Mappings.Select(mapping => mapping.Scheme))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        OnPropertyChanged(nameof(AvailableSchemes));
    }

    private void NotifyMappings()
    {
        RefreshSchemes();
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(HasMappings));
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(CanChoose));
        OnPropertyChanged(nameof(CanEditExisting));
        ApplyCommand.NotifyCanExecuteChanged();
    }

    public void SetMappings(IEnumerable<DefaultAppMappingDto>? mappings)
    {
        ConfirmReset = false;
        Cancel();
        Mappings.Clear();
        foreach (var item in mappings ?? []) Mappings.Add(item);
        NotifyMappings();
    }

    public IReadOnlyList<DefaultAppMappingDto> ToMappings() => Mappings.ToArray();
}

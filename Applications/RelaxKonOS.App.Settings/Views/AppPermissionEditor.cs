using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using RelaxKonOS.AppSDK;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;

public sealed partial class AppPermissionEditor : ObservableObject, ISettingsAppPermissionEditor
{
    private readonly ISystemLanguage _language;
    private readonly Func<string> _appName;
    private readonly Action<bool> _complete;
    private bool _disposed;

    public AppPermissionEditor(string appId, Func<string> appName, ISystemLanguage language, Func<string, string> labels,
        IReadOnlyList<SettingsPermissionGroup> groups, Action<bool> complete)
    {
        AppId = appId;
        _appName = appName;
        _language = language;
        Labels = labels;
        PermissionGroups = groups.Select(group => new AppPermissionCategoryViewModel(group.Name,
            group.Permissions.Select(permission => new AppPermissionChoiceViewModel(permission, labels, () => SaveCommand.NotifyCanExecuteChanged())).ToArray())).ToArray();
        _complete = complete;
        _language.LanguageChanged += OnLanguageChanged;
    }

    public string AppId { get; }
    public string AppName => _appName();
    public Func<string, string> Labels { get; }
    public IReadOnlyList<AppPermissionCategoryViewModel> PermissionGroups { get; }

    private bool CanSave() => !_disposed && PermissionGroups.SelectMany(group => group.Permissions).Any(item => item.IsChanged);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        if (!CanSave()) return;
        foreach (var permission in PermissionGroups.SelectMany(group => group.Permissions))
            permission.SaveIfChanged();
        Dispose();
        _complete(true);
    }

    [RelayCommand]
    private void Cancel()
    {
        if (_disposed) return;
        Dispose();
        _complete(false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SaveCommand.NotifyCanExecuteChanged();
        _language.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs args)
    {
        OnPropertyChanged(nameof(AppName));
        OnPropertyChanged(nameof(Labels));
        foreach (var group in PermissionGroups)
            group.RefreshLocalizedText();
    }
}

public sealed partial class AppPermissionCategoryViewModel : ObservableObject
{
    private readonly Func<string> _category;

    public AppPermissionCategoryViewModel(Func<string> category, IReadOnlyList<AppPermissionChoiceViewModel> permissions)
    {
        _category = category;
        Permissions = permissions;
        RefreshLocalizedText();
    }

    [ObservableProperty] private string _name = string.Empty;
    public IReadOnlyList<AppPermissionChoiceViewModel> Permissions { get; }

    public void RefreshLocalizedText()
    {
        Name = _category();
        foreach (var permission in Permissions)
            permission.RefreshLocalizedText();
    }
}

public sealed partial class AppPermissionChoiceViewModel : ObservableObject
{
    private readonly Func<string> _name;
    private readonly Func<string> _getDescription;
    private readonly SettingsPermissionChoice _permission;
    private readonly Func<string, string> _labels;
    private readonly Action _changed;
    private static readonly AppPermissionStatus[] Choices =
        [AppPermissionStatus.Undecided, AppPermissionStatus.Granted, AppPermissionStatus.Denied];

    public AppPermissionChoiceViewModel(SettingsPermissionChoice permission, Func<string, string> labels, Action changed)
    {
        _name = permission.Name;
        _getDescription = permission.Description;
        PermissionId = permission.Id;
        _permission = permission;
        _labels = labels;
        _changed = changed;
        _status = permission.Status;
        RefreshLocalizedText();
    }

    public string PermissionId { get; }
    public bool IsChanged => Status != _permission.Status;
    internal void SaveIfChanged()
    {
        if (IsChanged) _permission.SetStatus(Status);
    }
    [ObservableProperty] private string _displayName = string.Empty;
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SelectedIndex))]
    private AppPermissionStatus _status;
    partial void OnStatusChanged(AppPermissionStatus value) => _changed();
    public int SelectedIndex
    {
        get => Array.IndexOf(Choices, Status);
        set { if ((uint)value < Choices.Length) Status = Choices[value]; }
    }
    public string[] Options => [_labels("settings.permission_dialog.default"),
        _labels("settings.permission_dialog.allow"), _labels("settings.permission_dialog.deny")];

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(Options));
        OnPropertyChanged(nameof(SelectedIndex));
        DisplayName = _name();
        Description = _getDescription();
    }
}

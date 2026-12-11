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
            group.Permissions.Select(permission => new AppPermissionChoiceViewModel(permission)).ToArray())).ToArray();
        _complete = complete;
        _language.LanguageChanged += OnLanguageChanged;
    }

    public string AppId { get; }
    public string AppName => _appName();
    public Func<string, string> Labels { get; }
    public IReadOnlyList<AppPermissionCategoryViewModel> PermissionGroups { get; }

    [RelayCommand]
    private void Save()
    {
        if (_disposed) return;
        foreach (var permission in PermissionGroups.SelectMany(group => group.Permissions))
            permission.SaveIfChanged();
        _complete(true);
    }

    [RelayCommand]
    private void Cancel()
    {
        if (!_disposed) _complete(false);
    }

    public void Dispose()
    {
        _disposed = true;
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
    private readonly Action<bool> _setGrant;

    public AppPermissionChoiceViewModel(SettingsPermissionChoice permission)
    {
        _name = permission.Name;
        _getDescription = permission.Description;
        PermissionId = permission.Id;
        InitialGrant = permission.IsGranted;
        _isGranted = permission.IsGranted;
        _setGrant = permission.SetGrant;
        RefreshLocalizedText();
    }

    public string PermissionId { get; }
    public bool InitialGrant { get; }
    internal void SaveIfChanged()
    {
        if (IsGranted != InitialGrant) _setGrant(IsGranted);
    }
    [ObservableProperty] private string _displayName = string.Empty;
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty] private bool _isGranted;

    public void RefreshLocalizedText()
    {
        DisplayName = _name();
        Description = _getDescription();
    }
}

using System.ComponentModel;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.Client.Apps.Settings.ViewModels;

public sealed class ApplicationDetailPageViewModel : SettingsPageViewModel, IApplicationDetailPage
{
    public ApplicationDetailPageViewModel(ShellSettings settings, ISettingsInstalledAppsEditor editor) : base(settings, null)
    { Editor = editor; editor.PropertyChanged += OnEditorChanged; }
    IAppsPage IApplicationDetailPage.Editor => Editor;
    public ISettingsInstalledAppsEditor Editor { get; }
    public override string Route => "apps/detail";
    public override string DisplayNameKey => "settings.app_information";
    public override string DisplayName => "Application information";
    public override string LocalizedDisplayName => Editor.SelectedApp?.DisplayName ?? T(DisplayNameKey, DisplayName);
    private void OnEditorChanged(object? sender, PropertyChangedEventArgs args)
    { if (args.PropertyName == nameof(Editor.SelectedApp)) OnPropertyChanged(nameof(LocalizedDisplayName)); }
    protected override void DisposeCore() => Editor.PropertyChanged -= OnEditorChanged;
}

public sealed class ApplicationPermissionsPageViewModel : SettingsPageViewModel
{
    private ISettingsAppPermissionEditor? _editor;
    public ApplicationPermissionsPageViewModel(ShellSettings settings, ISettingsInstalledAppsEditor apps) : base(settings, null) => Apps = apps;
    public ISettingsInstalledAppsEditor Apps { get; }
    public override string Route => "apps/permissions";
    public override string DisplayNameKey => "settings.app_permissions";
    public override string DisplayName => "Application permissions";
    public ISettingsAppPermissionEditor? Editor => _editor;
    public override object? Presentation => Editor;
    public Func<ApplicationInfo, Action<bool>, ISettingsAppPermissionEditor>? CreateEditor { get; set; }
    public Action? ReturnToApplication { get; set; }
    public void Open()
    {
        if (Apps.SelectedApp is not { } app || CreateEditor is null) return;
        if (_editor?.AppId == app.Id.Value) return;
        ClearEditor();
        _editor = CreateEditor(app, _ => { ClearEditor(); ReturnToApplication?.Invoke(); });
        NotifyEditorChanged();
    }
    internal void ClearEditor()
    {
        _editor?.Dispose();
        _editor = null;
        NotifyEditorChanged();
    }

    private void NotifyEditorChanged()
    {
        OnPropertyChanged(nameof(Editor));
        OnPropertyChanged(nameof(Presentation));
    }
    protected override void DisposeCore() => ClearEditor();
}

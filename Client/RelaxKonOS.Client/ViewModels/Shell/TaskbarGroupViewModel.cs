using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Avalonia.Media;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.WindowManager;
using RelaxKonOS.Shell;
using RelaxKonOS.Core.Windows;

namespace RelaxKonOS.Client.ViewModels.Shell;

/// <summary>
/// A single taskbar button representing every window owned by one application.
/// When an application has more than one window, its windows are exposed as preview
/// cards so the shell can activate or close a specific instance.
/// </summary>
public sealed partial class TaskbarGroupViewModel : ObservableObject
{
    public TaskbarGroupViewModel(
        AppId appId,
        string displayName,
        IEnumerable<ManagedWindow> windows)
    {
        AppId = appId;
        DisplayName = displayName;
        Update(windows);
    }

    private AppEntryViewModel? _application;
    public void SetApplication(AppEntryViewModel? application, bool pinned)
    {
        _application = application;
        IsPinned = pinned;
        OnPropertyChanged(nameof(IconGlyph));
        OnPropertyChanged(nameof(IconImage));
        OnPropertyChanged(nameof(HasIconImage));
    }
    [ObservableProperty] private bool _isPinned;
    public AppId AppId { get; }
    public string DisplayName { get; }
    public ObservableCollection<ManagedWindow> Windows { get; } = new();

    public int WindowCount => Windows.Count;
    public bool IsRunning => WindowCount > 0;
    public bool HasMultipleWindows => WindowCount > 1;
    internal ManagedWindow? PreferredWindow => Windows.FirstOrDefault(window => window.IsActive)
        ?? Windows.FirstOrDefault(window => window.Info.Id == _activeDialogRoot)
        ?? Windows.FirstOrDefault(window => window.HasOpenDialog)
        ?? Windows.FirstOrDefault(window => window.IsOnScreen)
        ?? Windows.FirstOrDefault();
    private WindowId? _activeDialogRoot;

    internal ShellTaskbarWindow[] GetTaskbarWindows() => Windows.Select(window =>
        new ShellTaskbarWindow(window.Info.Id, window.Title, window.IsActive || window.Info.Id == _activeDialogRoot,
            !window.IsOnScreen, window.HasOpenDialog)).ToArray();

    public bool IsActive => _activeDialogRoot.HasValue || Windows.Any(window => window.IsActive);
    [ObservableProperty] private bool _needsAttention;

    internal void UpdateDialogs(IEnumerable<ManagedWindow> dialogs)
    {
        var active = dialogs.FirstOrDefault(dialog => dialog.IsActive);
        var root = active?.DialogRootId ?? active?.Info.Id;
        if (_activeDialogRoot != root)
        {
            _activeDialogRoot = root;
            OnPropertyChanged(nameof(IsActive));
        }
        // Only prompts on the active document's own modal chain are already in view.
        NeedsAttention = dialogs.Any(dialog => (dialog.DialogRootId ?? dialog.Info.Id) != root);
    }
    public string? IconGlyph => Windows.FirstOrDefault()?.IconGlyph ?? _application?.IconGlyph;
    public IImage? IconImage => Windows.FirstOrDefault()?.IconImage ?? _application?.IconImage;
    public bool HasIconImage => IconImage is not null;

    public void Update(IEnumerable<ManagedWindow> windows)
    {
        // Focus changes refresh taskbar metadata too. Preserve existing entries so their
        // preview controls, focus and pointer capture survive an activation notification.
        var desired = windows.ToList();
        for (var index = Windows.Count - 1; index >= 0; index--)
            if (!desired.Contains(Windows[index])) Windows.RemoveAt(index);
        for (var index = 0; index < desired.Count; index++)
        {
            var current = Windows.IndexOf(desired[index]);
            if (current < 0) Windows.Insert(index, desired[index]);
            else if (current != index) Windows.Move(current, index);
        }

        OnPropertyChanged(nameof(WindowCount));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(HasMultipleWindows));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IconGlyph));
        OnPropertyChanged(nameof(IconImage));
        OnPropertyChanged(nameof(HasIconImage));
    }
}

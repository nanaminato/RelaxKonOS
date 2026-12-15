using System.Collections.ObjectModel;
using RelaxKonOS.Client.Services.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.Windows;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.Client.ViewModels.Shell;

public partial class DesktopShellViewModel
{
    /// <summary>Live, application-grouped taskbar items.</summary>
    public ObservableCollection<TaskbarGroupViewModel> TaskbarGroups { get; } = new();

    private TaskbarGroupViewModel? _activeTask;
    internal event Action? ActiveTaskChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTaskbarPreviewOpen))]
    private TaskbarGroupViewModel? _openTaskbarGroup;

    public bool IsTaskbarPinned(AppId id) => _settings.PinnedAppIds.Contains(id.Value, StringComparer.Ordinal);

    [RelayCommand]
    private async Task ToggleTaskbarPinAsync(AppId id)
    {
        var operationId = Guid.NewGuid();
        TaskbarPreviewDiagnostics.Record("pin.toggle.begin", new { operationId, app = id.Value, wasPinned = IsTaskbarPinned(id), pins = _settings.PinnedAppIds.ToArray(), _settings.PreferencesRevision, ssh = _sshDesktop.IsConnected, authState = _session.State.ToString() });
        _settings.BeginDesktopWrite();
        try
        {
            _settings.PinnedAppIds = IsTaskbarPinned(id)
                ? _settings.PinnedAppIds.Where(value => value != id.Value).ToList()
                : _settings.PinnedAppIds.Append(id.Value).Distinct(StringComparer.Ordinal).ToList();
            RefreshTaskbarGroups();
            await SavePreferencesFireAndForgetAsync();
        }
        finally
        {
            _settings.EndDesktopWrite();
            TaskbarPreviewDiagnostics.Record("pin.toggle.end", new { operationId, app = id.Value, isPinned = IsTaskbarPinned(id), pins = _settings.PinnedAppIds.ToArray(), _settings.PreferencesRevision });
        }
    }

    [RelayCommand]
    private void ShowDesktop()
    {
        foreach (var window in _windowManager.Windows.Where(window => window.State != WindowState.Minimized).ToList())
            _windowManager.Minimize(window);

        IsStartOpen = false;
        OpenTaskbarGroup = null;
    }

    /// <summary>
    /// A single-window group keeps the familiar taskbar toggle behavior. A multi-window
    /// group opens its preview strip so the user can choose the exact window to activate or close.
    /// </summary>
    [RelayCommand]
    private void ToggleTaskbarGroup(TaskbarGroupViewModel group)
    {
        TraceTaskbar("vm.icon.toggle", new { app = group.AppId.ToString(), count = group.WindowCount });
        IsStartOpen = false;

        if (group.WindowCount == 0)
        {
            OpenTaskbarGroup = null;
            _applications.Launch(group.AppId);
            return;
        }
        if (group.HasMultipleWindows)
        {
            if (_settings.ShowTaskbarWindowPreviews)
                OpenTaskbarGroup = ReferenceEquals(OpenTaskbarGroup, group) ? null : group;
            else if ((group.Windows.FirstOrDefault(item => item.IsActive) ?? group.Windows.FirstOrDefault()) is { } selectedWindow)
                ToggleSingleTaskbarWindow(selectedWindow);
            return;
        }

        if (group.Windows.FirstOrDefault() is { } window)
        {
            OpenTaskbarGroup = null;
            ToggleSingleTaskbarWindow(window);
        }
    }

    private void ToggleSingleTaskbarWindow(ManagedWindow window)
    {
        if (window.State == WindowState.Minimized)
            _windowManager.Restore(window);
        else if (window.IsActive)
            _windowManager.Minimize(window);
        else
            _windowManager.Focus(window);
    }

    [RelayCommand]
    private void ActivateTaskbarWindow(ManagedWindow window)
    {
        TraceTaskbar("vm.activate.begin", new { window = window.Info.Id.ToString(), state = window.State.ToString(), window.IsActive });
        // Collapse the focused preview first, then give the application final focus.
        // Activation refreshes window groups and must not dismantle a still-focused card.
        OpenTaskbarGroup = null;
        if (window.State == WindowState.Minimized)
            _windowManager.Restore(window);
        else
            _windowManager.Focus(window);
        TraceTaskbar("vm.activate.end", new { window = window.Info.Id.ToString(), state = window.State.ToString(), window.IsActive });
    }

    [RelayCommand]
    private void CloseTaskbarWindow(ManagedWindow window)
    {
        if (window.HasOpenDialog || window.IsModalDialog) return;
        TraceTaskbar("vm.window.close", new { window = window.Info.Id.ToString() });
        _windowManager.Close(window);
    }

    public bool IsTaskbarPreviewOpen => OpenTaskbarGroup is not null;

    System.Windows.Input.ICommand ITaskbarPreviewContext.ActivateTaskbarWindowCommand => ActivateTaskbarWindowCommand;
    System.Windows.Input.ICommand ITaskbarPreviewContext.CloseTaskbarWindowCommand => CloseTaskbarWindowCommand;
    System.Windows.Input.ICommand ITaskbarPreviewContext.CloseTaskbarPreviewCommand => CloseTaskbarPreviewCommand;

    public void ShowTaskbarPreview(TaskbarGroupViewModel group)
    {
        TraceTaskbar("vm.preview.request", new { app = group.AppId.ToString(), count = group.WindowCount });
        if (!_settings.ShowTaskbarWindowPreviews || _windowManager.IsSystemModalOpen || group.WindowCount == 0)
        {
            TraceTaskbar("vm.preview.blocked", new { app = group.AppId.ToString(), count = group.WindowCount });
            return;
        }
        IsStartOpen = false;
        OpenTaskbarGroup = group;
    }

    [RelayCommand]
    private void CloseTaskbarPreview()
    {
        TraceTaskbar("vm.preview.closeCommand");
        OpenTaskbarGroup = null;
    }

    partial void OnOpenTaskbarGroupChanging(TaskbarGroupViewModel? oldValue, TaskbarGroupViewModel? newValue)
        => TraceTaskbar("vm.group.changing", new { from = oldValue?.AppId.ToString(), to = newValue?.AppId.ToString() });

    private void TraceTaskbar(string eventName, object? details = null)
        => TaskbarPreviewDiagnostics.Record(eventName, new
        {
            group = OpenTaskbarGroup?.AppId.ToString(),
            previewsEnabled = _settings.ShowTaskbarWindowPreviews,
            modal = _windowManager.IsSystemModalOpen,
            startOpen = IsStartOpen,
            active = _windowManager.ActiveWindow?.Info.Id.ToString(),
            windows = _windowManager.Windows.Select(window => new
            {
                id = window.Info.Id.ToString(), app = window.Info.OwnerAppId.ToString(),
                state = window.State.ToString(), window.IsActive, window.IsModalDialog,
            }).ToArray(),
            details,
        });

    private void RefreshTaskbarGroups()
    {
        TraceTaskbar("vm.groups.refresh.begin");
        var groupedWindows = _windowManager.Windows
            // Modal dialogs belong to their owner. Showing them here lets taskbar activation
            // select the blocked owner, which breaks the modal focus contract.
            .Where(window => !window.IsModalDialog)
            .GroupBy(window => window.Info.OwnerAppId)
            .ToDictionary(group => group.Key, group => group.ToList());

        foreach (var id in _settings.PinnedAppIds)
        {
            var app = _allApplications.FirstOrDefault(app => app.Id.Value == id);
            if (app is not null) groupedWindows.TryAdd(app.Id, []);
        }
        foreach (var group in TaskbarGroups.ToList())
        {
            if (groupedWindows.Remove(group.AppId, out var windows))
            {
                group.Update(windows);
            }
            else
            {
                if (ReferenceEquals(OpenTaskbarGroup, group))
                    OpenTaskbarGroup = null;
                TaskbarGroups.Remove(group);
            }
        }

        foreach (var (appId, windows) in groupedWindows)
        {
            var app = _applications.Get(appId);
            var displayName = app is null
                ? _allApplications.FirstOrDefault(item => item.Id == appId)?.DisplayName ?? windows.FirstOrDefault()?.Title ?? appId.Value
                : T($"application.{app.Manifest.Id.Value}.display_name", app.Manifest.DisplayName);
            TaskbarGroups.Add(new TaskbarGroupViewModel(
                appId,
                displayName,
                windows));
        }
        var dialogs = _windowManager.Windows.Where(window => window.IsModalDialog)
            .ToLookup(window => window.Info.OwnerAppId);
        foreach (var group in TaskbarGroups)
        {
            group.UpdateDialogs(dialogs[group.AppId]);
            group.SetApplication(_allApplications.FirstOrDefault(app => app.Id == group.AppId), IsTaskbarPinned(group.AppId));
        }
        var ordered = TaskbarGroups.OrderBy(group =>
        {
            var index = _settings.PinnedAppIds.IndexOf(group.AppId.Value);
            return index < 0 ? int.MaxValue : index;
        }).ToArray();
        for (var index = 0; index < ordered.Length; index++)
            if (!ReferenceEquals(TaskbarGroups[index], ordered[index])) TaskbarGroups.Move(TaskbarGroups.IndexOf(ordered[index]), index);
        var active = TaskbarGroups.FirstOrDefault(group => group.IsActive);
        if (!ReferenceEquals(active, _activeTask))
        {
            _activeTask = active;
            if (active != null) ActiveTaskChanged?.Invoke();
        }
        TraceTaskbar("vm.groups.refresh.end", new { pins = _settings.PinnedAppIds.ToArray(), catalog = StartApps.Select(app => app.Id.Value).ToArray(), groups = TaskbarGroups.Select(group => new { app = group.AppId.ToString(), count = group.WindowCount, group.IsPinned }).ToArray() });
    }
}

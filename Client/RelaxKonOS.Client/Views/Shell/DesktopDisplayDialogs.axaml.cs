using Avalonia.Controls;
using Avalonia.Input;
using RelaxKonOS.Protocol.Desktop;
using Avalonia.Interactivity;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Runtime;

namespace RelaxKonOS.Client.Views.Shell;

/// <summary>桌面显示配置对话框。</summary>
public partial class DesktopDisplayDialogs : UserControl
{
    private ShellSettings _settings = null!;
    private Func<DesktopDisplaySettingsDto, Task<bool>> _saveAsync = null!;
    internal bool IsSaving { get; private set; }
    private Action<bool> _close = _ => { };
    private readonly bool _isFirstTime;
    private DesktopDisplayEditBuffer _buffer = null!;

    /// <summary>供 Avalonia 运行时 XAML 加载器和设计器创建控件。</summary>
    public DesktopDisplayDialogs()
    {
        InitializeComponent();
        SizeChanged += (_, args) =>
        {
            var compact = args.NewSize.Width < 360 || args.NewSize.Height < 320;
            LayoutRoot.Margin = new Avalonia.Thickness(compact ? 12 : 20);
            ShortcutOptions.Margin = new Avalonia.Thickness(compact ? 12 : 20, 0, 0, 0);
        };
        AddHandler(KeyDownEvent, HandleSearchKey, RoutingStrategies.Tunnel);
    }

    /// <summary>创建桌面显示配置对话框。</summary>
    public DesktopDisplayDialogs(
        ShellSettings settings,
        ApplicationManager applications,
        Func<DesktopDisplaySettingsDto, Task<bool>> saveAsync,
        Action<bool> close,
        bool isFirstTime)
        : this()
    {
        _settings = settings;
        _saveAsync = saveAsync;
        _close = close;
        _isFirstTime = isFirstTime;
        _buffer = new DesktopDisplayEditBuffer(settings, applications);

        InitializeDialog();
    }

    private void InitializeDialog()
    {
        WelcomeHeading.IsVisible = _isFirstTime;
        DescriptionText.IsVisible = _isFirstTime;

        ShowAppsToggle.IsChecked = _buffer.ShowBuiltInApps;
        ReadyAppsToggle.IsChecked = _buffer.OnlyReadyApplications;
        AllAppsRadio.IsChecked = _buffer.ShowAllBuiltInApps;
        CustomAppsRadio.IsChecked = !_buffer.ShowAllBuiltInApps;
        ShowFilesToggle.IsChecked = _buffer.ShowServerDesktopFiles;
        ShowShortcutsToggle.IsChecked = _buffer.ShowServerDesktopShortcuts;
        CancelOrSkipButton.Content = _isFirstTime ? T("common.skip", "Skip") : T("common.cancel", "Cancel");
        SaveButton.Content = _isFirstTime
            ? T("shell.desktop_display.get_started", "Get started")
            : T("common.save", "Save");

        foreach (var item in _buffer.AppItems)
        {
            var appCheckBox = new CheckBox
            {
                Tag = item,
                Content = new TextBlock
                {
                    Text = item.DisplayName,
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap
                },
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                IsChecked = item.IsVisible,
                Padding = new Avalonia.Thickness(8, 2),
            };
            Avalonia.Automation.AutomationProperties.SetName(appCheckBox, item.DisplayName);
            appCheckBox.IsCheckedChanged += (_, _) =>
            {
                item.IsVisible = appCheckBox.IsChecked == true;
                UpdateSelectionSummary();
            };
            AppList.Children.Add(appCheckBox);
        }

        UpdateAppsControls();
    }

    private void ShowAppsToggle_OnIsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        _buffer.ShowBuiltInApps = ShowAppsToggle.IsChecked == true;
        UpdateAppsControls();
    }

    private void AllAppsRadio_OnIsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (AllAppsRadio.IsChecked == true)
        {
            _buffer.ShowAllBuiltInApps = true;
            UpdateAppsControls();
        }
    }

    private void CustomAppsRadio_OnIsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (CustomAppsRadio.IsChecked == true)
        {
            _buffer.ShowAllBuiltInApps = false;
            UpdateAppsControls();
        }
    }

    private void UpdateAppsControls()
    {
        ShortcutOptions.IsVisible = _buffer.ShowBuiltInApps;
        var custom = _buffer.ShowBuiltInApps && !_buffer.ShowAllBuiltInApps;
        SelectionSummary.IsVisible = custom;
        if (custom) UpdateSelectionSummary();
        SearchBar.IsVisible = custom && AppList.Children.Count >= 5;
        if (!custom) AppSearch.Clear();
        AppListViewer.IsVisible = custom;
        EmptySearch.IsVisible = custom && !AppList.Children.Any(child => child.IsVisible);
    }

    private void UpdateSelectionSummary()
    {
        var count = _buffer.AppItems.Count(item => item.IsVisible);
        SelectionSummary.Text = count == 0
            ? T("shell.desktop_display.none_selected", "No apps selected. Saving will hide app shortcuts.")
            : string.Format(T("shell.desktop_display.selected_count", "Total selected: {0}"), count);
    }

    private void ClearAppSearch_OnClick(object? sender, RoutedEventArgs e) => ClearFilter();

    private void ClearFilter()
    {
        AppSearch.Clear();
        AppSearch.Focus();
    }

    private void HandleSearchKey(object? sender, KeyEventArgs e)
    {
        if (IsSaving || !AppListViewer.IsEffectivelyVisible) return;
        if (SearchBar.IsVisible && e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            AppSearch.Focus();
            AppSearch.SelectAll();
        }
        else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
                 (SearchBar.IsKeyboardFocusWithin || AppList.IsKeyboardFocusWithin) &&
                 !string.IsNullOrEmpty(AppSearch.Text))
        {
            ClearFilter();
        }
        else if (e.Key is Key.Down or Key.Enter && e.KeyModifiers == KeyModifiers.None && AppSearch.IsFocused &&
                 AppList.Children.FirstOrDefault(row => row.IsVisible) is CheckBox first)
        {
            first.Focus(NavigationMethod.Directional);
        }
        else if (e.KeyModifiers == KeyModifiers.None && AppList.IsKeyboardFocusWithin &&
                 e.Key is Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
        {
            var rows = AppList.Children.OfType<CheckBox>().Where(row => row.IsVisible).ToArray();
            var current = Array.FindIndex(rows, row => row.IsFocused);
            if (current < 0) return;
            var next = e.Key switch
            {
                Key.Home => 0,
                Key.End => rows.Length - 1,
                Key.Up => current - 1,
                Key.PageUp => PageTarget(rows, current, -1),
                Key.PageDown => PageTarget(rows, current, 1),
                _ => Math.Min(current + 1, rows.Length - 1)
            };
            if (next < 0)
            {
                if (SearchBar.IsVisible) AppSearch.Focus(NavigationMethod.Directional);
            }
            else rows[next].Focus(NavigationMethod.Directional);
        }
        else return;
        e.Handled = true;
    }

    private int PageTarget(CheckBox[] rows, int current, int direction)
    {
        // Wrapped names can occupy several lines, and a short dialog clips the inner list.
        var height = Math.Min(Editor.Viewport.Height, AppListViewer.Viewport.Height);
        var target = Math.Clamp(current + direction, 0, rows.Length - 1);
        while (target + direction >= 0 && target + direction < rows.Length)
        {
            var candidate = target + direction;
            var span = rows[Math.Max(current, candidate)].Bounds.Bottom - rows[Math.Min(current, candidate)].Bounds.Top;
            if (span > height) break;
            target = candidate;
        }
        return target;
    }

    private void AppSearch_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        ClearAppSearch.IsVisible = !string.IsNullOrEmpty(AppSearch.Text);
        var query = AppSearch.Text?.Trim() ?? "";
        foreach (var child in AppList.Children)
        {
            if (child.Tag is AppVisibilityItem item)
                child.IsVisible = item.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                    || item.App.Id.Value.Contains(query, StringComparison.OrdinalIgnoreCase);
        }
        AppListViewer.Offset = default;
        EmptySearch.IsVisible = AppListViewer.IsVisible && !AppList.Children.Any(child => child.IsVisible);
    }

    private bool _targetChanged;

    private void CancelOrSkipButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!IsSaving) _close(false);
    }

    private async void SaveButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (IsSaving || _targetChanged) return;
        _buffer.OnlyReadyApplications = ReadyAppsToggle.IsChecked == true;
        _buffer.ShowServerDesktopFiles = ShowFilesToggle.IsChecked == true;
        _buffer.ShowServerDesktopShortcuts = ShowShortcutsToggle.IsChecked == true;
        var draft = _buffer.CreateDraft();
        IsSaving = true;
        Editor.IsEnabled = false;
        CancelOrSkipButton.IsEnabled = SaveButton.IsEnabled = false;
        Progress.IsVisible = true;
        SaveError.IsVisible = false;
        try
        {
            if (!await _saveAsync(draft))
            {
                _targetChanged = true;
                SaveButton.IsVisible = false;
                CancelOrSkipButton.Content = T("common.close", "Close");
                SaveError.Text = T("shell.desktop_display.target_changed", "The desktop session changed. Reopen desktop settings.");
                SaveError.IsVisible = true;
                return;
            }
        }
        catch (Exception)
        {
            SaveError.Text = T("shell.desktop_display.save_failed", "Save failed. Check your connection and try again.");
            SaveError.IsVisible = true;
            return;
        }
        finally
        {
            IsSaving = false;
            Progress.IsVisible = false;
            Editor.IsEnabled = SaveButton.IsEnabled = !_targetChanged;
            CancelOrSkipButton.IsEnabled = true;
            if (_targetChanged) CancelOrSkipButton.Focus();
            else if (SaveError.IsVisible) SaveButton.Focus();
        }
        _settings.ShowBuiltInApps = draft.ShowBuiltInApps;
        _settings.OnlyReadyApplications = draft.OnlyReadyApplications;
        _settings.ShowServerDesktopFiles = draft.ShowServerDesktopFiles;
        _settings.ShowServerDesktopShortcuts = draft.ShowServerDesktopShortcuts;
        _settings.VisibleAppIds = draft.VisibleAppIds;
        _close(true);
    }

    private static string T(string key, string fallback) => LocalizedText.Get(key, fallback);
}

/// <summary>编辑缓冲区：对话框工作期间持有一份副本，取消时不污染 ShellSettings。</summary>
internal sealed class DesktopDisplayEditBuffer
{
    public bool ShowBuiltInApps { get; set; }
    public bool OnlyReadyApplications { get; set; }
    public bool ShowServerDesktopFiles { get; set; }
    public bool ShowServerDesktopShortcuts { get; set; }

    /// <summary>VisibleAppIds 为空 = true 代表“显示全部”。</summary>
    public bool ShowAllBuiltInApps { get; set; }

    public List<AppVisibilityItem> AppItems { get; } = [];

    public DesktopDisplayEditBuffer(ShellSettings settings, ApplicationManager applications)
    {
        ShowBuiltInApps = settings.ShowBuiltInApps;
        OnlyReadyApplications = settings.OnlyReadyApplications;
        ShowServerDesktopFiles = settings.ShowServerDesktopFiles;
        ShowServerDesktopShortcuts = settings.ShowServerDesktopShortcuts;

        var visibleAppIds = new HashSet<string>(settings.VisibleAppIds, StringComparer.Ordinal);
        ShowAllBuiltInApps = visibleAppIds.Count == 0;

        var compatible = applications.Registered
            .Where(app => applications.GetManifest(app.Id) is { } manifest
                          && applications.EvaluateCompatibility(manifest).IsCompatible)
            .ToList();

        foreach (var app in compatible)
        {
            AppItems.Add(new AppVisibilityItem(app)
            {
                IsVisible = ShowAllBuiltInApps || visibleAppIds.Contains(app.Id.Value),
            });
        }
    }

    public DesktopDisplaySettingsDto CreateDraft()
    {
        var selected = ShowAllBuiltInApps ? new List<string>() : AppItems.Where(x => x.IsVisible).Select(x => x.App.Id.Value).ToList();
        return new DesktopDisplaySettingsDto
        {
            ShowBuiltInApps = ShowBuiltInApps && (ShowAllBuiltInApps || selected.Count > 0),
            OnlyReadyApplications = OnlyReadyApplications,
            ShowServerDesktopFiles = ShowServerDesktopFiles,
            ShowServerDesktopShortcuts = ShowServerDesktopShortcuts,
            VisibleAppIds = selected
        };
    }
}

/// <summary>应用可见性勾选项。</summary>
internal sealed partial class AppVisibilityItem : ObservableObject
{
    public ApplicationInfo App { get; }
    public string DisplayName => LocalizedText.Get($"application.{App.Id.Value}.display_name", App.DisplayName);

    [ObservableProperty] private bool _isVisible;

    public AppVisibilityItem(ApplicationInfo app) => App = app;
}

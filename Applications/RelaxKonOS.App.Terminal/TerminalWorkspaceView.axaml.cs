using Avalonia.Automation;
using Avalonia.Utilities;
using RelaxKonOS.AppSDK;
using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace RelaxKonOS.App.Terminal;

/// <summary>Retains each session view in the visual tree while switching the visible tab.</summary>
public partial class TerminalWorkspaceView : UserControl
{
    /// <summary>Distance one wheel notch travels along a strip that only scrolls sideways.</summary>
    private const double TabWheelStep = 60;

    private readonly Dictionary<TerminalTabViewModel, ITerminalTabContent> _views = [];
    private bool _syncingPicker;
    private bool _nativeSurfacesVisible = true;
    public ObservableCollection<TerminalTabViewModel> Tabs { get; } = [];
    public Action? RequestNewTab { get; set; }
    public Func<TerminalTabViewModel, Task>? RequestCloseTabAsync { get; set; }
    private readonly ISystemLanguage? _language;

    public TerminalWorkspaceView() : this(null)
    {
    }

    public TerminalWorkspaceView(ISystemLanguage? language)
    {
        InitializeComponent();
        _language = language;
        RefreshLabels();
        if (language is not null)
            WeakEventHandlerManager.Subscribe<ISystemLanguage, SystemLanguageChangedEventArgs, TerminalWorkspaceView>(
                language, nameof(ISystemLanguage.LanguageChanged), OnLanguageChanged);
        TabStrip.ItemsSource = Tabs;
        TabStrip.SelectionChanged += (_, _) => UpdateSelection();
        TabPicker.ItemsSource = Tabs;
        // Tunnelling on the strip's own scroller keeps the wheel inside the tab row: the session
        // below must keep scrolling its scrollback while the pointer never leaves the terminal.
        TabScroller.AddHandler(PointerWheelChangedEvent, OnTabStripWheel, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnWorkspaceKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs args) => RefreshLabels();

    private void RefreshLabels()
    {
        SetLabel(AddTabButton, "terminal.new_tab");
        SetLabel(TabPickerButton, "terminal.all_tabs");
        PickerAddTabButton.Content = TerminalLocalization.Resolve(_language, "terminal.new_tab");
    }

    private void SetLabel(Button button, string key)
    {
        var label = TerminalLocalization.Resolve(_language, key);
        ToolTip.SetTip(button, label);
        AutomationProperties.SetName(button, label);
    }

    public void AddTab(TerminalTabViewModel model, ITerminalTabContent view)
    {
        _views.Add(model, view);
        // Hide other controls before adding: inactive sessions keep their connection and scrollback.
        foreach (var existing in _views.Values) existing.Control.IsVisible = false;
        SessionHost.Children.Add(view.Control);
        Tabs.Add(model);
        TabStrip.SelectedItem = model;
    }

    public void RemoveTab(TerminalTabViewModel model)
    {
        if (!_views.Remove(model, out var view)) return;
        var index = Tabs.IndexOf(model);
        var selected = ReferenceEquals(TabStrip.SelectedItem, model);
        SessionHost.Children.Remove(view.Control);
        Tabs.Remove(model);
        if (selected && Tabs.Count > 0) TabStrip.SelectedItem = Tabs[Math.Min(index, Tabs.Count - 1)];
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        foreach (var (model, view) in _views)
        {
            var selected = ReferenceEquals(TabStrip.SelectedItem, model);
            view.Control.IsVisible = selected;
            // Native surfaces must follow selection as well as managed visibility.
            view.SetNativeSurfaceVisible(_nativeSurfacesVisible && selected);
        }
        if (TabStrip.SelectedItem is TerminalTabViewModel selectedModel)
        {
            if (_views.TryGetValue(selectedModel, out var active)) active.FocusSession();
            // A keyboard switch must never leave the newly active session scrolled out of sight.
            // Background runs after the strip has been laid out, so the offsets it reads are real.
            Dispatcher.UIThread.Post(() => ScrollTabIntoView(selectedModel), DispatcherPriority.Background);
        }
    }

    /// <summary>
    /// Tells every session whether a native child surface may show itself. Called when the window
    /// loses or regains activation, while it is being dragged, and around a modal dialog.
    /// </summary>
    public void SetNativeSurfacesVisible(bool visible)
    {
        _nativeSurfacesVisible = visible;
        foreach (var (model, view) in _views)
            view.SetNativeSurfaceVisible(visible && ReferenceEquals(TabStrip.SelectedItem, model));
    }

    private void ScrollTabIntoView(TerminalTabViewModel model)
    {
        if (TabStrip.ContainerFromItem(model) is not Control container) return;
        var extent = TabScroller.Extent.Width;
        var viewport = TabScroller.Viewport.Width;
        if (extent <= viewport || container.TranslatePoint(default, TabScroller) is not { } origin) return;
        var offset = TabScroller.Offset.X;
        // The + rides after the last session, so standing on that session has to bring the row's own
        // end into the window too; scrolling to the tab's edge alone would leave the + just past it.
        if (Tabs.Count > 0 && ReferenceEquals(Tabs[^1], model)) offset = extent;
        else if (origin.X < 0) offset += origin.X;
        else if (origin.X + container.Bounds.Width > viewport) offset += origin.X + container.Bounds.Width - viewport;
        TabScroller.Offset = TabScroller.Offset.WithX(Math.Clamp(offset, 0, extent - viewport));
    }

    /// <summary>Scrolls the strip by whole wheel notches; reports whether it actually moved.</summary>
    internal bool ScrollTabsBy(double notches)
    {
        var range = TabScroller.Extent.Width - TabScroller.Viewport.Width;
        if (range <= 0) return false;
        var next = Math.Clamp(TabScroller.Offset.X - notches * TabWheelStep, 0, range);
        if (next == TabScroller.Offset.X) return false;
        TabScroller.Offset = TabScroller.Offset.WithX(next);
        return true;
    }

    private void OnTabStripWheel(object? sender, PointerWheelEventArgs e)
    {
        if (ScrollTabsBy(e.Delta.Y)) e.Handled = true;
    }

    private void TabPicker_Opening(object? sender, EventArgs e)
    {
        // Seeding the picker with the active session must not read as a user selection, or the
        // picker would close itself the moment it opens.
        _syncingPicker = true;
        try { TabPicker.SelectedItem = TabStrip.SelectedItem; }
        finally { _syncingPicker = false; }
    }

    private void TabPicker_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingPicker || TabPicker.SelectedItem is not TerminalTabViewModel model) return;
        TabStrip.SelectedItem = model;
        TabPickerButton.Flyout?.Hide();
    }

    private void AddTab_Click(object? sender, RoutedEventArgs e) => RequestNewTab?.Invoke();

    private void PickerAddTab_Click(object? sender, RoutedEventArgs e)
    {
        TabPickerButton.Flyout?.Hide();
        RequestNewTab?.Invoke();
    }
    private async void CloseTab_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TerminalTabViewModel model } && RequestCloseTabAsync is { } close)
            await close(model);
        e.Handled = true;
    }

    private async void OnWorkspaceKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.KeyModifiers)
        {
            case KeyModifiers.Control | KeyModifiers.Shift when e.Key == Key.T:
                RequestNewTab?.Invoke(); e.Handled = true;
                break;
            case KeyModifiers.Control | KeyModifiers.Shift when e.Key == Key.W
                                                                && TabStrip.SelectedItem is TerminalTabViewModel selected && RequestCloseTabAsync is { } close:
                e.Handled = true; await close(selected);
                break;
            case KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift)
                when e.Key == Key.Tab && Tabs.Count > 0:
            {
                var direction = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1;
                TabStrip.SelectedIndex = (TabStrip.SelectedIndex + direction + Tabs.Count) % Tabs.Count;
                e.Handled = true;
                break;
            }
        }
    }
}

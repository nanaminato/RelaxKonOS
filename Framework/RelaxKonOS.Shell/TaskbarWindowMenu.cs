using Avalonia;
using Avalonia.Automation;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Controls.Primitives;
using RelaxKonOS.Core.Windows;

namespace RelaxKonOS.Shell;

/// <summary>Build the window list on demand so renamed and closed windows are reflected immediately.</summary>
public sealed class TaskbarWindowMenu : ContextMenu
{
    private readonly Func<IReadOnlyList<ShellTaskbarWindow>> _windows;
    private readonly Action<WindowId> _activate;
    private readonly Action<WindowId> _close;
    private readonly Func<string> _closeLabel;
    private readonly Func<string> _minimizedLabel;
    private readonly Func<string> _activeLabel;
    private readonly Func<string> _attentionLabel;
    private readonly Func<string> _noMatchesLabel;
    private readonly Func<MenuItem> _pin;
    private Button? _opener;

    protected override Type StyleKeyOverride => typeof(ContextMenu);

    public TaskbarWindowMenu(Func<IReadOnlyList<ShellTaskbarWindow>> windows,
        Action<WindowId> activate, Action<WindowId> close, Func<string> closeLabel, Func<string> minimizedLabel, Func<string> activeLabel, Func<string> attentionLabel, Func<string> noMatchesLabel, Func<MenuItem> pin)
    {
        Placement = PlacementMode.Top;
        _windows = windows;
        _activate = activate;
        _close = close;
        _closeLabel = closeLabel;
        _minimizedLabel = minimizedLabel;
        _activeLabel = activeLabel;
        _attentionLabel = attentionLabel;
        _noMatchesLabel = noMatchesLabel;
        _pin = pin;
        Opening += (_, _) => Populate(_windows());
        ContextMenuKeyboard.HandleRelease(this);
        Closed += (_, _) => _opener = null;
        AddHandler(KeyDownEvent, ReturnToOpener, RoutingStrategies.Tunnel);
    }

    private void ReturnToOpener(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || _opener is not { } opener ||
            (e.Key != Key.Escape && !(Placement == PlacementMode.Right && e.Key == Key.Left)) ||
            e.Source is not MenuItem { IsSubMenuOpen: false } row || !Items.Contains(row)) return;

        // Submenus handle their own return key. Only the top level returns to the dock.
        e.Handled = true;
        Close();
        if (opener.IsEffectivelyVisible && opener.IsEffectivelyEnabled)
            opener.Focus(NavigationMethod.Tab);
    }

    public bool TryOpenGroup(Button button) => OpenForButton(button, groupsOnly: true);

    internal bool OpenForButton(Button button, bool groupsOnly = false)
    {
        var current = _windows();
        if (groupsOnly && current.Count < 2) return false;
        // Pointer paging can leave a focused button offscreen. Complete scrolling
        // before the popup calculates its placement relative to the button.
        if (button.IsFocused && button.FindAncestorOfType<ScrollViewer>() is { } strip)
        {
            button.BringIntoView();
            strip.UpdateLayout();
        }
        // ContextMenu.Open does not raise the context-request Opening event.
        Populate(current);
        Open(button);
        if (IsOpen) _opener = button;
        if (current.Count < 2)
        {
            Items.OfType<MenuItem>().FirstOrDefault(item => item.IsEffectivelyEnabled && item.IsVisible)
                ?.Focus(NavigationMethod.Tab);
            return true;
        }
        var preferred = current.FirstOrDefault(window => window.IsActive)
            ?? current.FirstOrDefault(window => window.HasOpenDialog)
            ?? current.FirstOrDefault(window => !window.IsMinimized)
            ?? current[0];
        var target = Items.OfType<MenuItem>().First(item => Equals(item.Tag, preferred.Id));
        if (target.Focus(NavigationMethod.Tab))
        {
            // Scrolling reveals the menu's scroll buttons, which reduce the available viewport.
            UpdateLayout();
            target.BringIntoView();
        }
        return true;
    }

    private void Populate(IReadOnlyList<ShellTaskbarWindow> current)
    {
        var items = new List<Control>();
        if (current.Count > 1)
        {
            items.AddRange(CreateWindowItems(current, id => InvokeWindow(id, close: false), _minimizedLabel(), _activeLabel(), _attentionLabel(), _noMatchesLabel()));
            items.Add(new Separator());
        }
        items.Add(_pin());
        if (current.Count > 0)
        {
            var label = _closeLabel();
            var close = new MenuItem { Header = label, IsEnabled = current.Any(window => !window.HasOpenDialog) };
            if (current.Count == 1)
            {
                var target = current[0];
                var name = $"{label} {target.Title}";
                AutomationProperties.SetName(close, name);
                DescribeWindow(close, target, name, _minimizedLabel(), _activeLabel(), _attentionLabel());
                GuardWindowKeys([close]);
                close.Click += (_, _) => InvokeWindow(target.Id, close: true);
            }
            else
            {
                close.ItemsSource = CreateWindowItems(current, id => InvokeWindow(id, close: true), _minimizedLabel(), _activeLabel(), _attentionLabel(), _noMatchesLabel(), label);
                close.AddHandler(KeyDownEvent, (_, e) =>
                {
                    if (e.Handled || !close.IsSubMenuOpen || e.Key != Key.Escape ||
                        e.KeyModifiers != KeyModifiers.None) return;
                    e.Handled = true;
                    close.IsSubMenuOpen = false;
                    if (close.Focus(NavigationMethod.Directional)) close.BringIntoView();
                }, RoutingStrategies.Tunnel);
            }
            items.Add(close);
        }
        ItemsSource = items;
    }

    /// <summary>Build searchable rows for one menu opening. The caller revalidates the selected window ID.</summary>
    public static MenuItem[] CreateWindowItems(IReadOnlyList<ShellTaskbarWindow> windows, Action<WindowId> action, string minimizedLabel, string activeLabel, string attentionLabel, string noMatchesLabel, string? label = null)
    {
        var excerpts = new Dictionary<string, string>(StringComparer.Ordinal);
        var tails = WindowTitleSearch.DistinctFileTitles(windows.Select(window => window.Title), excerpts);
        var numbers = WindowTitleSearch.DuplicateNumbers(windows.Select(window => window.Title).ToArray());
        var titles = new TextBlock[windows.Count];
        var rows = windows.Select((window, index) => WindowItem(window, action, minimizedLabel, activeLabel, attentionLabel, label,
            tails.Contains(window.Title), numbers[index], out titles[index])).ToArray();
        var display = windows.Select(window => window.Title).ToArray();
        MenuItem? missed = null;
        void ShowMiss(int index)
        {
            missed = rows[index];
            var name = titles[index];
            name.Text = name.TextTrimming == TextTrimming.LeadingCharacterEllipsis
                ? $"{display[index]} · {noMatchesLabel}" : $"{noMatchesLabel} · {display[index]}";
            AutomationProperties.SetHelpText(missed, noMatchesLabel);
        }
        void Restore(int index)
        {
            titles[index].Text = display[index];
            if (missed != rows[index]) return;
            missed = null;
            var window = windows[index];
            AutomationProperties.SetHelpText(rows[index], window.IsActive ? activeLabel :
                window.HasOpenDialog ? attentionLabel : window.IsMinimized ? minimizedLabel : null);
        }
        for (var i = 0; i < rows.Length; i++)
        {
            var index = i;
            var title = titles[index];
            if (excerpts.TryGetValue(display[index], out var excerpt))
            {
                title.Loaded += (_, _) =>
                {
                    if (title.Text != windows[index].Title || !title.TextLayout.TextLines.Any(line => line.HasCollapsed)) return;
                    display[index] = excerpt;
                    title.Text = excerpt;
                };
            }
            rows[index].LostFocus += (_, _) => Restore(index);
        }
        GuardWindowKeys(rows, row => row == missed);
        var search = new WindowTitleSearch();
        var numbered = windows.Select((window, index) => (window, number: numbers[index]))
            .Where(pair => pair.number != null)
            .ToDictionary(pair => pair.window.Id, pair => $"{pair.window.Title} {pair.number}");
        string SearchTitle(ShellTaskbarWindow window) =>
            search.IncludesWindowNumber && numbered.TryGetValue(window.Id, out var title) ? title : window.Title;
        foreach (var row in rows)
        {
            row.AddHandler(KeyDownEvent, Navigate, RoutingStrategies.Tunnel);
            // Never redirect typing into the destructive submenu or the pin command.
            if (label is null) row.AddHandler(TextInputEvent, FindWindow, RoutingStrategies.Tunnel);
        }
        return rows;

        void FindWindow(object? sender, TextInputEventArgs e)
        {
            if (sender is not MenuItem { IsFocused: true } || string.IsNullOrWhiteSpace(e.Text) ||
                e.Text.Any(char.IsControl)) return;
            e.Handled = true;
            var index = search.Find(e.Text, windows, SearchTitle);
            if (index < 0)
            {
                var current = Array.IndexOf(rows, (MenuItem)sender);
                ShowMiss(current);
                return;
            }
            FocusMatch(index);
        }

        void FocusMatch(int index)
        {
            var target = rows[index];
            if (target == missed) Restore(index);
            if (target.Focus(NavigationMethod.Directional))
            {
                // A matching filename can be beyond the ellipsis of a long shared path.
                var title = titles[index];
                if (title.Text != windows[index].Title || title.TextLayout.TextLines.Any(line => line.HasCollapsed))
                {
                    title.Text = search.RevealMatch(windows[index].Title, windows.Select(window => window.Title), title);
                }
                target.UpdateLayout();
                target.BringIntoView();
            }
        }

        void Navigate(object? sender, KeyEventArgs e)
        {
            if (label is null && e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None &&
                sender is MenuItem { IsFocused: true } row)
            {
                var rowIndex = Array.IndexOf(rows, row);
                if (!search.TryCorrect(windows, SearchTitle, rowIndex, out var corrected))
                {
                    if (row != missed) return;
                    search.Reset();
                }
                e.Handled = true;
                if (corrected >= 0) FocusMatch(corrected);
                else if (search.HasMissedQuery) ShowMiss(rowIndex);
                else Restore(rowIndex);
                return;
            }
            if (label is null && search.IsCycleShortcut(e.Key, e.KeyModifiers) &&
                sender is MenuItem { IsFocused: true } focused)
            {
                var match = search.FindNext(windows, SearchTitle,
                    Array.IndexOf(rows, focused), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                if (match >= 0) FocusMatch(match);
                e.Handled = true;
                return;
            }
            if (e.KeyModifiers == KeyModifiers.None &&
                e.Key is Key.Home or Key.End or Key.Up or Key.Down or Key.PageUp or Key.PageDown)
            {
                search.Reset();
                // At a list boundary navigation can keep focus, so LostFocus won't restore the title.
                var focusedIndex = Array.IndexOf(rows, (MenuItem)sender!);
                Restore(focusedIndex);
            }
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Home or Key.End or Key.PageUp or Key.PageDown) ||
                sender is not MenuItem current || current.FindAncestorOfType<ScrollViewer>() is not { } scroll ||
                current.Bounds.Height <= 0) return;

            // Keep paging within this window list, away from the pin and close commands.
            var step = Math.Max(1, (int)(scroll.Viewport.Height / current.Bounds.Height) - 1);
            var enabled = rows.Where(row => row.IsEnabled).ToArray();
            var index = Array.IndexOf(enabled, current);
            if (index < 0) return;
            var target = e.Key switch
            {
                Key.Home => enabled[0],
                Key.End => enabled[^1],
                Key.PageUp => enabled[Math.Max(0, index - step)],
                _ => enabled[Math.Min(enabled.Length - 1, index + step)],
            };
            e.Handled = true;
            if (target.Focus(NavigationMethod.Directional))
            {
                scroll.UpdateLayout();
                target.BringIntoView();
            }
        }
    }

    private static void GuardWindowKeys(MenuItem[] rows, Func<MenuItem, bool>? blocked = null)
    {
        // A held key can repeat without its modifier after focus moves to another row.
        var enterHeld = false;
        var spaceHeld = false;
        foreach (var row in rows)
        {
            row.AddHandler(KeyDownEvent, Down, RoutingStrategies.Tunnel);
            row.AddHandler(KeyUpEvent, Up, RoutingStrategies.Tunnel);
        }

        void Down(object? sender, KeyEventArgs e)
        {
            var suppress = e.KeyModifiers != KeyModifiers.None || sender is MenuItem item && blocked?.Invoke(item) == true;
            if (e.Key == Key.Enter && (enterHeld || suppress))
                enterHeld = e.Handled = true;
            else if (e.Key == Key.Space && (spaceHeld || suppress))
                spaceHeld = e.Handled = true;
            else if (e.KeyModifiers != KeyModifiers.None &&
                     e.Key is Key.Home or Key.End or Key.Up or Key.Down or Key.PageUp or Key.PageDown)
                e.Handled = true;
        }

        void Up(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && enterHeld) { enterHeld = false; e.Handled = true; }
            if (e.Key == Key.Space && spaceHeld) { spaceHeld = false; e.Handled = true; }
        }
    }

    private static MenuItem WindowItem(ShellTaskbarWindow window, Action<WindowId> action, string minimizedLabel, string activeLabel, string attentionLabel, string? actionLabel, bool showTail, string? number, out TextBlock title)
    {
        var label = new TextBlock
        {
            Text = window.Title, MaxWidth = 280,
            TextTrimming = showTail ? TextTrimming.LeadingCharacterEllipsis : TextTrimming.CharacterEllipsis,
            FontWeight = window.IsActive ? FontWeight.SemiBold : FontWeight.Normal,
        };
        title = label;
        var item = new MenuItem { Header = label, Tag = window.Id };
        var name = window.Title;
        if (number != null)
        {
            // Keep the number outside the text replaced by search or truncated by the menu.
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), MaxWidth = 280 };
            var badge = new TextBlock { Text = number, Margin = new Thickness(8, 0, 0, 0), FontWeight = FontWeight.SemiBold };
            Grid.SetColumn(badge, 1);
            item.Header = header;
            header.Children.Add(label);
            header.Children.Add(badge);
            name = $"{name} {number}";
        }
        AutomationProperties.SetName(item, actionLabel is null ? name : $"{actionLabel} {name}");
        if (window.HasOpenDialog && !window.IsActive)
            item.Icon = new TextBlock { Text = "!", FontWeight = FontWeight.Bold, IsHitTestVisible = false };
        else if (window.IsMinimized)
            item.Icon = new TextBlock { Text = "−", FontSize = 16, IsHitTestVisible = false };
        else if (window.IsActive)
        {
            var marker = new Avalonia.Controls.Shapes.Ellipse { Width = 8, Height = 8, IsHitTestVisible = false };
            marker.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, item.GetObservable(ForegroundProperty));
            item.Icon = marker;
        }
        DescribeWindow(item, window, name, minimizedLabel, activeLabel, attentionLabel);
        item.IsEnabled = actionLabel is null || !window.HasOpenDialog;
        item.Click += (_, _) => { if (item.IsEnabled) action(window.Id); };
        return item;
    }

    private static void DescribeWindow(MenuItem item, ShellTaskbarWindow window, string text, string minimizedLabel, string activeLabel, string attentionLabel)
    {
        var state = window.IsActive ? activeLabel : window.HasOpenDialog ? attentionLabel : window.IsMinimized ? minimizedLabel : null;
        if (state != null) AutomationProperties.SetHelpText(item, state);
        ToolTip.SetTip(item, state == null ? text : $"{text} · {state}");
    }

    private void InvokeWindow(WindowId id, bool close)
    {
        Close();
        // An owner can acquire a dialog while this menu is open.
        if (_windows().FirstOrDefault(window => window.Id == id) is not { } target) return;
        if (!close) _activate(id);
        else if (!target.HasOpenDialog) _close(id);
    }
}

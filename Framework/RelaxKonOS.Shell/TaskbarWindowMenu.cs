using System.Globalization;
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
    private readonly Func<MenuItem> _pin;

    protected override Type StyleKeyOverride => typeof(ContextMenu);

    public TaskbarWindowMenu(Func<IReadOnlyList<ShellTaskbarWindow>> windows,
        Action<WindowId> activate, Action<WindowId> close, Func<string> closeLabel, Func<MenuItem> pin)
    {
        Placement = PlacementMode.Top;
        _windows = windows;
        _activate = activate;
        _close = close;
        _closeLabel = closeLabel;
        _pin = pin;
        Opening += (_, _) => Populate(_windows());
    }

    public bool TryOpenGroup(Button button)
    {
        var current = _windows();
        if (current.Count < 2) return false;
        // ContextMenu.Open does not raise the context-request Opening event.
        Populate(current);
        Open(button);
        var active = current.FirstOrDefault(window => window.IsActive) ?? current[0];
        var target = Items.OfType<MenuItem>().First(item => Equals(item.Tag, active.Id));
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
            items.AddRange(WindowItems(current, _activate));
            items.Add(new Separator());
        }
        items.Add(_pin());
        if (current.Count > 0)
        {
            var label = _closeLabel();
            var close = new MenuItem { Header = label };
            if (current.Count == 1)
            {
                var id = current[0].Id;
                AutomationProperties.SetName(close, $"{label} {current[0].Title}");
                close.Click += (_, _) => InvokeWindow(id, _close);
            }
            else
                close.ItemsSource = WindowItems(current, _close, label);
            items.Add(close);
        }
        ItemsSource = items;
    }

    private MenuItem[] WindowItems(IReadOnlyList<ShellTaskbarWindow> windows, Action<WindowId> action, string? label = null)
    {
        var rows = windows.Select(window => WindowItem(window, action, label)).ToArray();
        var search = new WindowTitleSearch();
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
            var index = search.Find(e.Text, windows, static window => window.Title);
            if (index < 0)
            {
                if (sender is MenuItem { Header: TextBlock title } row)
                    title.Text = windows[Array.IndexOf(rows, row)].Title;
                return;
            }
            FocusMatch(index);
        }

        void FocusMatch(int index)
        {
            var target = rows[index];
            if (target.Focus(NavigationMethod.Directional))
            {
                // A matching filename can be beyond the ellipsis of a long shared path.
                if (target.Header is TextBlock title && title.TextLayout.TextLines.Any(line => line.HasCollapsed))
                {
                    var full = windows[index].Title;
                    var suffix = search.RevealMatch(full);
                    // Distinguish long titles that would otherwise show the same suffix.
                    if (suffix != full && windows.Any(other => other.Id != windows[index].Id &&
                        search.RevealMatch(other.Title) == suffix))
                    {
                        var prefix = full[..(full.Length - suffix.Length + 1)];
                        var offsets = StringInfo.ParseCombiningCharacters(prefix);
                        var end = offsets.Length > 12 ? offsets[12] : prefix.Length;
                        title.Text = prefix[..end].TrimEnd() + suffix;
                        UpdateLayout();
                        if (title.TextLayout.TextLines.Any(line => line.HasCollapsed)) title.Text = suffix;
                    }
                    else title.Text = suffix;
                }
                UpdateLayout();
                target.BringIntoView();
            }
        }

        void Navigate(object? sender, KeyEventArgs e)
        {
            if (label is null && e.Key == Key.F3 && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift &&
                sender is MenuItem { IsFocused: true } focused)
            {
                var match = search.FindNext(windows, static window => window.Title,
                    Array.IndexOf(rows, focused), e.KeyModifiers == KeyModifiers.Shift);
                if (match >= 0) FocusMatch(match);
                e.Handled = true;
                return;
            }
            if (e.Key is Key.Home or Key.End or Key.Up or Key.Down or Key.PageUp or Key.PageDown)
                search.Reset();
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Home or Key.End or Key.PageUp or Key.PageDown) ||
                sender is not MenuItem current || current.FindAncestorOfType<ScrollViewer>() is not { } scroll ||
                current.Bounds.Height <= 0) return;

            // Keep paging within this window list, away from the pin and close commands.
            var step = Math.Max(1, (int)(scroll.Viewport.Height / current.Bounds.Height) - 1);
            var index = Array.IndexOf(rows, current);
            var target = e.Key switch
            {
                Key.Home => rows[0],
                Key.End => rows[^1],
                Key.PageUp => rows[Math.Max(0, index - step)],
                _ => rows[Math.Min(rows.Length - 1, index + step)],
            };
            e.Handled = true;
            if (target.Focus(NavigationMethod.Directional))
            {
                scroll.UpdateLayout();
                target.BringIntoView();
            }
        }
    }

    private MenuItem WindowItem(ShellTaskbarWindow window, Action<WindowId> action, string? actionLabel = null)
    {
        var label = new TextBlock
        {
            Text = window.Title, MaxWidth = 280, TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = window.IsActive ? FontWeight.SemiBold : FontWeight.Normal,
        };
        var item = new MenuItem { Header = label, Tag = window.Id };
        AutomationProperties.SetName(item, actionLabel is null ? window.Title : $"{actionLabel} {window.Title}");
        ToolTip.SetTip(item, window.Title);
        item.LostFocus += (_, _) => label.Text = window.Title;
        item.Click += (_, _) => InvokeWindow(window.Id, action);
        return item;
    }

    private void InvokeWindow(WindowId id, Action<WindowId> action)
    {
        Close();
        if (_windows().Any(window => window.Id == id)) action(id);
    }
}

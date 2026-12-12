using Avalonia.Automation;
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
            items.AddRange(current.Select(window => WindowItem(window, _activate)));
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
                close.ItemsSource = current.Select(window => WindowItem(window, _close, label)).ToArray();
            items.Add(close);
        }
        ItemsSource = items;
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
        item.Click += (_, _) => InvokeWindow(window.Id, action);
        return item;
    }

    private void InvokeWindow(WindowId id, Action<WindowId> action)
    {
        Close();
        if (_windows().Any(window => window.Id == id)) action(id);
    }
}

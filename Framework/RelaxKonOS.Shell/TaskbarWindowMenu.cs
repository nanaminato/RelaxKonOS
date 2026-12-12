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
    private readonly Func<MenuItem> _pin;

    protected override Type StyleKeyOverride => typeof(ContextMenu);

    public TaskbarWindowMenu(Func<IReadOnlyList<ShellTaskbarWindow>> windows,
        Action<WindowId> activate, Func<MenuItem> pin)
    {
        Placement = PlacementMode.Top;
        _windows = windows;
        _activate = activate;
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
        if (Items[0] is MenuItem first) first.Focus(NavigationMethod.Tab);
        return true;
    }

    private void Populate(IReadOnlyList<ShellTaskbarWindow> current)
    {
        var items = new List<Control>();
        if (current.Count > 1)
        {
            foreach (var window in current)
            {
                var label = new TextBlock
                {
                    Text = window.Title, MaxWidth = 280, TextTrimming = TextTrimming.CharacterEllipsis,
                    FontWeight = window.IsActive ? FontWeight.SemiBold : FontWeight.Normal,
                };
                var item = new MenuItem { Header = label, Tag = window.Id };
                AutomationProperties.SetName(item, window.Title);
                ToolTip.SetTip(item, window.Title);
                item.Click += (_, _) =>
                {
                    Close();
                    _activate(window.Id);
                };
                items.Add(item);
            }
            items.Add(new Separator());
        }
        items.Add(_pin());
        ItemsSource = items;
    }
}

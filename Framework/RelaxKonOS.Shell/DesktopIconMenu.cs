using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace RelaxKonOS.Shell;

/// <summary>Open keyboard menus on the selection even when Ctrl navigation moved focus away.</summary>
public sealed class DesktopIconMenu : ContextMenu
{
    private readonly Func<System.Collections.IEnumerable?> _entries;
    protected override Type StyleKeyOverride => typeof(ContextMenu);

    public DesktopIconMenu(Func<System.Collections.IEnumerable?> entries)
    {
        _entries = entries;
        Opening += (_, _) => Populate();
    }

    private void Populate() => ItemsSource = _entries();

    /// <summary>A marquee leaves focus on the wallpaper, not on any of the selected icons.</summary>
    public static void AttachWallpaperShortcuts(Control wallpaper, Control icons, Func<Button, bool> selected,
        Action showProperties)
    {
        var search = new WindowTitleSearch();
        // The wallpaper may also contain the window host. Only handle wallpaper and icon input.
        wallpaper.AddHandler(InputElement.TextInputEvent, FindIcon, RoutingStrategies.Tunnel);
        icons.AddHandler(InputElement.TextInputEvent, FindIcon, RoutingStrategies.Tunnel);
        icons.AddHandler(InputElement.PointerPressedEvent, (_, _) => search.Reset(), RoutingStrategies.Tunnel);
        icons.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown
                or Key.Escape or Key.Tab or Key.Enter or Key.Space or Key.F6 || e.KeyModifiers.HasFlag(KeyModifiers.Control))
                search.Reset();
        }, RoutingStrategies.Tunnel);

        void FindIcon(object? sender, TextInputEventArgs e)
        {
            if (e.Handled || !icons.IsEffectivelyVisible || string.IsNullOrWhiteSpace(e.Text) || e.Text.Any(char.IsControl))
                return;
            if (sender == wallpaper)
            {
                if (e.Source != wallpaper || !wallpaper.IsFocused) return;
                search.Reset();
            }
            else if (e.Source is not Button { IsFocused: true } source || !source.Classes.Contains("desktop-shortcut"))
                return;

            var buttons = icons.GetVisualDescendants().OfType<Button>()
                .Where(b => b.Classes.Contains("desktop-shortcut") && b.IsEffectivelyVisible && b.IsEffectivelyEnabled)
                .ToArray();
            var index = search.Find(e.Text, buttons, b => b.DataContext is ShellDesktopEntry entry
                ? entry.DisplayName : AutomationProperties.GetName(b) ?? string.Empty);
            if (index < 0) return;
            var target = buttons[index];
            if (!target.IsFocused && !target.Focus(NavigationMethod.Directional)) return;
            target.BringIntoView();
            e.Handled = true;
        }

        wallpaper.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Source != wallpaper || !icons.IsEffectivelyVisible) return;
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Alt)
            {
                e.Handled = true;
                showProperties();
            }
            else if (e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift &&
                     icons.GetVisualDescendants().OfType<Button>().FirstOrDefault(selected) is { } target)
                OpenMenu(e, target);
        }, RoutingStrategies.Tunnel);
    }

    public static bool TryOpen(KeyEventArgs args, Control surface, Button focused,
        Func<Button, bool> isSelected, Action selectFocused)
    {
        if (args.Key != Key.F10 || args.KeyModifiers != KeyModifiers.Shift) return false;

        var target = isSelected(focused) ? focused :
            surface.GetVisualDescendants().OfType<Button>().FirstOrDefault(isSelected);
        if (target is null)
        {
            selectFocused();
            target = focused;
        }
        return OpenMenu(args, target);
    }

    private static bool OpenMenu(KeyEventArgs args, Button target)
    {
        if (target.ContextMenu is not DesktopIconMenu menu) return false;

        args.Handled = true;
        target.BringIntoView();
        // Open(target) bypasses the pointer context request and its Opening event.
        menu.Populate();
        var placement = menu.Placement;
        menu.Placement = PlacementMode.Bottom;
        try { menu.Open(target); }
        finally { menu.Placement = placement; }
        menu.Items.OfType<MenuItem>().FirstOrDefault(item =>
            item.IsVisible && item.IsEffectivelyEnabled && item.Focusable)?.Focus(NavigationMethod.Tab);
        return true;
    }
}

using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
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

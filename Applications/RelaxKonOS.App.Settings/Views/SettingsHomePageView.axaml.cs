using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.Settings.Views;

public partial class SettingsHomePageView : UserControl
{
    public SettingsHomePageView() => InitializeComponent();

    public event EventHandler<string>? RouteRequested;

    private void OnPinClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: string route } pin || DataContext is not SettingsHomePageContent home) return;
        var pinnedIndex = PinnedLinks.GetVisualDescendants().OfType<Button>()
            .Where(b => b.Classes.Contains("home-pin")).ToList().IndexOf(pin);
        home.TogglePin(route);
        UpdateLayout();
        var buttons = this.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible);
        var target = buttons.FirstOrDefault(b => b.Classes.Contains("home-pin") && Equals(b.Tag, route));
        // Some pages only appear while pinned. Stay in the same slot, or move up at the end.
        if (target is null && pinnedIndex >= 0 && PinnedLinks.ItemCount > 0)
        {
            var index = Math.Min(pinnedIndex, PinnedLinks.ItemCount - 1);
            target = PinnedLinks.GetVisualDescendants().OfType<Button>()
                .Where(b => b.Classes.Contains("home-pin")).ElementAtOrDefault(index);
        }
        target ??= buttons.FirstOrDefault(b => b.Classes.Contains("settings-link"));
        target?.Focus(NavigationMethod.Directional);
        target?.BringIntoView();
    }

    private void OnRouteClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string route })
            RouteRequested?.Invoke(this, route);
    }
}

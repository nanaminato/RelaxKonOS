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
        if (sender is not Button { Tag: string route } || DataContext is not SettingsHomePageContent home) return;
        home.TogglePin(route);
        UpdateLayout();
        var buttons = this.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible);
        var target = buttons.FirstOrDefault(b => b.Classes.Contains("home-pin") && Equals(b.Tag, route))
            ?? buttons.FirstOrDefault(b => b.Classes.Contains("settings-link"));
        target?.Focus(NavigationMethod.Directional);
        target?.BringIntoView();
    }

    private void OnRouteClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string route })
            RouteRequested?.Invoke(this, route);
    }
}

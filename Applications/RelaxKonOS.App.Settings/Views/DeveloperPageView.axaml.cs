using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;

public partial class DeveloperPageView : UserControl
{
    public DeveloperPageView()
    {
        InitializeComponent();
        DetachedFromVisualTree += (_, _) => Conceal();
    }

    private void Conceal()
    {
        if (DataContext is IDeveloperPage page)
            page.DeveloperMode.ShowToken = page.DeveloperMode.ConfirmRegenerate = false;
    }

    private void RequestRegenerate(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not IDeveloperPage page || !page.DeveloperMode.IsEnabled) return;
        page.DeveloperMode.ShowToken = false;
        page.DeveloperMode.ConfirmRegenerate = true;
        CancelToken.Focus();
    }

    private void CancelRegenerate(object? sender, RoutedEventArgs e)
    {
        Conceal();
        RequestToken.Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape || DataContext is not IDeveloperPage page) return;
        if (page.DeveloperMode.ConfirmRegenerate) CancelRegenerate(this, e);
        else if (page.DeveloperMode.ShowToken) { Conceal(); Reveal.Focus(); }
        else return;
        e.Handled = true;
    }
}

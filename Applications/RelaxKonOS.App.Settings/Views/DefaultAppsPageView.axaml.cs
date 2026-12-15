using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;

namespace RelaxKonOS.App.Settings.Views;

public partial class DefaultAppsPageView : UserControl
{
    public DefaultAppsPageView() => InitializeComponent();

    private void FocusCancel(object? sender, RoutedEventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!CancelReset.IsEffectivelyVisible) return;
            CancelReset.Focus();
            CancelReset.BringIntoView();
        });

    private void FocusExisting(object? sender, RoutedEventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!IsEffectivelyVisible) return;
            if (Choice.IsEffectivelyEnabled && Choice.IsVisible) Choice.Focus(NavigationMethod.Directional);
            else TypeInput.Focus(NavigationMethod.Directional);
        });

    private void FocusEditor(object? sender, RoutedEventArgs e)
    {
        TypeInput.BringIntoView();
        TypeInput.Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape || DataContext is not DefaultAppsPageContent model) return;
        if (model.ConfirmReset) model.CancelResetCommand.Execute(null);
        else if (model.HasDraft) model.CancelCommand.Execute(null);
        else return;
        e.Handled = true;
    }
}

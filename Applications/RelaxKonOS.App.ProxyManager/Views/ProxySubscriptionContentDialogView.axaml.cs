using RelaxKonOS.App.ProxyManager;
using Avalonia.Controls;
using Avalonia.Interactivity;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.ProxyManager.Views;

public partial class ProxySubscriptionContentDialogView : UserControl
{
    private readonly ModalDialog<bool> _dialog;

    public ProxySubscriptionContentDialogView(ProxyManagerViewModel viewModel, ModalDialog<bool> dialog)
    {
        this._dialog = dialog;
        InitializeComponent();
        DataContext = viewModel;
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => _dialog.Close(true);
}

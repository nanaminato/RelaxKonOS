using RelaxKonOS.App.ProxyManager;
using Avalonia.Controls;
using Avalonia.Interactivity;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.ProxyManager.Views;

public partial class ProxyNetworkSettingsDialogView : UserControl
{
    private readonly ModalDialog<bool> _dialog;
    private readonly ProxySettingsDto? _settingsBeforeOpening;

    public ProxyNetworkSettingsDialogView(ProxyManagerViewModel viewModel, ModalDialog<bool> dialog)
    {
        this._dialog = dialog;
        _settingsBeforeOpening = viewModel.CapturePendingSettings();
        InitializeComponent();
        DataContext = viewModel;
    }

    private void Cancel_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is ProxyManagerViewModel viewModel) viewModel.RestorePendingSettings(_settingsBeforeOpening);
        _dialog.Cancel();
    }

    private async void Save_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is ProxyManagerViewModel viewModel && viewModel.SaveSettingsCommand.CanExecute(null))
            await viewModel.SaveSettingsCommand.ExecuteAsync(null);
        _dialog.Close(true);
    }
}

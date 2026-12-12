using Avalonia.Controls;
using Avalonia.Interactivity;

using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Docker.Views;

internal partial class DockerResourceDetailsDialogView : UserControl
{
    private readonly DockerManagerViewModel _viewModel;
    private readonly ModalDialog<bool> _dialog;

    public DockerResourceDetailsDialogView(DockerManagerViewModel viewModel, ModalDialog<bool> dialog)
    {
        _viewModel = viewModel;
        _dialog = dialog;
        InitializeComponent();
        DataContext = viewModel;
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => _dialog.Close(true);
    private async void Copy_Click(object? sender, RoutedEventArgs e) =>
        await DockerDetailsCopy.CopyAsync(CopyAll, CopyStatus, _viewModel.Labels, _viewModel.ResourceDetailsText);
}

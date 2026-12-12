using Avalonia.Controls;
using Avalonia.Interactivity;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Docker.Views;

internal partial class DockerUnavailableDialogView : UserControl
{
    private readonly DockerManagerViewModel _viewModel;
    private readonly ModalDialog<bool> _dialog;

    public DockerUnavailableDialogView(DockerManagerViewModel viewModel, ModalDialog<bool> dialog)
    {
        _viewModel = viewModel;
        _dialog = dialog;
        InitializeComponent();
        DataContext = viewModel;
    }

    private async void Refresh_Click(object? sender, RoutedEventArgs e)
    {
        if (Checking.IsVisible) return;
        Refresh.IsEnabled = Problem.IsVisible = false;
        Checking.IsVisible = true;
        var problem = await _viewModel.CheckEngineAsync(_dialog.Result);
        if (_dialog.Result.IsCompleted) return;
        Checking.IsVisible = false;
        Refresh.IsEnabled = true;
        if (problem is null)
        {
            _dialog.Close(true);
            return;
        }
        Problem.Text = problem;
        Problem.IsVisible = true;
        Refresh.Focus();
        Problem.BringIntoView();
    }

    private void Confirm_Click(object? sender, RoutedEventArgs e) => _dialog.Close(true);
}

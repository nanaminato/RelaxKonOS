using Avalonia.Controls;
using Avalonia.Interactivity;
using RelaxKonOS.AppSDK;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Docker.Views;

internal partial class DockerContainerDialogView : UserControl
{
    private readonly DockerManagerViewModel _viewModel;
    private readonly ModalDialog<bool> _dialog;
    private readonly Func<string, Task<bool>> _confirm;
    private bool _creating;

    public DockerContainerDialogView(DockerManagerViewModel vm, ModalDialog<bool> dialog, IExternalAppWindowHandle owner)
    {
        _viewModel = vm;
        _dialog = dialog;
        _confirm = message => owner.ConfirmNestedAsync(dialog, vm.Labels.Get("docker.container.create"),
            message, vm.Labels.Get("docker.container.create"));
        InitializeComponent();
        DataContext = vm;
        var original = Draft;
        SizeChanged += (_, e) => Identity.Columns = Runtime.Columns = Connectivity.Columns = e.NewSize.Width < 560 ? 1 : 2;
        Loaded += (_, _) => NameField.Focus();
        NameField.TextChanged += (_, _) => UpdateActions();
        ImageField.TextChanged += (_, _) => UpdateActions();
        UpdateActions();
        dialog.CanCancelAsync = async () =>
        {
            if (_creating) return false;
            if (Draft == original) return true;
            var labels = vm.Labels;
            if (!await owner.ConfirmNestedAsync(dialog, labels.Get("common.discard_title"),
                labels.Get("common.discard_message"), labels.Get("common.discard")) || _creating) return false;
            (vm.ContainerName, vm.ContainerImage, vm.ContainerNetwork, vm.ContainerRestartPolicy,
                vm.ContainerPorts, vm.ContainerMounts, vm.ContainerEnvironment, vm.ContainerArguments) = original;
            return true;
        };
    }

    private (string, string, string, string, string, string, string, string) Draft =>
        (_viewModel.ContainerName, _viewModel.ContainerImage, _viewModel.ContainerNetwork, _viewModel.ContainerRestartPolicy,
            _viewModel.ContainerPorts, _viewModel.ContainerMounts, _viewModel.ContainerEnvironment, _viewModel.ContainerArguments);

    private void UpdateActions()
    {
        Form.IsEnabled = Cancel.IsEnabled = !_creating;
        Create.IsEnabled = !_creating && !string.IsNullOrWhiteSpace(NameField.Text) && !string.IsNullOrWhiteSpace(ImageField.Text);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => _dialog.Cancel();

    private async void Create_Click(object? sender, RoutedEventArgs e)
    {
        if (_creating || !Create.IsEnabled) return;
        _creating = true;
        Failure.IsVisible = false;
        UpdateActions();
        if (await _viewModel.TryCreateContainerAsync(_confirm))
        {
            _dialog.Close(true);
            return;
        }
        _creating = false;
        UpdateActions();
        Failure.Text = _viewModel.StatusText.Resolve();
        Failure.IsVisible = !string.IsNullOrEmpty(Failure.Text);
        if (Failure.IsVisible) Failure.BringIntoView();
    }
}

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Docker.Views;

internal enum DockerResourceAction { PullImage, Network, Volume }

internal partial class DockerResourceDialogView : UserControl
{
    private readonly DockerManagerViewModel _vm;
    private readonly ModalDialog<bool> _dialog;
    private readonly DockerResourceAction _action;
    private readonly Func<string, Task<bool>> _confirmCreation;
    private bool _pending;

    public DockerResourceDialogView(DockerManagerViewModel vm, ModalDialog<bool> dialog,
        IExternalAppWindowHandle owner, DockerResourceAction action)
    {
        _vm = vm;
        _dialog = dialog;
        _action = action;
        InitializeComponent();
        DataContext = vm;
        var labels = vm.Labels;
        var creation = labels.Get(action switch
        {
            DockerResourceAction.Volume => "docker.volume.create",
            DockerResourceAction.PullImage => "docker.image.pull",
            _ => "docker.network.create"
        });
        _confirmCreation = message => owner.ConfirmNestedAsync(dialog, creation, message, creation);
        if (action == DockerResourceAction.PullImage)
        {
            FieldLabel.Text = labels.Get("docker.image.reference");
            ValueField.PlaceholderText = labels.Get("docker.image.placeholder");
            Submit.Content = labels.Get("docker.image.pull");
            DriverGroup.IsVisible = false;
        }
        else
        {
            var network = action == DockerResourceAction.Network;
            Driver.IsVisible = network;
            VolumeDriver.IsVisible = !network;
            if (network)
            {
                Driver.ItemsSource = vm.NetworkDrivers;
                Driver.SelectedIndex = 0;
            }
            else
            {
                DriverLabel.Text = labels.Get("docker.volume.driver");
                VolumeDriver.TextChanged += (_, _) => UpdateActions();
            }
        }
        dialog.CanCancelAsync = async () =>
        {
            if (_pending) return false;
            if (Value.Length == 0 && Driver.SelectedIndex <= 0 && DriverName == "local") return true;
            return await owner.ConfirmNestedAsync(dialog, labels.Get("common.discard_title"),
                labels.Get("common.discard_message"), labels.Get("common.discard")) && !_pending;
        };
        Loaded += (_, _) => ValueField.Focus();
        ValueField.TextChanged += (_, _) => UpdateActions();
        ValueField.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || !Submit.IsEnabled) return;
            e.Handled = true;
            Submit_Click(this, e);
        };
        UpdateActions();
    }

    private string DriverName => VolumeDriver.Text?.Trim() ?? string.Empty;
    private string Value => ValueField.Text?.Trim() ?? string.Empty;

    private void UpdateActions()
    {
        ValueField.IsEnabled = VolumeDriver.IsEnabled = Driver.IsEnabled = Cancel.IsEnabled = !_pending;
        Submit.IsEnabled = !_pending && Value.Length > 0 &&
            (_action != DockerResourceAction.Volume || DockerVolumeChange.ValidDriver(DriverName));
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => _dialog.Cancel();

    private async void Submit_Click(object? sender, RoutedEventArgs e)
    {
        if (_pending || _vm.IsLoading || !Submit.IsEnabled || Value.Length == 0) return;
        _pending = true;
        UpdateActions();
        Feedback.Text = _vm.Labels.Get("docker.operation.running_label");
        Feedback.IsVisible = true;
        Feedback.BringIntoView();
        var success = _action switch
        {
            DockerResourceAction.Network => await _vm.TryCreateNetworkAsync(Value, (string)Driver.SelectedItem!, _confirmCreation),
            DockerResourceAction.Volume => await _vm.TryCreateVolumeAsync(Value, DriverName, _confirmCreation),
            DockerResourceAction.PullImage => await _vm.TryPullImageAsync(Value, _confirmCreation),
            _ => throw new InvalidOperationException()
        };
        if (success)
        {
            _dialog.Close(true);
            return;
        }
        _pending = false;
        UpdateActions();
        Feedback.Text = _vm.StatusText.Resolve();
        Feedback.IsVisible = !string.IsNullOrWhiteSpace(Feedback.Text);
        ValueField.Focus();
        Feedback.BringIntoView();
    }
}

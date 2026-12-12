using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Docker.Views;

internal partial class DockerContainerEditDialogView : UserControl
{
    private readonly DockerManagerViewModel _viewModel;
    private readonly ModalDialog<bool> _dialog;
    private readonly DockerContainerDto _target;
    private bool _saving;

    public DockerContainerEditDialogView(DockerManagerViewModel viewModel, ModalDialog<bool> dialog, IExternalAppWindowHandle owner)
    {
        _viewModel = viewModel;
        _dialog = dialog;
        _target = viewModel.SelectedContainer ?? throw new InvalidOperationException("Select a container before renaming.");
        InitializeComponent();
        DataContext = viewModel;
        Target.Text = $"{_target.Names} · {_target.Image}";
        ToolTip.SetTip(Target, Target.Text);
        NewName.Text = _target.Names;
        NewName.TextChanged += (_, _) => UpdateActions();
        NewName.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || !Rename.IsEnabled) return;
            e.Handled = true;
            Save_Click(this, e);
        };
        Loaded += (_, _) => { NewName.Focus(); NewName.SelectAll(); };
        UpdateActions();
        dialog.CanCancelAsync = async () =>
        {
            if (_saving) return false;
            if (Draft == _target.Names) return true;
            var text = viewModel.Labels;
            return await owner.ConfirmNestedAsync(dialog, text.Get("common.discard_title"),
                text.Get("common.discard_message"), text.Get("common.discard")) && !_saving;
        };
    }

    private string Draft => NewName.Text?.Trim() ?? string.Empty;

    private void UpdateActions()
    {
        Failure.IsVisible = false;
        Rename.IsEnabled = !_saving && Draft.Length > 0 && Draft != _target.Names;
        NewName.IsEnabled = Cancel.IsEnabled = !_saving;
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => _dialog.Cancel();

    private async void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (_saving || !Rename.IsEnabled) return;
        _saving = true;
        UpdateActions();
        if (await _viewModel.TryUpdateContainerAsync(_target, Draft))
        {
            _dialog.Close(true);
            return;
        }
        _saving = false;
        UpdateActions();
        Failure.Text = _viewModel.StatusText.Resolve();
        Failure.IsVisible = true;
        NewName.Focus();
        Failure.BringIntoView();
    }
}

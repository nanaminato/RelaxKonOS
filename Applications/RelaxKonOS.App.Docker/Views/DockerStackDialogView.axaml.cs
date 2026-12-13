using Avalonia.Controls;
using Avalonia.Interactivity;
using RelaxKonOS.AppSDK;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Docker.Views;

internal partial class DockerStackDialogView : UserControl
{
    private readonly DockerManagerViewModel _viewModel;
    private readonly ModalDialog<bool> _dialog;

    public DockerStackDialogView(DockerManagerViewModel viewModel, ModalDialog<bool> dialog, IExternalAppWindowHandle owner, bool editing)
    {
        _viewModel = viewModel;
        _dialog = dialog;
        InitializeComponent();
        DataContext = viewModel;
        ProjectName.IsReadOnly = editing;
        SizeChanged += (_, e) => Yaml.MaxHeight = Math.Max(120, e.NewSize.Height - 180);
        Loaded += (_, _) => (editing ? Yaml : ProjectName).Focus();
        var initialName = viewModel.StackName;
        var initialYaml = viewModel.ComposeYaml;
        dialog.CanCancelAsync = async () =>
        {
            if (viewModel.IsLoading) return false;
            if (viewModel.StackName == initialName && viewModel.ComposeYaml == initialYaml) return true;
            var text = viewModel.Labels;
            var discard = await owner.ConfirmNestedAsync(dialog, text.Get("common.discard_title"),
                text.Get("common.discard_message"), text.Get("common.discard"));
            return discard && !viewModel.IsLoading;
        };
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => _dialog.Cancel();
    private async void Validate_Click(object? sender, RoutedEventArgs e)
    {
        await _viewModel.ValidateStackCommand.ExecuteAsync(null);
        RevealFeedback();
    }

    private async void History_Click(object? sender, RoutedEventArgs e)
    {
        await _viewModel.ReadSubmissionHistoryAsync();
        RevealFeedback();
    }

    private async void Deploy_Click(object? sender, RoutedEventArgs e)
    {
        var hadFocus = Deploy.IsFocused;
        if (await _viewModel.TryDeployStackAsync()) _dialog.Close(true);
        else
        {
            if (hadFocus && _viewModel.NeedsHistoryReview)
                SubmissionHistory.Focus(Avalonia.Input.NavigationMethod.Tab);
            RevealFeedback();
        }
    }

    private void RevealFeedback()
    {
        if (!_viewModel.HasStackPreview) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => Preview.BringIntoView(), Avalonia.Threading.DispatcherPriority.Loaded);
    }
}

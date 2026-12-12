using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Git.Views;

internal partial class GitPushDialog : UserControl
{
    private readonly GitClientViewModel _viewModel;
    private readonly ModalDialog<bool> _dialog;

    public GitPushDialog(GitClientViewModel viewModel, ModalDialog<bool> dialog)
    {
        _viewModel = viewModel;
        _dialog = dialog;
        InitializeComponent();
        DataContext = viewModel;
        dialog.CanCancelAsync = () => Task.FromResult(!viewModel.PushInProgress);
        AttachedToVisualTree += (_, _) =>
        {
            _viewModel.PropertyChanged += PreviewChanged;
            UpdatePreviewLayout();
            Panes.IsVisible = !_viewModel.PushIsLoading;
        };
        DetachedFromVisualTree += (_, _) => _viewModel.PropertyChanged -= PreviewChanged;
        SizeChanged += (_, _) => UpdatePanes();
        PreviewPage.SelectionChanged += (_, _) => UpdatePanes();
        KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Escape || PreviewPage.IsDropDownOpen) return;
            _dialog.Cancel();
            e.Handled = true;
        };
    }

    private void PreviewChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GitClientViewModel.PushHasSelectedCommit)) UpdatePreviewLayout();
        if (e.PropertyName == nameof(GitClientViewModel.PushIsLoading))
        {
            Panes.IsVisible = !_viewModel.PushIsLoading;
            if (_viewModel.PushIsLoading) PreviewPage.SelectedIndex = 0;
        }
    }

    private double _commitWidth = 240;
    private void UpdatePanes()
    {
        var compact = Bounds.Width < 580;
        if (!PreviewPage.IsVisible && Panes.ColumnDefinitions[0].Width.IsAbsolute)
            _commitWidth = Panes.ColumnDefinitions[0].Width.Value;
        PreviewPage.IsVisible = compact;
        FileCountLabel.IsVisible = CountLabel.IsVisible = PaneSplitter.IsVisible = !compact;
        CommitsPane.IsVisible = !compact || PreviewPage.SelectedIndex == 0;
        FilesPane.IsVisible = !compact || PreviewPage.SelectedIndex == 1;
        Grid.SetColumn(FilesPane, compact ? 0 : 2);
        Panes.ColumnDefinitions[0].MinWidth = compact ? 0 : 150;
        Panes.ColumnDefinitions[0].Width = compact ? GridLength.Star : new GridLength(Math.Min(_commitWidth, Bounds.Width * .55));
        Panes.ColumnDefinitions[1].Width = new GridLength(compact ? 0 : 5);
        Panes.ColumnDefinitions[2].MinWidth = compact ? 0 : 200;
        Panes.ColumnDefinitions[2].Width = compact ? new GridLength(0) : GridLength.Star;
    }

    private void UpdatePreviewLayout()
    {
        var hasSelectedCommit = _viewModel.PushHasSelectedCommit;
        PushPreviewGrid.RowSpacing = hasSelectedCommit ? 4 : 0;
        PushPreviewGrid.RowDefinitions[1].Height = new GridLength(1, GridUnitType.Star);
        PushPreviewGrid.RowDefinitions[2].Height = new GridLength(
            hasSelectedCommit ? 5 : 0,
            GridUnitType.Pixel);
        PushPreviewGrid.RowDefinitions[3].Height = hasSelectedCommit
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0, GridUnitType.Pixel);
    }

    private async void ChangeTarget_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectPushRemoteBranchCommand.IsRunning) return;
        await _viewModel.SelectPushRemoteBranchCommand.ExecuteAsync(_dialog.Window);
    }

    private async void AllCommits_Click(object? sender, RoutedEventArgs e)
    {
        if (PreviewPage.IsVisible) PreviewPage.SelectedIndex = 1;
        CommitList.SelectedIndex = -1;
        await _viewModel.SelectAllPushCommitsCommand.ExecuteAsync(null);
    }

    private async void CommitList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: GitCommitDto commit })
        {
            if (PreviewPage.IsVisible) PreviewPage.SelectedIndex = 1;
            await _viewModel.SelectPushCommitCommand.ExecuteAsync(commit);
        }
    }

    private async void Retry_Click(object? sender, RoutedEventArgs e) => await _viewModel.LoadPushPreviewAsync();

    private async void Push_Click(object? sender, RoutedEventArgs e)
    {
        if (await _viewModel.ExecutePushFromDialogAsync(_dialog.Window)) _dialog.Close(true);
    }

    private async void PushFileTree_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (PushFileTreeView.SelectedItem is not PushFileTreeNode { File: { } file } node) return;
        await _viewModel.ShowPushFileDiffAsync(file, _dialog.Window, node.CommitSha);
        PushFileTreeView.SelectedItem = null;
        e.Handled = true;
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => _dialog.Cancel();
}

using RelaxKonOS.App.ApplicationDeployments;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace RelaxKonOS.App.ApplicationDeployments.Views;

/// <summary>
/// Application-deployment shell. The layout lives in AXAML and binds straight to the view model; this
/// class only attaches the data context and decides whether a narrow window shows the list or the
/// selected application, because a 300px list column on a 560px window leaves nothing to read.
/// </summary>
public partial class ApplicationDeploymentsWorkspace : UserControl
{
    private const double CompactWidth = 900;

    private ApplicationDeploymentsViewModel? _viewModel;
    private bool _compact;
    private Guid? _detailId;

    public ApplicationDeploymentsWorkspace()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Width is > 0 and < CompactWidth;
            if (compact == _compact) return;
            _compact = compact;
            ApplyLayout();
        };
        ApplicationList.Tapped += (_, e) =>
        {
            if (e.Source is Control source &&
                source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { IsSelected: true })
                OpenSelection();
        };
        ApplicationList.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && _compact && _viewModel?.HasSelection == true)
            {
                OpenSelection();
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    public void AttachWindowHeader(RelaxKonOS.WindowManager.ManagedWindow window)
    {
        Header.DataContext = DataContext;
        Header.Attach(window);
    }

    public static ApplicationDeploymentsWorkspace Create(ApplicationDeploymentsViewModel viewModel) =>
        new ApplicationDeploymentsWorkspace { DataContext = viewModel };

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _detailId = null;
        _viewModel = DataContext as ApplicationDeploymentsViewModel;
        if (_viewModel is not null) _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        ApplyLayout();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ApplicationDeploymentsViewModel.SelectedApplication)) return;
        if (_viewModel?.IsReplacingApplications == true)
        {
            // A list reset may briefly clear selection before restoring the same application.
            if (_viewModel.SelectedApplication is { } row && row.Id != _detailId) _detailId = null;
            ApplyLayout();
            return;
        }
        OpenSelection();
    }

    private void OpenSelection()
    {
        _detailId = _viewModel?.SelectedApplication?.Id;
        ApplyLayout();
        if (_compact && _detailId.HasValue) BackToListButton.Focus();
    }

    private void BackToList_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _detailId = null;
        ApplyLayout();
        Dispatcher.UIThread.Post(() =>
        {
            if (!ListPane.IsVisible || ApplicationList.SelectedIndex < 0) return;
            ApplicationList.ScrollIntoView(ApplicationList.SelectedIndex);
            ApplicationList.ContainerFromIndex(ApplicationList.SelectedIndex)?.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void ApplyLayout()
    {
        if (_viewModel is null || ListPane is null || DetailHost is null) return;
        var hasSelection = _viewModel.HasSelection;
        var detailPage = hasSelection && _detailId == _viewModel.SelectedApplication?.Id;

        ListPane.IsVisible = !_compact || !detailPage;
        DetailHost.IsVisible = !_compact || detailPage;
        BackToListButton.IsVisible = _compact && hasSelection;
        WorkspaceSplit.ColumnDefinitions = _compact ? new ColumnDefinitions("*") : new ColumnDefinitions("300,*");
        Grid.SetColumn(ListPane, 0);
        Grid.SetColumn(DetailHost, _compact ? 0 : 1);
    }
}

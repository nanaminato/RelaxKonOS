using Avalonia;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.Docker.Views;

public partial class DockerContainersView : UserControl
{
    private readonly Func<Task> _showCreateDialog;

    public DockerContainersView(Func<Task> showCreateDialog)
    {
        _showCreateDialog = showCreateDialog;
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Width < 480;
            Grid.SetRow(Actions, compact ? 1 : 0);
            Grid.SetColumn(Actions, compact ? 0 : 1);
            Grid.SetColumnSpan(Actions, compact ? 2 : 1);
        };
        ContainerTable.AddHandler(KeyDownEvent, OnTableKeyDown, RoutingStrategies.Tunnel);
    }

    private async void CreateContainer_Click(object? sender, RoutedEventArgs e) => await _showCreateDialog();
    private void OnTableKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || DataContext is not DockerManagerViewModel vm ||
            !vm.LoadContainerDetailsCommand.CanExecute(null)) return;
        e.Handled = true;
        vm.LoadContainerDetailsCommand.Execute(null);
    }

    private void ContainersGrid_DoubleTapped(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not Visual source || DataContext is not DockerManagerViewModel vm) return;
        var row = source as DataGridRow ?? source.FindAncestorOfType<DataGridRow>();
        if (row is null || row.DataContext != vm.SelectedContainer || !vm.LoadContainerDetailsCommand.CanExecute(null)) return;
        vm.LoadContainerDetailsCommand.Execute(null);
    }
}

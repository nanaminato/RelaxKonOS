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
        DockerResourceTable.Attach(this, Actions, ContainerTable, vm => vm.LoadContainerDetailsCommand);
    }

    private async void CreateContainer_Click(object? sender, RoutedEventArgs e) => await _showCreateDialog();
}

using Avalonia.Controls;
using Avalonia.Interactivity;

using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Docker.Views;

internal partial class DockerContainerDetailsDialogView : UserControl
{
    private readonly DockerManagerViewModel _viewModel;
    private readonly ModalDialog<bool> _dialog;

    public DockerContainerDetailsDialogView(DockerManagerViewModel viewModel, ModalDialog<bool> dialog)
    {
        _viewModel = viewModel;
        _dialog = dialog;
        InitializeComponent();
        DataContext = viewModel;
        SizeChanged += (_, e) => ArrangeProperties(e.NewSize.Width < 520);
    }

    private bool _stacked;
    private void ArrangeProperties(bool stacked)
    {
        if (_stacked == stacked) return;
        _stacked = stacked;
        var fields = PropertiesGrid.Children;
        PropertiesGrid.ColumnDefinitions = new ColumnDefinitions(stacked ? "*" : "150,*");
        PropertiesGrid.RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", stacked ? fields.Count : fields.Count / 2)));
        for (var i = 0; i < fields.Count; i++)
        {
            Grid.SetRow(fields[i], stacked ? i : i / 2);
            Grid.SetColumn(fields[i], stacked ? 0 : i % 2);
        }
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => _dialog.Close(true);
    private async void Copy_Click(object? sender, RoutedEventArgs e) =>
        await DockerDetailsCopy.CopyAsync(CopyAll, CopyStatus, _viewModel.Labels, _viewModel.ContainerDetailsText);
}

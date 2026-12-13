using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.Docker.Views;

public partial class DockerStacksView : UserControl
{
    private readonly Func<Task> _showDeployDialog;

    public DockerStacksView(Func<Task> showDeployDialog)
    {
        _showDeployDialog = showDeployDialog;
        InitializeComponent();
        DockerResourceTable.Attach(this, Actions, ProjectTable);
        SourceFailure.PropertyChanged += (_, change) =>
        {
            if (change.Property != IsVisibleProperty || !SourceFailure.IsVisible) return;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!SourceFailure.IsEffectivelyVisible) return;
                UpdateLayout();
                SourceFailure.BringIntoView();
            });
        };
        OperationsTable.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None ||
                OperationsTable.SelectedItem is not StackOperationRow || !ReceiptId.Focus()) return;
            ReceiptId.SelectAll();
            ReceiptId.BringIntoView();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        ReceiptId.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
                e.Handled = OperationsTable.Focus();
        };
    }

    private async void DeployStack_Click(object? sender, RoutedEventArgs e) => await _showDeployDialog();
}

using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace RelaxKonOS.App.Docker.Views;

internal static class DockerResourceTable
{
    public static void Attach(UserControl page, StackPanel actions, DataGrid table,
        Func<DockerManagerViewModel, ICommand>? details = null)
    {
        page.SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Width < 480;
            Grid.SetRow(actions, compact ? 1 : 0);
            Grid.SetColumn(actions, compact ? 0 : 1);
            Grid.SetColumnSpan(actions, compact ? 2 : 1);
        };
        if (details is null) return;

        void Inspect(RoutedEventArgs e)
        {
            if (page.DataContext is not DockerManagerViewModel vm) return;
            var command = details(vm);
            if (!command.CanExecute(null)) return;
            e.Handled = true;
            command.Execute(null);
        }

        table.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None) Inspect(e);
        }, RoutingStrategies.Tunnel);
        table.DoubleTapped += (_, e) =>
        {
            if (e.Source is not Visual source) return;
            var row = source as DataGridRow ?? source.FindAncestorOfType<DataGridRow>();
            if (row is not null && ReferenceEquals(row.DataContext, table.SelectedItem)) Inspect(e);
        };
    }
}

using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.Docker.Views;

public partial class DockerOverviewView : UserControl
{
    private readonly Action<string> _navigate;

    public DockerOverviewView(Action<string> navigate)
    {
        _navigate = navigate;
        InitializeComponent();
        SizeChanged += (_, e) => Resources.Columns = e.NewSize.Width switch
        {
            < 280 => 1,
            < 520 => 2,
            _ => 3
        };
    }

    private void OpenResource_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { CommandParameter: string section }) _navigate(section);
    }
}

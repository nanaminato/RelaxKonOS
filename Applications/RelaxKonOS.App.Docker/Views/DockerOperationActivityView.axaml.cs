using Avalonia.Controls;

namespace RelaxKonOS.App.Docker.Views;

/// <summary>Shared, read-only progress and bounded diagnostic output for a Docker command.</summary>
public partial class DockerOperationActivityView : UserControl
{
    public DockerOperationActivityView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Width < 600;
            Grid.SetColumnSpan(Target, compact ? 2 : 1);
            Grid.SetColumn(Outcome, compact ? 0 : 1);
            Grid.SetColumnSpan(Outcome, compact ? 2 : 1);
            Grid.SetRow(Outcome, compact ? 1 : 0);
            Outcome.MaxWidth = compact ? double.PositiveInfinity : 240;
        };
    }

    internal void FitWorkspace(double height) => Log.Height = Math.Clamp(height - 320, 60, 180);
}

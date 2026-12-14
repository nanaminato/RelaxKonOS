using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace RelaxKonOS.App.Docker.Views;

/// <summary>Shared, read-only progress and bounded diagnostic output for a Docker command.</summary>
public partial class DockerOperationActivityView : UserControl
{
    public DockerOperationActivityView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || OperationLogToggle.IsChecked != true) return;
            OperationLogToggle.IsChecked = false;
            OperationLogToggle.Focus(NavigationMethod.Directional);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Log.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && Log.IsVisible) FollowOutput();
            if (e.Property != TextBox.TextProperty || !Log.IsVisible || Log.SelectionStart != Log.SelectionEnd) return;
            var scroll = Log.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (scroll is null || scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 1)
                FollowOutput();
        };
        Log.Loaded += (_, _) => { if (Log.IsVisible) FollowOutput(); };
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

    private bool _followPending;

    private void FollowOutput()
    {
        if (_followPending) return;
        _followPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _followPending = false;
            if (!Log.IsEffectivelyVisible || Log.SelectionStart != Log.SelectionEnd) return;
            Log.UpdateLayout();
            Log.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.ScrollToEnd();
        }, DispatcherPriority.Loaded);
    }

    internal void FitWorkspace(double height) => Log.Height = Math.Clamp(height - 320, 60, 180);
}

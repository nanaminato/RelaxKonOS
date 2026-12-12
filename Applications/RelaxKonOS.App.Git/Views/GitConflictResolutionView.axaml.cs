using Avalonia.Controls;

namespace RelaxKonOS.App.Git.Views;

public partial class GitConflictResolutionView : UserControl
{
    private bool? _compact;

    public GitConflictResolutionView()
    {
        InitializeComponent();
        Version.SelectionChanged += (_, _) => UpdatePanes();
        SizeChanged += (_, e) =>
        {
            Panes.Height = Math.Clamp(e.NewSize.Height - 330, 180, 640);
            var compact = e.NewSize.Width < 760;
            if (compact == _compact) return;
            _compact = compact;
            Version.IsVisible = compact;
            OursLabel.IsVisible = ResultLabel.IsVisible = TheirsLabel.IsVisible = !compact;
            OursSplitter.IsVisible = ResultSplitter.IsVisible = !compact;
            Panes.ColumnDefinitions = new ColumnDefinitions(compact ? "*" : "*,5,*,5,*");
            Grid.SetColumn(ResultPane, compact ? 0 : 2);
            Grid.SetColumn(TheirsPane, compact ? 0 : 4);
            UpdatePanes();
        };
    }

    private void UpdatePanes()
    {
        OursPane.IsVisible = _compact != true || Version.SelectedIndex == 0;
        ResultPane.IsVisible = _compact != true || Version.SelectedIndex == 1;
        TheirsPane.IsVisible = _compact != true || Version.SelectedIndex == 2;
    }

    public GitConflictResolutionView(GitClientViewModel vm) : this() => DataContext = vm;
}

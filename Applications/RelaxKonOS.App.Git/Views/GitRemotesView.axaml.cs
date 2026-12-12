using Avalonia.Controls;

namespace RelaxKonOS.App.Git.Views;

public partial class GitRemotesView : UserControl
{
    public GitRemotesView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Width < 720;
            RemoteGrid.IsVisible = !compact;
            CompactRemotes.IsVisible = compact;
        };
    }

    public GitRemotesView(GitClientViewModel vm) : this() => DataContext = vm;
}

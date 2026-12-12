using Avalonia.Controls;

namespace RelaxKonOS.App.Git.Views;

public partial class GitBranchesView : UserControl
{
    public GitBranchesView() => InitializeComponent();
    public GitBranchesView(GitClientViewModel vm) : this() => DataContext = vm;
}

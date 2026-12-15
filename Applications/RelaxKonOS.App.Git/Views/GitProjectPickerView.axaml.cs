using Avalonia.Controls;
using Avalonia.Input;

namespace RelaxKonOS.App.Git.Views;

public partial class GitProjectPickerView : UserControl
{
    public GitProjectPickerView()
    {
        InitializeComponent();
        DetachedFromVisualTree += (_, _) => (DataContext as GitClientViewModel)?.CancelDiscovery();
    }
    public GitProjectPickerView(GitClientViewModel vm) : this() => DataContext = vm;

    private void Search_KeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not GitClientViewModel vm) return;
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(Search.Text))
        {
            Search.Text = string.Empty;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && !vm.IsLoadingProjects && vm.PickerProjects is [var match]
                 && vm.OpenProjectCommand.CanExecute(match))
        {
            e.Handled = true;
            vm.OpenProjectCommand.Execute(match);
        }
    }
}

using RelaxKonOS.App.WebServers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.WebServers.Views;

public partial class WebServerSitesPageView : UserControl
{
    public WebServerSitesPageView()
    {
        InitializeComponent();
        SiteList.AddHandler(KeyDownEvent, OnSiteKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnSiteKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None
            || e.Source is not Control source || source is Button || source.FindAncestorOfType<Button>() is not null
            || (source != SiteList && source.FindAncestorOfType<DataGridRow>() is null)
            || DataContext is not WebServerManagerViewModel model || !model.EditSiteCommand.CanExecute(null)) return;
        e.Handled = true;
        model.EditSiteCommand.Execute(null);
    }

    private async void ServiceAddress_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string path }
            && DataContext is WebServerManagerViewModel viewModel)
            await viewModel.OpenSiteDirectoryAsync(path);
    }
}

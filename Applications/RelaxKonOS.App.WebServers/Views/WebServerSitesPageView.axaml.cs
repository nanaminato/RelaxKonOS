using RelaxKonOS.App.WebServers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace RelaxKonOS.App.WebServers.Views;

public partial class WebServerSitesPageView : UserControl
{
    public WebServerSitesPageView()
    {
        InitializeComponent();
        var compact = false;
        var nameWidth = SiteList.Columns[0].Width;
        void UpdateDetails() => CompactSiteDetails.IsVisible = compact && SiteList.SelectedItem is not null;
        SizeChanged += (_, change) =>
        {
            var height = change.NewSize.Height;
            SiteCommands.MaxHeight = height * 0.29;
            CompactSiteDetails.MaxHeight = height < 460 ? height * 0.25 : height * 0.35;
            var narrow = change.NewSize.Width < 920;
            if (compact == narrow) return;
            var returnFocus = !narrow && CompactSiteDetails.IsKeyboardFocusWithin;
            compact = narrow;
            if (compact) nameWidth = SiteList.Columns[0].Width;
            SiteList.Columns[0].Width = compact ? new DataGridLength(1, DataGridLengthUnitType.Star) : nameWidth;
            for (var index = 1; index <= 3; index++) SiteList.Columns[index].IsVisible = !compact;
            UpdateDetails();
            if (returnFocus) SiteList.Focus(NavigationMethod.Directional);
        };
        SiteList.SelectionChanged += (_, _) =>
        {
            CompactSiteDetails.ScrollToHome();
            UpdateDetails();
        };
        DirectoryFailure.PropertyChanged += (_, change) =>
        {
            if (change.Property != IsVisibleProperty) return;
            if (DirectoryFailure.IsVisible)
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (!DirectoryFailure.IsEffectivelyVisible) return;
                    SiteCommands.UpdateLayout();
                    RetryDirectory.BringIntoView();
                });
            else if (DirectoryFailure.IsKeyboardFocusWithin)
                SiteList.Focus(NavigationMethod.Directional);
        };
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
}

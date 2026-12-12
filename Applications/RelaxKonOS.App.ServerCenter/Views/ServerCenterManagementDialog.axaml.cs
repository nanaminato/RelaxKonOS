using Avalonia.Controls;
using Avalonia.Interactivity;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.ServerCenter.Views;

public partial class ServerCenterManagementDialog : UserControl
{
    private readonly Action _close;
    private readonly Func<Task> _browseRepairPackage;

    public ServerCenterManagementDialog(IServerCenterManagementPresentation presentation, string section,
        Action close, Func<Task> browseRepairPackage)
    {
        InitializeComponent();
        DataContext = presentation;
        _close = close;
        _browseRepairPackage = browseRepairPackage;
        ConfigurationPanel.IsVisible = ConfigureButton.IsVisible = section is "settings" or "components";
        NetworkSettingsCard.IsVisible = NetworkSettingsPanel.IsVisible = section == "settings";
        DetailsPanelCard.IsVisible = DetailsPanel.IsVisible = section == "details";
        GuardianCard.IsVisible = section == "components";
        RepairPanelCard.IsVisible = RepairPanel.IsVisible = RepairButton.IsVisible = section == "repair";
        UninstallPanelCard.IsVisible = UninstallPanel.IsVisible = UninstallButton.IsVisible = section == "uninstall";
    }

    private static void FactRow_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (sender is not Grid row || e.NewSize.Width <= 0) return;
        var compact = e.NewSize.Width < 390;
        if (compact == (row.ColumnDefinitions.Count == 1)) return;
        row.ColumnDefinitions = new ColumnDefinitions(compact ? "*" : row.Classes.Contains("fact-row") ? "150,*" : "*,Auto");
        row.RowDefinitions = new RowDefinitions(compact ? "Auto,Auto" : "Auto");
        row.RowSpacing = 4;
        Grid.SetRow(row.Children[1], compact ? 1 : 0);
        Grid.SetColumn(row.Children[1], compact ? 0 : 1);
    }

    private async void BrowseRepairPackage_Click(object? sender, RoutedEventArgs e) =>
        await _browseRepairPackage();

    private void Close_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is IServerCenterManagementPresentation { IsBusy: false }) _close();
    }
}

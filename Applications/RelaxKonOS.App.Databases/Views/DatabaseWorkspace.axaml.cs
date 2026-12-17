using Avalonia.Controls;
using Avalonia.Interactivity;
namespace RelaxKonOS.App.Databases.Views;
public partial class DatabaseWorkspace : UserControl
{
    private Control? _nativePage;
    public Func<Control?>? CreateNativeObservation { get; init; }

    public DatabaseWorkspace()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => NativeButton.IsVisible = CreateNativeObservation is not null;
    }
    private async void MySql(object? sender, RoutedEventArgs args)
    {
        if ((DataContext as DatabaseViewModel)?.MySql is not { } mysql) return;
        Page.Content = new MySqlOverview { DataContext = mysql };
        await mysql.RefreshAsync();
    }
    private void Native(object? sender, RoutedEventArgs args)
    {
        _nativePage ??= CreateNativeObservation?.Invoke();
        if (_nativePage is not null) Page.Content = _nativePage;
    }
    private void Overview(object? sender, RoutedEventArgs args) => Page.Content = new DatabaseOverview { DataContext = DataContext };
    private void Accounts(object? sender, RoutedEventArgs args) => Page.Content = new DatabaseAccounts { DataContext = (DataContext as DatabaseViewModel)?.AccountManager };
    private void RemoteAccess(object? sender, RoutedEventArgs args) => Page.Content = new DatabaseRemoteAccess { DataContext = (DataContext as DatabaseViewModel)?.RemoteManager };
    private void Maintenance(object? sender, RoutedEventArgs args) => Page.Content = new DatabaseMaintenance { DataContext = DataContext };
}

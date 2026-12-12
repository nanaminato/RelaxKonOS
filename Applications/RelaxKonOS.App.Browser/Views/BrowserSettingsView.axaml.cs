using Avalonia.Controls;

namespace RelaxKonOS.App.Browser.Views;

public partial class BrowserSettingsView : UserControl
{
    public BrowserSettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            HomePageBox.Focus();
            HomePageBox.SelectAll();
        };
    }
}

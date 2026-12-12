using Avalonia.Controls;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.WebServers.Views;

public partial class WebServerSiteSaveErrorDialogView : UserControl
{
    public WebServerSiteSaveErrorDialogView(ISystemLanguage language, string message, Action close)
    {
        InitializeComponent();
        DataContext = language;
        Message.Text = message;
        Back.Click += (_, _) => close();
        Loaded += (_, _) => Back.Focus();
    }
}

using Avalonia.Controls;
namespace RelaxKonOS.App.Settings.Views;
public partial class DailySettingsPageView : UserControl
{
    public DailySettingsPageView()
    {
        InitializeComponent();
        DeviceSaveFocus.Attach(this, RetrySave);
    }
}

using Avalonia.Controls;
namespace RelaxKonOS.App.Settings.Views;
public partial class AccessibilityPageView : UserControl
{
    public AccessibilityPageView()
    {
        InitializeComponent();
        DeviceSaveFocus.Attach(this, RetrySave);
    }
}

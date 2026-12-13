using Avalonia.Controls;

namespace RelaxKonOS.Client.Apps.ComponentCenter;

public partial class ComponentDependencySettingsView : UserControl
{
    private readonly Avalonia.Threading.DispatcherTimer _accessCheck = new() { Interval = TimeSpan.FromSeconds(1) };

    public ComponentDependencySettingsView()
    {
        InitializeComponent();
        _accessCheck.Tick += (_, _) =>
        {
            if (DataContext is ComponentDependencySettingsViewModel model) model.CheckVisibleAccess();
        };
        AttachedToVisualTree += (_, _) =>
        {
            if (DataContext is ComponentDependencySettingsViewModel model) model.CheckVisibleAccess();
            _accessCheck.Start();
        };
        DetachedFromVisualTree += (_, _) => _accessCheck.Stop();
    }
}

using Avalonia.Controls;
using Avalonia.Interactivity;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Tailscale.Views;

/// <summary>Tailscale workspace shell. Page switching and lifecycle live here, not in AXAML.</summary>
public partial class TailscaleWorkspace : UserControl
{
    private Button? _selected;
    private RelaxKonOS.WindowManager.ManagedWindow? _window;
    public Func<Control?>? CreateNativeObservation { get; init; }
    public TailscaleWorkspace(TailscaleViewModel model)
    {
        InitializeComponent();
        DataContext = model;
        CompactWorkspaceNavigation.Install(this, WorkspaceBody, LocExtension.CreateBinding(this, "common.view"));
        Show("devices", Devices);
        AttachedToVisualTree += async (_, _) =>
        {
            Native.IsVisible = CreateNativeObservation is not null;
            await model.ActivateAsync();
        };
        DetachedFromVisualTree += (_, _) => { model.Deactivate(); };
    }

    public void AttachWindowHeader(RelaxKonOS.WindowManager.ManagedWindow window)
    {
        _window = window;
        Header.DataContext = DataContext;
        Header.Attach(window, HeaderActions);
    }

    private void NavigationButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string page } button) Show(page, button);
    }
    private void OpenDevices(object? sender, RoutedEventArgs e) => Show("devices", Devices);
    private void OpenControl(object? sender, RoutedEventArgs e) => Show("native", Native);
    private void ExitManager(object? sender, RoutedEventArgs e) => _window?.CloseCommand.Execute(null);
    private void Show(string page, Button button)
    {
        _selected?.Classes.Remove("nav-selected");
        _selected = button;
        button.Classes.Add("nav-selected");
        var controls = page == "native" ? CreateNativeObservation?.Invoke() : null;
        (DataContext as TailscaleViewModel)?.SelectReview(controls?.DataContext as TailscaleObservationViewModel);
        Page.Content = controls ?? new TailscaleDevicesPage();
    }
}

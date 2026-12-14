using Avalonia.Controls;

namespace RelaxKonOS.App.Notepad;

public partial class NotepadSettingsView : UserControl
{
    public NotepadSettingsView()
    {
        InitializeComponent();
        FontSizePicker.GotFocus += (_, _) => RevealSetting(FontSetting);
        DefaultEncodingPicker.GotFocus += (_, _) => RevealSetting(EncodingSetting);

        void RevealSetting(Control group)
        {
            if (group.Bounds.Height <= SettingsScroll.Viewport.Height) group.BringIntoView();
        }

        Loaded += (_, _) => FontSizePicker.Focus(Avalonia.Input.NavigationMethod.Tab);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Escape || e.KeyModifiers != Avalonia.Input.KeyModifiers.None ||
                FontSizePicker.IsDropDownOpen || DefaultEncodingPicker.IsDropDownOpen ||
                DataContext is not NotepadViewModel model) return;
            model.CloseSettingsCommand.Execute(null);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }
}

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;

public partial class PersonalizationColorsView : UserControl
{
    public PersonalizationColorsView()
    {
        InitializeComponent();
        AccentBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || DataContext is not IPersonalizationColors { HasAccentError: true } editor) return;
            editor.CancelAccentEditCommand.Execute(null);
            AccentBox.SelectAll();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }
}

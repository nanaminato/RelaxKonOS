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
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && UndoInvalidAccent())
                e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    private void UndoAccentClick(object? sender, RoutedEventArgs e) => UndoInvalidAccent();

    private bool UndoInvalidAccent()
    {
        if (DataContext is not IPersonalizationColors { HasAccentError: true } editor) return false;
        editor.CancelAccentEditCommand.Execute(null);
        AccentBox.Focus();
        AccentBox.SelectAll();
        return true;
    }
}

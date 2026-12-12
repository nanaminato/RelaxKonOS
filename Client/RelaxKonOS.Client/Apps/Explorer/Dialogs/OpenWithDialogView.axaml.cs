using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace RelaxKonOS.Client.Apps.Explorer.Dialogs;

public partial class OpenWithDialogView : UserControl
{
    public OpenWithDialogView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (Choices.SelectedItem is { } item && Choices.ContainerFromItem(item) is Control row)
                row.Focus();
            else Choices.Focus();
        };
        Choices.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || !Open.IsEffectivelyEnabled) return;
            e.Handled = true;
            Open.Command!.Execute(null);
        }, RoutingStrategies.Tunnel);
        Choices.DoubleTapped += (_, e) =>
        {
            if (e.Source is not Visual source || !Open.IsEffectivelyEnabled) return;
            var row = source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>();
            if (row is null || !ReferenceEquals(row.DataContext, Choices.SelectedItem)) return;
            e.Handled = true;
            Open.Command!.Execute(null);
        };
    }
}

using Avalonia.Controls;
using Avalonia.Threading;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;
public partial class PersonalizationLayoutView : UserControl
{
    public PersonalizationLayoutView()
    {
        InitializeComponent();
        // A synchronous activation failure can restore SelectedValue while the ComboBox
        // is still committing the rejected item. Reconcile after that selection event.
        LayoutPicker.SelectionChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (DataContext is not IPersonalizationLayout { IsSwitchingShell: false, LayoutError: not null } editor ||
                LayoutPicker.SelectedItem is not PersonalizationOption selected || selected.Id == editor.SelectedShellId)
                return;

            LayoutPicker.SelectedItem = editor.ShellChoices.FirstOrDefault(choice => choice.Id == editor.SelectedShellId);
        });
    }
}

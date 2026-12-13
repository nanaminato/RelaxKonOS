using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;
public partial class PersonalizationLayoutView : UserControl
{
    private bool _restoreFocus;

    private void RestoreFocus()
    {
        if (!_restoreFocus || !LayoutPicker.IsEnabled) return;
        _restoreFocus = false;
        if (!IsEffectivelyVisible || TopLevel.GetTopLevel(this)?.FocusManager is not { } focus ||
            focus.GetFocusedElement() != null) return;

        if (RetryLayout.IsEffectivelyVisible && RetryLayout.IsEffectivelyEnabled)
            RetryLayout.Focus(NavigationMethod.Directional);
        else
            LayoutPicker.Focus(NavigationMethod.Directional);
    }

    public PersonalizationLayoutView()
    {
        InitializeComponent();
        foreach (var action in new Control[] { LayoutPicker, RetryLayout, ResetLayout })
            action.LostFocus += (_, _) =>
            {
                if (DataContext is IPersonalizationLayout { IsSwitchingShell: true })
                    _restoreFocus = true;
            };

        LayoutPicker.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsEnabledProperty && LayoutPicker.IsEnabled && _restoreFocus)
                Dispatcher.UIThread.Post(RestoreFocus, DispatcherPriority.Loaded);
        };
        AttachedToVisualTree += (_, _) =>
        {
            if (_restoreFocus) Dispatcher.UIThread.Post(RestoreFocus, DispatcherPriority.Loaded);
        };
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

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.Settings.Views;

public partial class WorkspaceEnvironmentEditorView : UserControl
{
    public WorkspaceEnvironmentEditorView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (DataContext is not WorkspaceEnvironmentEditorViewModel { CanSelect: true } editor) return;
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
            {
                VariableFilter.FocusSearch();
                VariableFilter.BringIntoView();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
                     VariableFilter.IsKeyboardFocusWithin && editor.Filter.Length > 0)
            {
                editor.Filter = "";
                VariableFilter.FocusSearch();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }
}

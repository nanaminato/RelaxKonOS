using Avalonia.Controls;
using Avalonia.Input;

using RelaxKonOS.Client.Apps.Settings.ViewModels;

namespace RelaxKonOS.Client.Apps.Settings.Views;

public partial class AppPermissionRequestDialogView : UserControl
{
    public AppPermissionRequestDialogView()
    {
        InitializeComponent();
        Loaded += (_, _) => LaterButton.Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape || DataContext is not AppPermissionRequestDialogViewModel editor) return;
        e.Handled = true;
        editor.LaterCommand.Execute(null);
    }
}

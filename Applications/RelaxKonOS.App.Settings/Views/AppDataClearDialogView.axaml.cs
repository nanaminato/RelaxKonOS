using Avalonia.Controls;
using Avalonia.Input;

namespace RelaxKonOS.App.Settings.Views;

public partial class AppDataClearDialogView : UserControl
{
    public AppDataClearDialogView()
    {
        InitializeComponent();
        Loaded += (_, _) => CancelButton.Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape || DataContext is not AppDataClearDialogViewModel editor) return;
        e.Handled = true;
        editor.CancelCommand.Execute(null);
    }
}

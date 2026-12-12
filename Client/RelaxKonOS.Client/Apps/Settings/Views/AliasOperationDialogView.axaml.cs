using Avalonia.Controls;
using Avalonia.Input;
using RelaxKonOS.Client.Apps.Settings.ViewModels;

namespace RelaxKonOS.Client.Apps.Settings.Views;

public partial class AliasOperationDialogView : UserControl
{
    public AliasOperationDialogView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (DataContext is not AliasOperationDialogViewModel editor) return;
            editor.InvalidField += FocusField;
            FocusField(editor.ShowAlias ? nameof(editor.Alias) : editor.ShowNewPassword
                ? nameof(editor.NewPassword) : nameof(editor.CurrentPassword));
        };
        Unloaded += (_, _) =>
        {
            if (DataContext is AliasOperationDialogViewModel editor) editor.InvalidField -= FocusField;
        };
    }

    private void FocusField(string field)
    {
        var input = this.FindControl<TextBox>(field + "Input")!;
        input.Focus();
        input.SelectAll();
        input.BringIntoView();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape || DataContext is not AliasOperationDialogViewModel editor) return;
        e.Handled = true;
        editor.CancelCommand.Execute(null);
    }
}

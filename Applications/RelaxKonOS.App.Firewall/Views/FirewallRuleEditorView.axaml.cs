using Avalonia.Controls;

namespace RelaxKonOS.App.Firewall.Views;

/// <summary>The rule dialog owns the draft and the submit decision; the page only reads it back.</summary>
public partial class FirewallRuleEditorView : UserControl
{
    public FirewallRuleEditorView() => InitializeComponent();

    private void FocusFirstError(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not FirewallViewModel vm) return;
        var field = vm.PortProblem is not null ? PortBox :
            vm.SourceProblem is not null ? SourceBox :
            vm.DestinationProblem is not null ? DestinationBox : null;
        if (field is null || !field.Focus()) return;
        field.SelectAll();
        // Include the inline message immediately below the input.
        if (field.Parent is Control group) group.BringIntoView();
    }

    public FirewallRuleEditorView(FirewallViewModel viewModel, RelaxKonOS.WindowManager.ModalDialog<bool> dialog) : this()
    {
        DataContext = viewModel;
        CancelButton.Click += (_, _) => dialog.Cancel();
        SubmitButton.Click += async (_, _) =>
        {
            if (await viewModel.SubmitDraftAsync()) dialog.Close(true);
        };
    }
}

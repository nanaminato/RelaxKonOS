using Avalonia.Controls;
using Avalonia.Interactivity;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Squid.Views;

public partial class SquidEditorDialog : UserControl
{
    private readonly ModalDialog<bool>? _dialog;

    public SquidEditorDialog() => InitializeComponent();

    public SquidEditorDialog(Control editor, ModalDialog<bool> dialog) : this()
    {
        _dialog = dialog;
        DataContext = editor.DataContext;
        if (DataContext is SquidViewModel model) model.PropertyChanged += OnEditorChanged;
        DraftHint.IsVisible = editor.Name != "AccountEditor";
        EditorHost.Content = editor;
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => _dialog?.Cancel();

    // A result already shown on the workspace belongs to an earlier operation.
    private void OnEditorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SquidViewModel.OutcomeText) && sender is SquidViewModel model)
            EditorOutcome.IsVisible = model.HasOutcome;
    }

    public void DetachEditor()
    {
        if (DataContext is SquidViewModel model) model.PropertyChanged -= OnEditorChanged;
        EditorHost.Content = null;
    }
}

using Avalonia.Controls;
using Avalonia.Interactivity;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.ProxyServer.Views;

public partial class ProxyServerEditorDialog : UserControl
{
    private readonly ModalDialog<bool>? _dialog;
    private readonly Func<Task<bool>>? _discard;

    public ProxyServerEditorDialog() => InitializeComponent();

    public ProxyServerEditorDialog(Control editor, ModalDialog<bool> dialog, Func<Task<bool>> discard) : this()
    {
        _dialog = dialog;
        _discard = discard;
        DataContext = editor.DataContext;
        EditorHost.Content = editor;
    }

    private async void Discard_Click(object? sender, RoutedEventArgs e)
    {
        if (_discard is not null && await _discard()) _dialog?.Cancel();
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => _dialog?.Cancel();

    public void DetachEditor() => EditorHost.Content = null;
}

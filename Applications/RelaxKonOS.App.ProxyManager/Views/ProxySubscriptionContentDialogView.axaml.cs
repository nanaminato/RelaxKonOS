using RelaxKonOS.App.ProxyManager;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.ProxyManager.Views;

public partial class ProxySubscriptionContentDialogView : UserControl
{
    private readonly ModalDialog<bool> _dialog;

    public ProxySubscriptionContentDialogView(ProxyManagerViewModel viewModel, ModalDialog<bool> dialog)
    {
        _dialog = dialog;
        InitializeComponent();
        DataContext = viewModel;
        Query.TextChanged += (_, _) => Find(first: true);
        Document.TextChanged += (_, _) =>
        {
            if (string.IsNullOrEmpty(Document.Text)) Query.Clear();
            Find(first: true);
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
            {
                Query.Focus();
                Query.SelectAll();
                e.Handled = true;
            }
            else if (Query.IsFocused && e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            {
                Find(previous: e.KeyModifiers == KeyModifiers.Shift);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    private void Previous_Click(object? sender, RoutedEventArgs e) => Find(previous: true);
    private void Next_Click(object? sender, RoutedEventArgs e) => Find();

    private void Find(bool first = false, bool previous = false)
    {
        var text = Document.Text ?? "";
        var query = Query.Text ?? "";
        var index = -1;
        if (query.Length > 0)
        {
            const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
            if (previous)
            {
                index = text.AsSpan(0, Document.SelectionStart).LastIndexOf(query, comparison);
                if (index < 0) index = text.LastIndexOf(query, comparison);
            }
            else
            {
                index = text.IndexOf(query, first ? 0 : Document.SelectionEnd, comparison);
                if (index < 0 && !first) index = text.IndexOf(query, comparison);
            }
        }

        NoMatch.IsVisible = query.Length > 0 && index < 0;
        Previous.IsEnabled = Next.IsEnabled = index >= 0;
        Document.SelectionStart = Math.Max(0, index);
        Document.SelectionEnd = index < 0 ? 0 : index + query.Length;
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => _dialog.Close(true);
}

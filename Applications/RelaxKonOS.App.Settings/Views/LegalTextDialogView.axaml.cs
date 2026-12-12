using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.Settings.Views;

public partial class LegalTextDialogView : UserControl
{
    private readonly List<int> _matches = [];
    private int _index;

    public LegalTextDialogView()
    {
        InitializeComponent();
        Query.TextChanged += (_, _) => Find();
        AddHandler(KeyDownEvent, HandleShortcut, RoutingStrategies.Tunnel);
    }

    private void HandleShortcut(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            Query.Focus();
            Query.SelectAll();
        }
        else if ((e.Key == Key.F3 || Query.IsFocused && e.Key == Key.Enter)
            && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            Move(e.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
        else if (e.Key == Key.Escape && DataContext is LegalTextDialogViewModel model)
        {
            if (!string.IsNullOrEmpty(Query.Text)) { Query.Clear(); Query.Focus(); }
            else model.CloseCommand.Execute(null);
        }
        else return;
        e.Handled = true;
    }

    private void Previous_Click(object? sender, RoutedEventArgs e) => Move(-1);
    private void Next_Click(object? sender, RoutedEventArgs e) => Move(1);

    private void Find()
    {
        _matches.Clear();
        var query = Query.Text ?? "";
        var text = Document.Text ?? "";
        if (query.Length > 0)
        {
            for (var i = text.IndexOf(query, StringComparison.OrdinalIgnoreCase); i >= 0;
                i = text.IndexOf(query, i + query.Length, StringComparison.OrdinalIgnoreCase))
                _matches.Add(i);
        }

        Previous.IsEnabled = Next.IsEnabled = _matches.Count > 1;
        _index = 0;
        if (_matches.Count > 0) Move(0);
        else
        {
            Document.ClearSelection();
            Result.Text = query.Length > 0 && DataContext is LegalTextDialogViewModel model
                ? model.Labels("settings.legal.empty") : "";
        }
    }

    private void Move(int offset)
    {
        if (_matches.Count == 0) return;
        _index = (_index + offset + _matches.Count) % _matches.Count;
        Document.SelectionStart = _matches[_index];
        Document.SelectionEnd = _matches[_index] + Query.Text!.Length;
        var presenter = Document.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        if (presenter is not null)
            presenter.BringIntoView(presenter.TextLayout.HitTestTextPosition(Document.SelectionStart));
        Result.Text = $"{_index + 1} / {_matches.Count}";
    }
}

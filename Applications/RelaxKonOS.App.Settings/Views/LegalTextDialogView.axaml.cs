using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.Settings.Views;

public partial class LegalTextDialogView : UserControl
{
    private readonly List<int> _matches = [];
    private int _index;
    private string? _source;
    private string _searchable = "";
    private (int Position, double LineOffset)? _readingAnchor;

    public LegalTextDialogView()
    {
        InitializeComponent();
        Query.TextChanging += (_, _) => Find();
        AddHandler(KeyDownEvent, HandleShortcut, RoutingStrategies.Tunnel);
    }

    private void HandleShortcut(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            Query.Focus();
            Query.SelectAll();
        }
        else if ((e.Key == Key.F3 || Query.IsFocused && e.Key == Key.Enter)
            && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            Move(e.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
        else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && DataContext is LegalTextDialogViewModel model)
        {
            if (!string.IsNullOrEmpty(Query.Text)) ClearSearch();
            else model.CloseCommand.Execute(null);
        }
        else return;
        e.Handled = true;
    }

    private void ClearQuery_Click(object? sender, RoutedEventArgs e) => ClearSearch();

    private void ClearSearch()
    {
        Query.Focus();
        Query.Clear();
    }

    private void TrackReadingPosition(bool searching)
    {
        var scroll = Document.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        var presenter = Document.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        if (scroll is null || presenter is null) return;
        var layout = presenter.TextLayout;
        if (searching && _readingAnchor is null)
        {
            var position = layout.HitTestPoint(new Point(0, scroll.Offset.Y)).TextPosition;
            _readingAnchor = (position, scroll.Offset.Y - layout.HitTestTextPosition(position).Y);
        }
        else if (!searching && _readingAnchor is { } anchor)
        {
            _readingAnchor = null;
            // TextBox queues its own caret scroll when the selection is cleared.
            Dispatcher.UIThread.Post(() =>
            {
                if (string.IsNullOrEmpty(Query.Text) && presenter.IsAttachedToVisualTree())
                    scroll.Offset = new Vector(0, presenter.TextLayout.HitTestTextPosition(anchor.Position).Y + anchor.LineOffset);
            }, DispatcherPriority.Background);
        }
    }

    private void Previous_Click(object? sender, RoutedEventArgs e) => Move(-1);
    private void Next_Click(object? sender, RoutedEventArgs e) => Move(1);

    private void Find()
    {
        _matches.Clear();
        var query = SettingsSearchText.Fold(Query.Text ?? "");
        ClearQuery.IsVisible = query.Length > 0;
        TrackReadingPosition(query.Length > 0);
        if (!ReferenceEquals(_source, Document.Text))
        {
            _source = Document.Text;
            _searchable = SettingsSearchText.Fold(_source ?? "");
        }
        var text = _searchable;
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

using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace RelaxKonOS.App.Notepad;

public partial class NotepadView : UserControl
{
    private static readonly Lazy<Bitmap> Icon = new(() =>
    {
        using var stream = typeof(NotepadView).Assembly.GetManifestResourceStream("Notepad.Icon.png")!;
        return new Bitmap(stream);
    });

    public void AttachWindowHeader(RelaxKonOS.WindowManager.ManagedWindow window)
    {
        if (ReferenceEquals(window.View.HeaderLeading, HeaderLeading)) return;
        HeaderLeading.DataContext = HeaderCenter.DataContext = DataContext;
        HeaderHost.Children.Clear();
        window.View.HeaderLeading = HeaderLeading;
        window.View.HeaderCenter = HeaderCenter;
        window.View.HeaderTrailing = window.View.HeaderTabs = window.View.HeaderToolbar = null;
        if (DataContext is NotepadViewModel model)
        {
            window.Title = model.Title;
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(NotepadViewModel.Title)) window.Title = model.Title;
            };
        }
    }

    private NotepadViewModel? _model;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_model != null) _model.DocumentApplied -= ResetEditor;
        _model = DataContext as NotepadViewModel;
        if (_model != null) _model.DocumentApplied += ResetEditor;
    }

    private void ResetEditor()
    {
        var editingSearch = FindBar.IsKeyboardFocusWithin || LineBar.IsKeyboardFocusWithin;
        LineBar.IsVisible = false;
        _lineStarts.Clear();
        FindBar.IsVisible = NoMatches.IsVisible = ReplaceRow.IsVisible = false;
        MatchCase.IsChecked = false;
        Query.Text = Replacement.Text = string.Empty;
        foreach (var field in new[] { Document, Query, Replacement })
        {
            field.IsUndoEnabled = false;
            field.IsUndoEnabled = true;
            field.SelectionStart = field.SelectionEnd = field.CaretIndex = 0;
        }
        if (editingSearch) Document.Focus();
    }

    public NotepadView()
    {
        InitializeComponent();
        HeaderIcon.Source = Icon.Value;
        AddHandler(KeyDownEvent, HandleSearchKeys, RoutingStrategies.Tunnel);
        Query.TextChanging += (_, _) => ResetMatches();
        MatchCase.IsCheckedChanged += (_, _) => ResetMatches();
        Document.TextChanging += (_, _) =>
        {
            ResetMatches();
            if (LineBar.IsVisible) IndexLines();
        };
        LineNumber.TextChanging += (_, _) => GoLine.IsEnabled = TargetLine() != null;
        GoLine.Click += (_, _) => JumpToLine();
        CancelLine.Click += (_, _) => HideLine();
        Document.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.SelectionStartProperty || change.Property == TextBox.SelectionEndProperty)
                MatchPosition.IsVisible = false;
        };
        ClearQuery.Click += (_, _) =>
        {
            Query.Focus();
            Query.Text = string.Empty;
        };
        Previous.Click += (_, _) => Find(true);
        NextMatch.Click += (_, _) => Find(false);
        CloseSearch.Click += (_, _) => HideSearch();
        ReplaceOne.Click += (_, _) => ReplaceCurrent();
        ResetMatches();
        SizeChanged += (_, e) =>
        {
            HeaderMenu.IsVisible = e.NewSize.Width >= 600;
            CompactMenu.IsVisible = !HeaderMenu.IsVisible;
            DockPanel.SetDock(TextMetrics, HeaderMenu.IsVisible ? Dock.Right : Dock.Bottom);
        };
    }

    private readonly List<int> _lineStarts = [];

    private void IndexLines()
    {
        _lineStarts.Clear();
        _lineStarts.Add(0);
        var text = Document.Text ?? "";
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            if (text[i] is '\r' or '\n') _lineStarts.Add(i + 1);
        }
        LineRange.Text = $"1–{_lineStarts.Count}";
        GoLine.IsEnabled = TargetLine() != null;
    }

    private int? TargetLine() => int.TryParse(LineNumber.Text, out var line) && line > 0 && line <= _lineStarts.Count
        ? _lineStarts[line - 1] : null;

    private void OpenLine(object? sender, RoutedEventArgs args)
    {
        FindBar.IsVisible = false;
        IndexLines();
        var current = _lineStarts.BinarySearch(Document.CaretIndex);
        LineNumber.Text = (current < 0 ? ~current : current + 1).ToString();
        LineBar.IsVisible = true;
        LineNumber.Focus();
        LineNumber.SelectAll();
    }

    private void HideLine()
    {
        LineBar.IsVisible = false;
        _lineStarts.Clear();
        Document.Focus();
    }

    private void JumpToLine()
    {
        if (TargetLine() is not int offset)
        {
            LineNumber.SelectAll();
            return;
        }
        HideLine();
        Document.SelectionStart = Document.SelectionEnd = Document.CaretIndex = offset;
    }

    private void OpenFind(object? sender, RoutedEventArgs args) => ShowSearch(false);
    private void OpenReplace(object? sender, RoutedEventArgs args) => ShowSearch(true);

    private void ShowSearch(bool replace, bool useSelection = true)
    {
        LineBar.IsVisible = false;
        _lineStarts.Clear();
        if (useSelection && (!FindBar.IsVisible || Document.IsFocused) && Document.SelectedText is { Length: > 0 } selection && !selection.Contains('\n') && !selection.Contains('\r'))
            Query.Text = selection;
        FindBar.IsVisible = true;
        ReplaceRow.IsVisible = replace;
        Query.Focus();
        Query.SelectAll();
    }

    private void HideSearch()
    {
        FindBar.IsVisible = false;
        Document.Focus();
    }

    private List<int>? _matches;

    private void ResetMatches()
    {
        _matches = null;
        MatchPosition.IsVisible = NoMatches.IsVisible = false;
        ClearQuery.IsVisible = !string.IsNullOrEmpty(Query.Text);
        SetMatchActions(ClearQuery.IsVisible);
    }

    private StringComparison SearchComparison =>
        MatchCase.IsChecked == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    private List<int> FindMatches(string text, string term)
    {
        var matches = new List<int>();
        var offset = 0;
        while (offset <= text.Length - term.Length)
        {
            var at = text.IndexOf(term, offset, SearchComparison);
            if (at < 0) break;
            matches.Add(at);
            offset = at + term.Length;
        }
        return matches;
    }

    private void SetMatchActions(bool enabled) =>
        Previous.IsEnabled = NextMatch.IsEnabled = ReplaceOne.IsEnabled = enabled;

    private void HandleSearchKeys(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && e.Key == Key.OemComma)
        {
            if (_model is { CanEditDocument: true } model && model.OpenSettingsCommand.CanExecute(null))
                model.OpenSettingsCommand.Execute(null);
        }
        else if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && e.Key is Key.F or Key.H)
            ShowSearch(e.Key == Key.H);
        else if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && e.Key == Key.G)
            OpenLine(sender, e);
        else if (LineBar.IsVisible && e.KeyModifiers == KeyModifiers.None && e.Key == Key.Escape)
            HideLine();
        else if (LineNumber.IsFocused && e.KeyModifiers == KeyModifiers.None && e.Key == Key.Enter)
            JumpToLine();
        else if (FindBar.IsVisible && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
            HideSearch();
        else if (e.Key == Key.F3 && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            if (LineBar.IsVisible) HideLine();
            if (string.IsNullOrEmpty(Query.Text)) ShowSearch(false);
            else Find(e.KeyModifiers == KeyModifiers.Shift);
        }
        else if (Query.IsFocused && e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            Find(e.KeyModifiers == KeyModifiers.Shift);
        else if (Replacement.IsFocused && e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            ReplaceCurrent();
        else return;
        e.Handled = true;
    }

    private void Find(bool backwards)
    {
        if (Query.Text is not { Length: > 0 } term) return;
        var text = Document.Text ?? "";
        var start = Math.Min(Document.SelectionStart, Document.SelectionEnd);
        var end = Math.Max(Document.SelectionStart, Document.SelectionEnd);
        var matches = _matches ??= FindMatches(text, term);
        NoMatches.IsVisible = matches.Count == 0;
        if (matches.Count == 0)
        {
            if (!FindBar.IsVisible) ShowSearch(false, useSelection: false);
            else if (Query.IsFocused || Previous.IsFocused || NextMatch.IsFocused || ReplaceOne.IsFocused)
            {
                Query.Focus();
                Query.SelectAll();
            }
            SetMatchActions(false);
            return;
        }
        // Both directions use the same non-overlapping occurrences, including at wraparound.
        var index = matches.BinarySearch(backwards ? start - term.Length : end);
        if (index < 0) index = backwards ? ~index - 1 : ~index;
        if (index < 0) index = matches.Count - 1;
        if (index == matches.Count) index = 0;
        var match = matches[index];
        Document.SelectionStart = match;
        Document.SelectionEnd = match + term.Length;
        MatchPosition.Text = $"{index + 1} / {matches.Count}";
        MatchPosition.IsVisible = true;
        // The query keeps keyboard focus, so the inactive editor does not scroll its caret.
        var presenter = Document.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        if (presenter != null)
            presenter.BringIntoView(presenter.TextLayout.HitTestTextPosition(match));
    }

    private void ReplaceCurrent()
    {
        if (Document.IsReadOnly || Query.Text is not { Length: > 0 } term) return;
        if (string.Equals(Document.SelectedText, term, SearchComparison))
            Document.SelectedText = Replacement.Text ?? "";
        Find(false);
    }
}

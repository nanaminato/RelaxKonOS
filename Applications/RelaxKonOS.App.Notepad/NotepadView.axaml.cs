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
        var editingSearch = FindBar.IsKeyboardFocusWithin;
        FindBar.IsVisible = NoMatches.IsVisible = ReplaceRow.IsVisible = false;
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
        Query.TextChanging += (_, _) => UpdateSearch();
        Document.TextChanging += (_, _) => NoMatches.IsVisible = false;
        Previous.Click += (_, _) => Find(true);
        NextMatch.Click += (_, _) => Find(false);
        CloseSearch.Click += (_, _) => HideSearch();
        ReplaceOne.Click += (_, _) => ReplaceCurrent();
        UpdateSearch();
        SizeChanged += (_, e) => { HeaderMenu.IsVisible = e.NewSize.Width >= 600; CompactMenu.IsVisible = !HeaderMenu.IsVisible; };
    }

    private void OpenFind(object? sender, RoutedEventArgs args) => ShowSearch(false);
    private void OpenReplace(object? sender, RoutedEventArgs args) => ShowSearch(true);

    private void ShowSearch(bool replace, bool useSelection = true)
    {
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

    private void UpdateSearch()
    {
        NoMatches.IsVisible = false;
        Previous.IsEnabled = NextMatch.IsEnabled = ReplaceOne.IsEnabled = !string.IsNullOrEmpty(Query.Text);
    }

    private void HandleSearchKeys(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && e.Key == Key.OemComma)
        {
            if (_model is { CanEditDocument: true } model && model.OpenSettingsCommand.CanExecute(null))
                model.OpenSettingsCommand.Execute(null);
        }
        else if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && e.Key is Key.F or Key.H)
            ShowSearch(e.Key == Key.H);
        else if (FindBar.IsVisible && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
            HideSearch();
        else if (e.Key == Key.F3 && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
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
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        var match = backwards
            ? text.AsSpan(0, start).LastIndexOf(term, comparison)
            : text.IndexOf(term, end, comparison);
        if (match < 0)
            match = backwards ? text.LastIndexOf(term, comparison) : text.IndexOf(term, comparison);
        NoMatches.IsVisible = match < 0;
        if (match < 0)
        {
            if (!FindBar.IsVisible) ShowSearch(false, useSelection: false);
            return;
        }
        Document.SelectionStart = match;
        Document.SelectionEnd = match + term.Length;
        // The query keeps keyboard focus, so the inactive editor does not scroll its caret.
        var presenter = Document.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        if (presenter != null)
            presenter.BringIntoView(presenter.TextLayout.HitTestTextPosition(match));
    }

    private void ReplaceCurrent()
    {
        if (Document.IsReadOnly || Query.Text is not { Length: > 0 } term) return;
        if (string.Equals(Document.SelectedText, term, StringComparison.OrdinalIgnoreCase))
            Document.SelectedText = Replacement.Text ?? "";
        Find(false);
    }
}

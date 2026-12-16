using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.Core.Windows;
using RelaxKonOS.Shell;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.Client.Services.SystemUi;

/// <summary>
/// Presentation state for one card in the window overview. It exists because selection is
/// cross-item state: an <see cref="ItemsControl"/> can style a highlighted row on its own, but a
/// wrapping card grid cannot, so the selected card is marked here instead of via a list control
/// whose built-in keyboard navigation would fight the host's global shortcuts.
/// </summary>
public sealed partial class WindowOverviewCard : ObservableObject
{
    public WindowOverviewCard(WindowOverviewItem item) => Item = item;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanCloseFromOverview))] private WindowOverviewItem _item;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowSelection))]
    private bool _isSelected;

    // A missing query preserves the selection. An unmatched query preserves only its position.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowSelection)), NotifyPropertyChangedFor(nameof(IsTitleMatch)),
     NotifyPropertyChangedFor(nameof(CanActivateFromOverview)), NotifyPropertyChangedFor(nameof(CanCloseFromOverview))]
    private bool? _matchesQuery;
    public bool IsTitleMatch => MatchesQuery == true;
    public bool CanActivateFromOverview => MatchesQuery != false;
    public bool CanCloseFromOverview => CanActivateFromOverview && !Item.HasOpenDialog;
    public bool ShowSelection => IsSelected && MatchesQuery != false;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(AccessibleTitle))]
    private string? _duplicateNumber;
    public string AccessibleTitle => DuplicateNumber is null ? Item.Title : $"{Item.Title} {DuplicateNumber}";

    [ObservableProperty] private bool _showFileName;
    [ObservableProperty] private string? _pathExcerpt;
    [ObservableProperty] private string? _matchedTitle;
    public string DisplayTitle => MatchedTitle ?? Item.Title;
    partial void OnMatchedTitleChanged(string? value) => OnPropertyChanged(nameof(DisplayTitle));
    partial void OnItemChanged(WindowOverviewItem value)
    {
        MatchedTitle = null;
        OnPropertyChanged(nameof(AccessibleTitle));
        OnPropertyChanged(nameof(DisplayTitle));
    }
    partial void OnIsSelectedChanged(bool value)
    {
        if (!value) MatchedTitle = null;
    }

    public WindowId WindowId => Item.WindowId;
}

/// <summary>
/// Host-owned system UI layer. It is the single place that decides whether the window overview is
/// open and the only place that turns global keyboard shortcuts into overview commands, so neither
/// a shell package nor an application can capture or re-route them.
/// </summary>
/// <remarks>
/// The coordinator deliberately exposes observable state: the overview view binds to it directly,
/// which keeps window-switch truth (<see cref="IWindowOverviewController"/>) in the framework and
/// presentation in one host object rather than in a second, redundant view model.
/// </remarks>
public sealed class SystemUiCoordinator : ObservableObject, IDisposable
{
    private readonly IWindowManager _windows;
    private readonly IWindowOverviewController _overview;
    private readonly ObservableCollection<WindowOverviewCard> _cards = [];

    private sealed record FocusReturn(WindowId Id, WeakReference<Control>? Field,
        (WeakReference<string> Text, int Start, int End)? Selection);
    private FocusReturn? _focusReturn;
    private bool _disposed;
    private readonly WindowTitleSearch _titleSearch = new() { IsPersistent = true };

    private bool _isQuerySelected;
    public bool IsQuerySelected { get => _isQuerySelected; private set => SetProperty(ref _isQuerySelected, value); }

    public string SearchText => _titleSearch.Query;
    public bool IsSearching => IsOverviewVisible && SearchText.Length != 0;
    public bool HasUnmatchedSelection => IsSearching && SelectedMatch is null;
    private int _matchCount;
    private int _matchPosition;
    public bool HasNoMatches => IsSearching && _matchCount == 0;
    public bool CanCycleMatches => HasUnmatchedSelection ? !HasNoMatches : HasMultipleMatches;
    public bool NeedsMatchSelection => HasUnmatchedSelection && !HasNoMatches;
    public bool ShowSingleMatchAction => NeedsMatchSelection && _matchCount == 1;
    public bool ShowMatchPosition => IsSearching && !HasNoMatches && !ShowSingleMatchAction;
    public bool ShowCycleHint => HasMultipleMatches && !HasUnmatchedSelection;
    public bool ShowDialogHint => !HasUnmatchedSelection && !HasMultipleMatches &&
        SelectedIndex >= 0 && SelectedIndex < Cards.Count && Cards[SelectedIndex].Item.HasOpenDialog;
    public bool ShowDefaultHint => !HasUnmatchedSelection && !HasMultipleMatches && !ShowDialogHint;
    public string MatchPosition => !ShowMatchPosition ? "" :
        HasUnmatchedSelection ? $"– / {_matchCount}" : $"{_matchPosition} / {_matchCount}";

    private void NotifySearch()
    {
        var searching = IsSearching;
        _matchCount = _matchPosition = 0;
        for (var i = 0; i < Cards.Count; i++)
        {
            var card = Cards[i];
            card.MatchesQuery = searching ? _titleSearch.Matches(SearchTitle(card)) : null;
            if (!card.IsTitleMatch) continue;
            _matchCount++;
            if (i == SelectedIndex) _matchPosition = _matchCount;
        }
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(MatchPosition));
        OnPropertyChanged(nameof(HasMultipleMatches));
        OnPropertyChanged(nameof(HasUnmatchedSelection));
        OnPropertyChanged(nameof(HasNoMatches));
        OnPropertyChanged(nameof(CanCycleMatches));
        OnPropertyChanged(nameof(NeedsMatchSelection));
        OnPropertyChanged(nameof(ShowSingleMatchAction));
        OnPropertyChanged(nameof(ShowMatchPosition));
        OnPropertyChanged(nameof(ShowCycleHint));
        OnPropertyChanged(nameof(ShowDialogHint));
        OnPropertyChanged(nameof(ShowDefaultHint));
    }

    internal event Action<WindowOverviewCard>? TitleMatched;
    internal event Action? RevealSelectionRequested;
    public bool HasMultipleMatches => IsSearching && _matchCount > 1;

    internal long SearchRevision { get; private set; }

    internal void SelectQuery()
    {
        if (!IsSearching) return;
        SearchRevision++;
        IsQuerySelected = true;
    }

    internal void ResetSearch()
    {
        SearchRevision++;
        IsQuerySelected = false;
        _titleSearch.Reset();
        if (SelectedIndex >= 0 && SelectedIndex < Cards.Count) Cards[SelectedIndex].MatchedTitle = null;
        NotifySearch();
    }

    // Only explicit number queries should include the visual duplicate badge.
    private string SearchTitle(WindowOverviewCard card) =>
        _titleSearch.IncludesWindowNumber ? card.AccessibleTitle : card.Item.Title;

    internal static bool IsValidQueryText(string text) =>
        !string.IsNullOrWhiteSpace(text) && !text.Any(ch => char.IsControl(ch) || ch is '\u2028' or '\u2029');

    internal void FindWindow(string text)
    {
        if (!IsOverviewVisible || _windows.IsSystemModalOpen || !IsValidQueryText(text)) return;
        if (IsQuerySelected)
        {
            IsQuerySelected = false;
            _titleSearch.Reset();
        }
        var index = _titleSearch.Find(text, Cards, SearchTitle);
        ShowSearchResult(index);
    }

    private void ShowSearchResult(int index)
    {
        SearchRevision++;
        if (index >= 0) SelectMatch(index);
        else if (SelectedIndex >= 0 && SelectedIndex < Cards.Count) Cards[SelectedIndex].MatchedTitle = null;
        NotifySearch();
    }

    private void SelectMatch(int index)
    {
        _shortRow = null;
        _overview.SelectIndex(index);
        TitleMatched?.Invoke(Cards[index]);
    }

    internal void CycleMatch(int direction)
    {
        if (_windows.IsSystemModalOpen || !CanCycleMatches) return;
        var index = _titleSearch.FindNext(Cards, SearchTitle, SelectedIndex, direction < 0);
        if (index >= 0) SelectMatch(index);
    }

    internal WindowOverviewCard? SelectedMatch =>
        IsOverviewVisible && SelectedIndex >= 0 && SelectedIndex < Cards.Count &&
        _titleSearch.Matches(SearchTitle(Cards[SelectedIndex])) ? Cards[SelectedIndex] : null;

    internal string RevealMatch(string title, TextBlock label) =>
        _titleSearch.RevealMatch(title, Cards.Select(card => card.Item.Title), label);

    public SystemUiCoordinator(IWindowManager windows, IWindowOverviewController overview)
    {
        _windows = windows;
        _overview = overview;
        _overview.Changed += OnOverviewChanged;
    }

    /// <summary>Overview cards in display order, most recently used first.</summary>
    public IReadOnlyList<WindowOverviewCard> Cards => _cards;

    public bool IsOverviewVisible => _overview.IsOverviewVisible;

    public int SelectedIndex => _overview.SelectedIndex;
    internal Func<(int Columns, int PageRows)>? MeasureOverviewGrid { get; set; }

    private (int Columns, int Column, WindowId LastWindow)? _shortRow;

    private void NavigateToCard(int index)
    {
        // Manual scrolling can hide the selection without changing its index.
        if (index >= 0 && index == SelectedIndex) RevealSelectionRequested?.Invoke();
        else _overview.SelectIndex(index);
    }

    private void MoveRow(int direction, bool page = false)
    {
        if (SelectedIndex < 0 || Cards.Count == 0) return;
        var (columns, pageRows) = MeasureOverviewGrid?.Invoke() ?? (1, 1);
        var rows = (Cards.Count + columns - 1) / columns;
        var row = page
            ? Math.Clamp(SelectedIndex / columns + direction * pageRows, 0, rows - 1)
            : (SelectedIndex / columns + direction + rows) % rows;
        // A partial final row should not change the intended column on the return trip.
        var column = _shortRow is { } saved && saved.Columns == columns
            ? saved.Column : SelectedIndex % columns;
        var target = row * columns + column;
        _shortRow = target >= Cards.Count ? (columns, column, Cards[^1].WindowId) : null;
        NavigateToCard(Math.Min(target, Cards.Count - 1));
    }

    public bool HasWindows => _cards.Count > 0;

    /// <summary>Raised after any state the host window mirrors (visibility, selection, cards).</summary>
    public event EventHandler? Changed;

    // ── Commands ──

    /// <summary>
    /// Opens the overview unless the desktop is blocked by a shell/system modal, which outranks the
    /// task switcher, or unless there is nothing to switch between.
    /// </summary>
    public bool ShowOverview()
    {
        if (_windows.IsSystemModalOpen) return false;
        if (_overview.IsOverviewVisible) return true;

        // Remember what had focus so closing the overview without picking another window puts the
        // user back where they were, rather than on an arbitrary window.
        _focusReturn = null;
        if (_windows.ActiveWindow is { } active)
        {
            var field = TopLevel.GetTopLevel(active.View)?.FocusManager?.GetFocusedElement() as Control;
            if (field is not null && !active.View.IsVisualAncestorOf(field)) field = null;
            _focusReturn = new FocusReturn(active.Info.Id, field is null ? null : new WeakReference<Control>(field),
                field is TextBox { Text: { } text } box
                    ? (new WeakReference<string>(text), box.SelectionStart, box.SelectionEnd) : null);
        }
        if (!_overview.ShowOverview())
        {
            _focusReturn = null;
            return false;
        }
        return true;
    }

    // A departing workspace has no usable focus target, even while its layout is being saved.
    internal void DismissOverviewForSessionEnd()
    {
        _focusReturn = null;
        if (_overview.IsOverviewVisible) _overview.HideOverview();
    }

    /// <summary>Closes the overview and restores the focus it borrowed.</summary>
    public void HideOverview()
    {
        if (!_overview.IsOverviewVisible) return;

        var returnTo = _focusReturn;
        _focusReturn = null;
        _overview.HideOverview();
        RestoreFocus(returnTo);
    }

    public bool ToggleOverview()
    {
        if (_overview.IsOverviewVisible)
        {
            HideOverview();
            return false;
        }
        return ShowOverview();
    }

    public bool MoveSelection(int direction) => _overview.MoveSelection(direction);

    /// <summary>Brings the highlighted window forward. The target receives focus, so nothing is restored.</summary>
    public bool ActivateSelection()
    {
        if (HasUnmatchedSelection) return false;
        _focusReturn = null;
        return _overview.ActivateSelection();
    }

    /// <summary>Brings a specific window forward, used when a card is clicked.</summary>
    public bool ActivateWindow(WindowId windowId)
    {
        if (!IsSearchTarget(windowId)) return false;
        // The target receives focus, so nothing needs to be restored afterwards.
        _focusReturn = null;
        return _overview.Activate(windowId);
    }

    internal Task<bool> CanCloseHostAsync()
    {
        if (IsOverviewVisible) HideOverview();
        return _windows.CanCloseHostAsync();
    }

    private bool IsSearchTarget(WindowId id) =>
        !IsSearching || Cards.Any(card => card.WindowId == id && card.IsTitleMatch);

    public bool CloseSelection() => !HasUnmatchedSelection && _overview.CloseSelection();

    /// <summary>Closes a specific window from its card; the overview yields to any confirmation dialog.</summary>
    public bool CloseWindow(WindowId windowId) => IsSearchTarget(windowId) && _overview.Close(windowId);

    public bool CycleApplication(int direction)
    {
        if (_windows.IsSystemModalOpen) return false;
        return _overview.CycleApplication(direction);
    }

    /// <summary>
    /// Global shortcut routing. Returns true when the coordinator consumed the key, which is what
    /// lets the host stop a managed window from also acting on it.
    /// </summary>
    public bool HandleKey(Key key, KeyModifiers modifiers)
    {
        if (key == Key.F4 && modifiers == KeyModifiers.Alt)
        {
            if (_overview.IsOverviewVisible) HideOverview();
            else if (_windows.ActiveWindow is { } active) _windows.Close(active);
            else return false;
            return true;
        }

        if (_overview.IsOverviewVisible)
        {
            if (IsSearching && key == Key.A && modifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                SelectQuery();
                return true;
            }
            if (IsQuerySelected && modifiers == KeyModifiers.None && key is Key.Back or Key.Delete or Key.Space)
            {
                ResetSearch();
                return true;
            }
            if (IsSearching && key == Key.Back && modifiers == KeyModifiers.Control)
            {
                ResetSearch();
                return true;
            }
            if (IsSearching && key == Key.Back && modifiers == KeyModifiers.None)
            {
                _titleSearch.RemoveLastElement();
                var match = SelectedMatch != null ? SelectedIndex : -1;
                // Keep an explicit F3 selection, otherwise rank the shortened query just like new input.
                if (match < 0 && IsSearching)
                    match = _titleSearch.Find(string.Empty, Cards, SearchTitle);
                ShowSearchResult(match);
                return true;
            }
            if (IsSearching && key == Key.Space && modifiers == KeyModifiers.None)
            {
                // The host consumes Space before text input so it cannot activate a partial match.
                if (!_windows.IsSystemModalOpen)
                    ShowSearchResult(_titleSearch.Find(" ", Cards, SearchTitle));
                return true;
            }
            // Keep the filter when closing a card. The adjacent card may not match it.
            // Input method and system shortcuts must not accept a card or close it.
            if (modifiers != KeyModifiers.None && key is Key.Delete or Key.Enter or Key.Space) return true;
            if (HasUnmatchedSelection && key is Key.Enter or Key.Space or Key.Delete)
                return true;
            if (key is Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Left or Key.Right or Key.Up or Key.Down or Key.Tab)
            {
                // A repeated Win+Tab or a modified cursor key must not discard a title search.
                if (modifiers != KeyModifiers.None && !(key == Key.Tab && modifiers == KeyModifiers.Shift))
                    return true;
                ResetSearch();
            }
            if (key is Key.Home or Key.End or Key.Left or Key.Right or Key.Tab or Key.Delete)
                _shortRow = null;
            switch (key)
            {
                case var shortcut when _titleSearch.IsCycleShortcut(shortcut, modifiers):
                    CycleMatch(modifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
                    return true;
                case Key.Escape:
                    HideOverview();
                    return true;
                case Key.Home:
                    NavigateToCard(0);
                    return true;
                case Key.End:
                    NavigateToCard(Cards.Count - 1);
                    return true;
                case Key.PageUp:
                case Key.PageDown:
                    MoveRow(key == Key.PageUp ? -1 : 1, page: true);
                    return true;
                case Key.Up:
                case Key.Down:
                    MoveRow(key == Key.Up ? -1 : 1);
                    return true;
                case Key.Left:
                case Key.Tab when modifiers == KeyModifiers.Shift:
                    MoveSelection(-1);
                    return true;
                case Key.Right:
                case Key.Tab:
                    MoveSelection(1);
                    return true;
                case Key.Enter:
                case Key.Space:
                    ActivateSelection();
                    return true;
                case Key.Delete:
                    CloseSelection();
                    return true;
                default:
                    return false;
            }
        }

        if (key != Key.Tab) return false;

        // Task view stays open after release. Leave unrelated modified Tab chords to the app.
        if (modifiers == KeyModifiers.Meta || modifiers == (KeyModifiers.Control | KeyModifiers.Alt))
        {
            // A second Win+Tab must not close the view that the first one opened, so this gesture
            // only opens. When a shell/system modal owns the desktop the key is still consumed, so
            // Tab cannot reach inside the prompt and move focus there.
            ShowOverview();
            return true;
        }

        return modifiers switch
        {
            KeyModifiers.Alt => CycleApplication(1),
            KeyModifiers.Alt | KeyModifiers.Shift => CycleApplication(-1),
            _ => false
        };
    }

    private void RestoreFocus(FocusReturn? target)
    {
        if (target is not { } previous) return;
        var window = _windows.Windows.FirstOrDefault(candidate => candidate.Info.Id == previous.Id);
        if (window is null) return;
        _windows.Focus(window);
        if (_windows.ActiveWindow != window || previous.Field is null ||
            !previous.Field.TryGetTarget(out var field) ||
            !field.IsEffectivelyVisible || !field.IsEffectivelyEnabled || !window.View.IsVisualAncestorOf(field) ||
            !field.Focus()) return;
        if (field is TextBox box && previous.Selection is { } selection &&
            selection.Text.TryGetTarget(out var text) && ReferenceEquals(text, box.Text))
        {
            if (selection.Start == selection.End) box.CaretIndex = selection.Start;
            box.SelectionStart = selection.Start;
            box.SelectionEnd = selection.End;
        }
    }

    // ── Projection ──

    private void OnOverviewChanged(object? sender, EventArgs e) => Sync();

    /// <summary>
    /// Reconciles the card list with the projection. Cards are matched by window id so an existing
    /// card keeps its instance: a re-used card does not restart its theme transition, and the panel
    /// does not flicker every time the active window changes.
    /// </summary>
    private void Sync()
    {
        var items = _overview.Items;
        if (_shortRow is { } saved && (!IsOverviewVisible || items.Count == 0 || items.Count != _cards.Count ||
            SelectedIndex != items.Count - 1 || items[^1].WindowId != saved.LastWindow))
            _shortRow = null;
        // Selection and thumbnail changes normally leave both order and titles intact.
        Dictionary<WindowId, WindowOverviewCard>? existing = null;
        var titlesChanged = _cards.Count != items.Count;

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var isSelected = i == _overview.SelectedIndex;

            if (i < _cards.Count && _cards[i].WindowId == item.WindowId)
            {
                var same = _cards[i];
                titlesChanged |= same.Item.Title != item.Title;
                same.Item = item;
                same.IsSelected = isSelected;
                continue;
            }

            titlesChanged = true;
            existing ??= _cards.ToDictionary(card => card.WindowId);
            if (existing.TryGetValue(item.WindowId, out var card))
            {
                card.Item = item;
                card.IsSelected = isSelected;
                var current = _cards.IndexOf(card);
                // Positions before i already hold the right cards, so moving a later card up cannot
                // disturb them.
                if (current != i) _cards.Move(current, i);
            }
            else
            {
                card = new WindowOverviewCard(item) { IsSelected = isSelected };
                _cards.Insert(i, card);
            }
        }

        while (_cards.Count > items.Count) _cards.RemoveAt(_cards.Count - 1);
        if (titlesChanged)
        {
            var excerpts = new Dictionary<string, string>(StringComparer.Ordinal);
            var tails = WindowTitleSearch.DistinctFileTitles(items.Select(item => item.Title), excerpts);
            // Creation order is independent of focus, so switching windows keeps their numbers.
            var byId = _cards.ToDictionary(card => card.WindowId);
            var ordered = _windows.Windows.Where(window => byId.ContainsKey(window.Info.Id))
                .Select(window => byId[window.Info.Id]);
            foreach (var group in ordered.GroupBy(card => card.Item.Title, StringComparer.OrdinalIgnoreCase))
            {
                var duplicate = group.Count() > 1;
                var number = 0;
                foreach (var card in group)
                {
                    card.ShowFileName = tails.Contains(card.Item.Title);
                    card.PathExcerpt = excerpts.GetValueOrDefault(card.Item.Title);
                    card.DuplicateNumber = duplicate ? $"#{++number}" : null;
                }
            }
        }

        // The controller also hides itself when the last window closes; drop the stored focus so a
        // later, unrelated hide cannot resurrect a window that no longer exists.
        if (!_overview.IsOverviewVisible)
        {
            _focusReturn = null;
            IsQuerySelected = false;
            _titleSearch.Reset();
            foreach (var card in _cards) card.MatchedTitle = null;
        }

        OnPropertyChanged(nameof(IsOverviewVisible));
        OnPropertyChanged(nameof(SelectedIndex));
        OnPropertyChanged(nameof(HasWindows));
        NotifySearch();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _overview.Changed -= OnOverviewChanged;
    }
}

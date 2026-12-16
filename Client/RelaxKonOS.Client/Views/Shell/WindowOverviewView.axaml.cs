using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Services.SystemUi;
using RelaxKonOS.Protocol.Workspace.SystemStyles;
using RelaxKonOS.UI.Themes.SystemStyle;

namespace RelaxKonOS.Client.Views.Shell;

/// <summary>
/// The host's window overview / task switcher surface. It renders whatever
/// <see cref="SystemUiCoordinator"/> projects and never talks to a window, an application or the
/// window manager itself - every action goes back through the coordinator's commands.
/// </summary>
/// <remarks>
/// The three task-switcher recipes (<c>windows-grid</c>, <c>macos-strip</c>, <c>gnome-overview</c>)
/// are selected by mirroring the <c>SystemStyle.TaskSwitcher</c> resource into a class on the root
/// border, so the layout differences live in this file's styles rather than in three forked views.
/// </remarks>
public partial class WindowOverviewView : UserControl
{
    /// <summary>
    /// The active <c>TaskSwitcherRecipe</c>, mirrored from the host's style resource. As with the
    /// window chrome, this is a recipe *selector*: a style can choose a reviewed variant, never
    /// contribute markup, a colour or a size of its own.
    /// </summary>
    private static readonly StyledProperty<object?> RecipeProperty =
        AvaloniaProperty.Register<WindowOverviewView, object?>("Recipe");

    /// <summary>Enter motion, both driven by <c>OverviewEnterDuration</c>. See <see cref="PlayEnterTransition"/>.</summary>
    private readonly DoubleTransition _panelFade = new() { Property = OpacityProperty };
    private readonly TransformOperationsTransition _panelScale = new() { Property = RenderTransformProperty };
    private readonly DoubleTransition _scrimFade = new() { Property = OpacityProperty };

    private static readonly (string Class, string? Recipe)[] RecipeClasses =
    [
        ("recipe-windows-grid", TaskSwitcherRecipes.WindowsGrid),
        ("recipe-macos-strip", TaskSwitcherRecipes.MacOsStrip),
        ("recipe-gnome-overview", TaskSwitcherRecipes.GnomeOverview),
    ];

    static WindowOverviewView()
    {
        RecipeProperty.Changed.AddClassHandler<WindowOverviewView>((view, _) => view.ApplyRecipe());
    }

    public WindowOverviewView()
    {
        InitializeComponent();
        Loaded += (_, _) => ObserveSelection(Coordinator);
        Unloaded += (_, _) => ObserveSelection(null);
        DataContextChanged += (_, _) => { if (IsLoaded) ObserveSelection(Coordinator); };
        SizeChanged += (_, e) =>
        {
            var shortWindow = e.NewSize.Height < 390;
            var side = Math.Clamp((e.NewSize.Width - 656) / 2, 12, 40);
            OverviewLayout.Margin = shortWindow || e.NewSize.Width < 500
                ? new Thickness(12) : new Thickness(side, 44, side, 26);
            OverviewLayout.RowSpacing = shortWindow ? 4 : 18;
            OverviewHint.IsVisible = !shortWindow && !ClipboardFailure.IsVisible;
        };
        // Typing and changes to the match controls both shift the end of a long query.
        QueryViewport.ScrollChanged += (_, e) =>
        {
            if (e.ExtentDelta.X != 0 || e.ViewportDelta.X != 0)
                QueryViewport.Offset = new Vector(Math.Max(0, QueryViewport.Extent.Width - QueryViewport.Viewport.Width), 0);
        };
        OverviewScroll.SizeChanged += (_, e) =>
        {
            // Reserve both card margins and room for the vertical scrollbar.
            FitCardWidth(e.NewSize.Width);
            Resources["OverviewAvailableHeight"] = Math.Max(0, e.NewSize.Height - 20);
            if (_observed?.SelectedMatch is not null) RefreshTitleMatch();
            RevealSelection();
        };
        PART_Cards.Transitions = new Transitions { _panelFade, _panelScale };
        PART_Root.Transitions = new Transitions { _scrimFade };
    }

    /// <summary>The coordinator this overview drives; set by the host window when the view is created.</summary>
    public SystemUiCoordinator? Coordinator => DataContext as SystemUiCoordinator;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // A resource observable, rather than a one-off lookup, means an overview opened after a
        // style switch already renders the new recipe without being recreated.
        Bind(RecipeProperty, this.GetResourceObservable(SystemStyleRecipeKeys.TaskSwitcher));
        ApplyRecipe();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsVisibleProperty) return;

        _clipboardVersion++;
        if (ClipboardFailure?.IsVisible == true) SetClipboardFailure(false);
        if (!IsVisible) QueryViewport?.ContextMenu?.Close();
        if (IsVisible)
        {
            PlayEnterTransition();
            // The overview owns the keyboard while it is open. Without this, focus would stay on
            // whichever application control had it and that control would see the keys first.
            Dispatcher.UIThread.Post(OnOverviewShown, DispatcherPriority.Input);
        }
    }

    private SystemUiCoordinator? _observed;
    private int _lastIndex = -1;

    private void ObserveSelection(SystemUiCoordinator? coordinator)
    {
        if (_observed is not null)
        {
            _observed.Changed -= SelectionChanged;
            _observed.PropertyChanged -= SearchChanged;
            _observed.TitleMatched -= ShowTitleMatch;
            _observed.RevealSelectionRequested -= RevealSelection;
            if (_observed.MeasureOverviewGrid == MeasureGrid) _observed.MeasureOverviewGrid = null;
        }
        _observed = coordinator;
        if (_observed is not null)
        {
            _observed.Changed += SelectionChanged;
            _observed.PropertyChanged += SearchChanged;
            _observed.TitleMatched += ShowTitleMatch;
            _observed.RevealSelectionRequested += RevealSelection;
            _observed.MeasureOverviewGrid = MeasureGrid;
        }
        RevealSelection();
    }

    private (int Columns, int PageRows) MeasureGrid()
    {
        if (PART_Cards.ContainerFromIndex(0) is not { } first) return (1, 1);
        var count = 1;
        while (PART_Cards.ContainerFromIndex(count) is { } next && Math.Abs(next.Bounds.Y - first.Bounds.Y) < 1)
            count++;
        if (PART_Cards.ContainerFromIndex(count) is not { } secondRow) return (count, 1);
        var pitch = Math.Max(1, secondRow.Bounds.Y - first.Bounds.Y);
        return (count, Math.Max(1, (int)(OverviewScroll.Viewport.Height / pitch)));
    }

    private void SearchChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemUiCoordinator.SearchText) &&
            ClipboardFailure.IsVisible && _failureRevision != _observed?.SearchRevision)
            SetClipboardFailure(false);
    }

    private void SelectionChanged(object? sender, EventArgs e)
    {
        if (_observed?.SelectedIndex != _lastIndex) RevealSelection();
        else if (_observed?.SelectedMatch is not null) RefreshTitleMatch();
    }

    private void RefreshTitleMatch()
    {
        // Wait for rebound or resized labels to have their current layout.
        Dispatcher.UIThread.Post(() =>
        {
            if (IsEffectivelyVisible && _observed?.SelectedMatch is { } card) ShowTitleMatch(card);
        }, DispatcherPriority.Loaded);
    }

    private void RevealSelection()
    {
        if (!IsVisible || _observed is not { IsOverviewVisible: true } coordinator) return;
        _lastIndex = coordinator.SelectedIndex;
        Dispatcher.UIThread.Post(() =>
        {
            if (IsEffectivelyVisible && _observed is { IsOverviewVisible: true, SelectedIndex: >= 0 } current)
                PART_Cards.ContainerFromIndex(current.SelectedIndex)?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    internal bool IsQueryMenuOpen => QueryViewport.ContextMenu?.IsOpen == true;

    private int _clipboardVersion;
    private long _failureRevision;

    private void SetClipboardFailure(bool failed, bool invalidPaste = false)
    {
        InvalidPaste.IsVisible = invalidPaste;
        ClipboardFailure.IsVisible = failed;
        OverviewHint.IsVisible = !failed && Bounds.Height >= 390;
    }

    private void ReportClipboardFailure(SystemUiCoordinator coordinator, int version, long revision)
    {
        if (version != _clipboardVersion || !IsFocused || Coordinator != coordinator ||
            !coordinator.IsOverviewVisible || coordinator.SearchRevision != revision) return;
        _failureRevision = revision;
        SetClipboardFailure(true);
    }

    private void QueryMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (Coordinator is not { IsSearching: true } coordinator || TopLevel.GetTopLevel(this)?.Clipboard is null)
        {
            e.Cancel = true;
            return;
        }
        coordinator.SelectQuery();
    }

    private enum QueryAction { Cut, Copy, Paste }

    private async void CutQuery_OnClick(object? sender, RoutedEventArgs e) => await EditQueryAsync(QueryAction.Cut);
    private async void CopyQuery_OnClick(object? sender, RoutedEventArgs e) => await EditQueryAsync(QueryAction.Copy);
    private async void PasteQuery_OnClick(object? sender, RoutedEventArgs e) => await EditQueryAsync(QueryAction.Paste);

    private async Task EditQueryAsync(QueryAction action)
    {
        QueryViewport.ContextMenu?.Close();
        if (Coordinator is not { IsSearching: true, IsQuerySelected: true } coordinator ||
            TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard || !Focus()) return;
        if (action == QueryAction.Paste)
            await PasteTitleAsync(coordinator, async () => await clipboard.TryGetTextAsync());
        else
            await CopyQueryAsync(coordinator, action == QueryAction.Cut, text => clipboard.SetTextAsync(text));
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || !IsFocused || Coordinator is not { IsOverviewVisible: true } coordinator ||
            TopLevel.GetTopLevel(this) is not { Clipboard: { } clipboard } ||
            Application.Current?.PlatformSettings?.HotkeyConfiguration is not { } shortcuts) return;

        if (coordinator.IsSearching && ((e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift) ||
            (e.Key == Key.Apps && e.KeyModifiers == KeyModifiers.None)))
        {
            e.Handled = true;
            coordinator.SelectQuery();
            if (QueryViewport.ContextMenu is { } menu)
            {
                menu.Open(QueryViewport);
                menu.Items.OfType<MenuItem>().FirstOrDefault()?.Focus(NavigationMethod.Tab);
            }
            return;
        }
        if (coordinator.IsQuerySelected)
        {
            var cut = shortcuts.Cut.Any(gesture => gesture.Matches(e));
            if (cut || shortcuts.Copy.Any(gesture => gesture.Matches(e)))
            {
                e.Handled = true;
                await CopyQueryAsync(coordinator, cut, text => clipboard.SetTextAsync(text));
                return;
            }
        }
        if (!shortcuts.Paste.Any(gesture => gesture.Matches(e))) return;
        e.Handled = true;
        await PasteTitleAsync(coordinator, async () => await clipboard.TryGetTextAsync());
    }

    internal async Task CopyQueryAsync(SystemUiCoordinator coordinator, bool cut, Func<string, Task> writeText)
    {
        if (!coordinator.IsQuerySelected || !coordinator.IsSearching) return;
        var revision = coordinator.SearchRevision;
        SetClipboardFailure(false);
        var version = ++_clipboardVersion;
        try { await writeText(coordinator.SearchText); }
        catch (Exception) { ReportClipboardFailure(coordinator, version, revision); return; }

        // A delayed cut must never clear a replacement query or a newly opened overview.
        if (cut && version == _clipboardVersion && IsFocused && Coordinator == coordinator &&
            coordinator.IsOverviewVisible && coordinator.IsQuerySelected && coordinator.SearchRevision == revision)
            coordinator.ResetSearch();
    }

    internal async Task PasteTitleAsync(SystemUiCoordinator coordinator, Func<Task<string?>> readText)
    {
        SetClipboardFailure(false);
        var version = ++_clipboardVersion;
        var revision = coordinator.SearchRevision;
        string? text;
        try { text = await readText(); }
        catch (Exception) { ReportClipboardFailure(coordinator, version, revision); return; }

        // Clipboard access can finish after a new overview session or another edit.
        if (version != _clipboardVersion || !IsFocused || Coordinator != coordinator ||
            !coordinator.IsOverviewVisible || coordinator.SearchRevision != revision) return;
        var query = text?.Trim() ?? string.Empty;
        if (!SystemUiCoordinator.IsValidQueryText(query))
        {
            _failureRevision = revision;
            SetClipboardFailure(true, invalidPaste: true);
            return;
        }
        coordinator.FindWindow(query);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (e.Handled || !IsFocused || string.IsNullOrEmpty(e.Text) ||
            Coordinator is not { IsOverviewVisible: true } coordinator) return;
        coordinator.FindWindow(e.Text);
        e.Handled = true;
    }

    private void ShowTitleMatch(WindowOverviewCard card)
    {
        if (_observed is { } coordinator &&
            PART_Cards.ContainerFromIndex(coordinator.SelectedIndex) is { } container &&
            container.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(label =>
                label.Classes.Contains("overview-card-title")) is { } title &&
            (title.Text != card.Item.Title || card.MatchedTitle is not null || title.TextLayout.TextLines.Any(line => line.HasCollapsed)))
            card.MatchedTitle = coordinator.RevealMatch(card.Item.Title, title);
    }

    private void OnOverviewShown()
    {
        if (IsVisible) Focus();
        RevealSelection();
    }

    /// <summary>
    /// Mirrors the recipe into the root's classes; an unknown or missing recipe leaves the default
    /// Windows-like variant in place, so a broken manifest can only ever degrade to the built-in
    /// template.
    /// </summary>
    private void ApplyRecipe()
    {
        var recipe = GetValue(RecipeProperty) as string;
        var known = RecipeClasses.Any(entry => entry.Recipe == recipe);

        foreach (var (className, expected) in RecipeClasses)
            PART_Root.Classes.Set(className, known ? recipe == expected : expected == TaskSwitcherRecipes.WindowsGrid);
        if (OverviewScroll is { Bounds.Width: > 0 } scroll) FitCardWidth(scroll.Bounds.Width);
    }

    private void FitCardWidth(double width)
    {
        // Retain each recipe's preferred width on large screens. Allow two readable cards
        // before the wrap panel would otherwise leave most of a medium window empty.
        var minimum = (GetValue(RecipeProperty) as string) switch
        {
            TaskSwitcherRecipes.MacOsStrip => 288,
            TaskSwitcherRecipes.GnomeOverview => 200,
            _ => 232
        };
        var pairWidth = Math.Floor((width - 20) / 2) - 20;
        Resources["OverviewAvailableWidth"] = pairWidth >= minimum ? pairWidth : Math.Max(0, width - 40);
    }

    /// <summary>
    /// A single opacity + scale entrance whose duration is the style's <c>OverviewEnterDuration</c>.
    /// The host already collapses every duration token to <c>ReducedMotionDuration</c> when the user
    /// asks for reduced motion, so this animation respects that setting without a second switch here.
    /// </summary>
    private void PlayEnterTransition()
    {
        var duration = this.TryFindResource("OverviewEnterDuration", out var value) && value is TimeSpan span
            ? span
            : TimeSpan.Zero;

        _panelFade.Duration = duration;
        _panelScale.Duration = duration;
        _scrimFade.Duration = duration;

        if (duration == TimeSpan.Zero)
        {
            PART_Root.Opacity = PART_Cards.Opacity = 1;
            PART_Cards.RenderTransform = null;
            return;
        }

        PART_Root.Opacity = 0;
        PART_Cards.Opacity = 0;
        PART_Cards.RenderTransform = new ScaleTransform(0.985, 0.985);

        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible) return;
            PART_Root.Opacity = 1;
            PART_Cards.Opacity = 1;
            PART_Cards.RenderTransform = new ScaleTransform(1, 1);
        }, DispatcherPriority.Render);
    }

    private void CycleMatch_OnClick(object? sender, RoutedEventArgs e)
    {
        Coordinator?.CycleMatch(sender == PreviousOverviewMatch ? -1 : 1);
        Focus();
    }

    private void ClearSearch_OnClick(object? sender, RoutedEventArgs e)
    {
        Coordinator?.ResetSearch();
        Focus();
    }

    private void CardOpen_OnClick(object? sender, RoutedEventArgs e)
    {
        if (Coordinator is not { } coordinator) return;
        if ((sender as Control)?.DataContext is not WindowOverviewCard card) return;
        coordinator.ActivateWindow(card.WindowId);
    }

    private void CardClose_OnClick(object? sender, RoutedEventArgs e)
    {
        if (Coordinator is not { } coordinator) return;
        if ((sender as Control)?.DataContext is not WindowOverviewCard { CanCloseFromOverview: true } card) return;
        // Return typing focus before closing. A document's save prompt can then take focus.
        Focus();
        coordinator.CloseWindow(card.WindowId);
    }

    /// <summary>
    /// Clicking the dimmed area behind the cards dismisses the overview. Only a press that landed
    /// on the backdrop itself counts: a press inside a card reaches the backdrop through bubbling
    /// and must not close the view the user is working in.
    /// </summary>
    private void Backdrop_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, PART_Root)) return;
        Coordinator?.HideOverview();
    }
}

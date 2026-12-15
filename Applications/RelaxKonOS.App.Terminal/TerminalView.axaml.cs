using RelaxKonOS.AppSDK;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using RelaxKonOS.Protocol.Workspace;

namespace RelaxKonOS.App.Terminal;

/// <summary>
/// Hosts one terminal session. RoyalTerminal is the only desktop engine, so this view only places
/// the surface the view-model exposes and forwards the shared chrome actions — clipboard,
/// select-all, clear-screen and focus.
/// </summary>
public partial class TerminalView : UserControl, ITerminalTabContent
{
    private readonly MenuItem _copyItem = new() { IsEnabled = false };
    private readonly MenuItem _pasteItem = new() { IsEnabled = false };
    private readonly MenuItem _selectAllItem = new();
    private readonly MenuItem _findItem = new() { InputGesture = KeyGesture.Parse("Ctrl+Shift+F") };
    private readonly DispatcherTimer _findTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly MenuItem _clearItem = new();
    private readonly ContextMenu _contextMenu;
    private ITerminalSurface? _surface;
    private bool _nativeVisible = true;
    private int _openFlyouts;

    public TerminalView()
    {
        InitializeComponent();
        _copyItem.Click += OnCopyClicked;
        _pasteItem.Click += OnPasteClicked;
        _selectAllItem.Click += OnSelectAllClicked;
        _clearItem.Click += OnClearClicked;
        _findItem.Click += OnFindClicked;
        _contextMenu = new ContextMenu { Items = { _copyItem, _pasteItem, _findItem, _selectAllItem, new Separator(), _clearItem } };
        AddHandler(KeyDownEvent, OnFindKey, RoutingStrategies.Tunnel);
        PreviousMatch.Click += (_, _) => MoveMatch(true);
        NextMatch.Click += (_, _) => MoveMatch(false);
        CloseFind.Click += (_, _) => EndFind(true);
        ClearQuery.Click += (_, _) =>
        {
            FindBox.Focus();
            FindBox.Clear();
        };
        // The engine completes searches asynchronously without a status event.
        _findTimer.Tick += (_, _) => RefreshFindCount();
        FindBox.TextChanged += (_, _) =>
        {
            if (!FindBar.IsVisible || _surface is null) return;
            if (FindBox.Text is { Length: > 0 } text) _surface.StartSearch(text);
            else _surface.EndSearch();
            RefreshFindCount();
        };
    }

    protected override async void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (DataContext is not TerminalTabViewModel vm)
            return;

        vm.PropertyChanged += OnViewModelPropertyChanged;
        vm.SurfaceChanged += OnSurfaceChanged;
        try { await vm.AttachAsync(); }
        catch { /* keep the window usable if the first connection fails */ }
        HostBackground(vm.Appearance);
        ApplyPadding(vm);
        FocusTerminal();
    }

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        if (DataContext is TerminalTabViewModel vm)
        {
            vm.PropertyChanged -= OnViewModelPropertyChanged;
            vm.SurfaceChanged -= OnSurfaceChanged;
            EndFind(false);
            vm.Detach();
        }
        ReleaseSurface();
        base.OnUnloaded(e);
    }

    /// <summary>
    /// Places the surface the view-model just created. A web-rendered surface is an operating-system
    /// child window and has to be told whether it may show itself; the in-process control ignores it.
    /// </summary>
    private void OnSurfaceChanged(object? sender, EventArgs e)
    {
        ReleaseSurface();
        TerminalHost.Children.Clear();
        _surface = (DataContext as TerminalTabViewModel)?.Surface;
        if (_surface is null)
            return;

        _surface.SelectionChanged += OnSurfaceSelectionChanged;
        _surface.View.PointerPressed += OnTerminalPressed;
        if (DataContext is TerminalTabViewModel model)
            RefreshContextLabels(model);
        _surface.View.ContextMenu = _contextMenu;
        ApplyNativeVisibility();
        TerminalHost.Children.Add(_surface.View);
        _copyItem.IsEnabled = _surface.HasSelection;
        if (DataContext is TerminalTabViewModel vm)
            HostBackground(vm.Appearance);
    }

    private void ReleaseSurface()
    {
        if (_surface is not { } surface)
            return;
        EndFind(false);
        surface.SelectionChanged -= OnSurfaceSelectionChanged;
        surface.View.PointerPressed -= OnTerminalPressed;
        surface.View.ContextMenu = null;
        _surface = null;
    }

    Control ITerminalTabContent.Control => this;

    /// <summary>Hides or restores a native session surface with its window (see <see cref="ITerminalSurface.SetNativeVisible"/>).</summary>
    public void SetNativeSurfaceVisible(bool visible)
    {
        _nativeVisible = visible;
        if (visible && FindBar.IsVisible) _findTimer.Start();
        else _findTimer.Stop();
        ApplyNativeVisibility();
    }

    /// <summary>The session menu is drawn by Avalonia, so the native surface steps aside while it is open.</summary>
    private void SessionMenu_Opened(object? sender, EventArgs e)
    {
        MenuCopyItem.IsEnabled = _surface?.HasSelection == true;
        _openFlyouts++;
        ApplyNativeVisibility();
    }

    private void SessionMenu_Closed(object? sender, EventArgs e)
    {
        _openFlyouts = Math.Max(0, _openFlyouts - 1);
        ApplyNativeVisibility();
        FocusSession();
    }

    private void ApplyNativeVisibility() => _surface?.SetNativeVisible(_nativeVisible && _openFlyouts == 0);

    private void OnTerminalPressed(object? sender, PointerPressedEventArgs e)
    {
        _copyItem.IsEnabled = _surface?.HasSelection == true;
        Dispatcher.UIThread.Post(FocusTerminal);
    }

    private void OnSurfaceSelectionChanged(object? sender, EventArgs e) =>
        _copyItem.IsEnabled = _surface?.HasSelection == true;

    private void RefreshContextLabels(TerminalTabViewModel model)
    {
        _findItem.Header = model.FindLabel;
        _copyItem.Header = model.CopyLabel;
        _pasteItem.Header = model.PasteLabel;
        _pasteItem.IsEnabled = model.CanPaste;
        _selectAllItem.Header = model.SelectAllLabel;
        _clearItem.Header = model.ClearLabel;
    }

    private void OnFindClicked(object? sender, RoutedEventArgs e) => BeginFind();

    private void BeginFind()
    {
        if (_surface is null || !IsEffectivelyVisible) return;
        SessionHeader.IsVisible = false;
        FindBar.IsVisible = true;
        RefreshFindCount();
        _findTimer.Start();
        FindBox.Focus(NavigationMethod.Tab);
        FindBox.SelectAll();
    }

    private void EndFind(bool restoreFocus)
    {
        if (!FindBar.IsVisible) return;
        _findTimer.Stop();
        FindBar.IsVisible = false;
        SessionHeader.IsVisible = true;
        FindBox.Clear();
        _surface?.EndSearch();
        if (restoreFocus) FocusTerminal();
    }

    private void RefreshFindCount()
    {
        if (_surface is null || DataContext is not TerminalTabViewModel model) return;
        var (position, total) = _surface.SearchStatus;
        var empty = string.IsNullOrEmpty(FindBox.Text);
        ClearQuery.IsVisible = !empty;
        if (total <= 1 && (PreviousMatch.IsFocused || NextMatch.IsFocused)) FindBox.Focus();
        FindCount.Text = empty ? "" : total <= 0 ? model.NoMatchesLabel : $"{position} / {total}";
        PreviousMatch.IsEnabled = NextMatch.IsEnabled = !empty && total > 1;
    }

    private void MoveMatch(bool previous)
    {
        if (_surface is null) return;
        RefreshFindCount();
        if (!NextMatch.IsEnabled)
        {
            if (FindBox.IsFocused && _surface.SearchStatus.Total == 0) FindBox.SelectAll();
            return;
        }
        _surface.MoveSearch(previous);
        RefreshFindCount();
    }

    private void OnFindKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _surface is null) return;
        if (e.Key == Key.F && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
            BeginFind();
        else if (!FindBar.IsVisible) return;
        else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
            EndFind(true);
        else if (FindBar.IsKeyboardFocusWithin && (e.Key == Key.F3 || e.Key == Key.Enter && FindBox.IsFocused) &&
                 e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            MoveMatch(e.KeyModifiers == KeyModifiers.Shift);
        else return;
        e.Handled = true;
    }

    private async void OnCopyClicked(object? sender, RoutedEventArgs e)
    {
        if (_surface is { } surface)
            await surface.CopySelectionAsync();
    }

    private async void OnPasteClicked(object? sender, RoutedEventArgs e)
    {
        if (IsEffectivelyVisible && _surface is { } surface && DataContext is TerminalTabViewModel { CanPaste: true } model
            && ReferenceEquals(surface, model.Surface))
            await surface.PasteAsync();
    }

    private void OnSelectAllClicked(object? sender, RoutedEventArgs e)
    {
        _surface?.SelectAll();
        _copyItem.IsEnabled = _surface?.HasSelection == true;
    }

    private void OnClearClicked(object? sender, RoutedEventArgs e) => _surface?.ClearScreen();

    private void FocusTerminal()
    {
        if (!IsEffectivelyVisible) return;
        if (FindBar.IsVisible) FindBox.Focus(NavigationMethod.Tab);
        else _surface?.Focus();
    }

    public void FocusSession() => Dispatcher.UIThread.Post(FocusTerminal);

    private void ApplyPadding(TerminalTabViewModel vm) => TerminalFrame.Padding = new Avalonia.Thickness(vm.Padding.PaddingHorizontal, vm.Padding.PaddingTop, vm.Padding.PaddingHorizontal, vm.Padding.PaddingBottom);

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not TerminalTabViewModel model) return;
        if (string.IsNullOrEmpty(e.PropertyName))
        {
            if (_surface is { } surface)
            {
                surface.ApplyLabels(model.SurfaceLabels());
                RefreshContextLabels(model);
            }
            ApplyPadding(model);
            HostBackground(model.Appearance);
        }
        else switch (e.PropertyName)
        {
            case nameof(TerminalTabViewModel.CanPaste):
                _pasteItem.IsEnabled = model.CanPaste;
                break;
            case nameof(TerminalTabViewModel.Padding):
                ApplyPadding(model);
                break;
            case nameof(TerminalTabViewModel.Appearance):
                HostBackground(model.Appearance);
                break;
        }
    }

    /// <summary>Matches the area around the session rows to the palette the engine is drawing with.</summary>
    private void HostBackground(TerminalSettingsDto appearance)
    {
        try
        {
            var background = new SolidColorBrush(Color.Parse(appearance.BackgroundColor));
            TerminalFrame.Background = background;
            TerminalHost.Background = background;
        }
        catch { /* an unparsable colour is rejected before it reaches the workspace */ }
    }
}

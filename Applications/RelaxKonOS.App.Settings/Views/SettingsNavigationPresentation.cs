using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;

public sealed class SettingsNavigationPresentation
{
    private readonly ScrollViewer _scroll;
    private readonly Control _pageContent;
    private readonly Control _heading;
    private readonly Action _focusSearch;
    private readonly Action _closeDrawer;
    private readonly Func<string, string> _labels;

    public SettingsNavigationPresentation(ScrollViewer scroll, Control pageContent, Control heading, Action focusSearch,
        Action closeDrawer, Func<string, string> labels)
    {
        this._scroll = scroll;
        this._pageContent = pageContent;
        _heading = heading;
        this._focusSearch = focusSearch;
        this._closeDrawer = closeDrawer;
        this._labels = labels;
        _highlightTimer.Tick += (_, _) => ClearHighlight();
    }

    private ISettingsNavigationPresentation? _observedModel;
    private readonly Dictionary<string, Vector> _scrollOffsets = new();
    private int _navigationGeneration;
    private bool _wasSearching;
    private bool _leavingAppDetails;
    private SettingsSearchHighlight? _highlight;
    private readonly DispatcherTimer _highlightTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    public void Observe(ISettingsNavigationPresentation? model)
    {
        if (ReferenceEquals(model, _observedModel)) return;
        if (_observedModel is { } previous)
        {
            previous.PropertyChanging -= OnModelPropertyChanging;
            previous.PropertyChanged -= OnModelPropertyChanged;
            previous.SearchResultOpened -= OnSearchResultOpened;
            previous.NavigationContextReset -= ResetNavigationContext;
        }
        ResetNavigationContext();
        _observedModel = model;
        if (model is not null)
        {
            model.PropertyChanging += OnModelPropertyChanging;
            model.PropertyChanged += OnModelPropertyChanged;
            model.SearchResultOpened += OnSearchResultOpened;
            model.NavigationContextReset += ResetNavigationContext;
        }
    }

    private void OnModelPropertyChanging(object? sender, PropertyChangingEventArgs args)
    {
        if (args.PropertyName == nameof(ISettingsNavigationPresentation.SelectedPage))
            _leavingAppDetails = _observedModel is { HasSearch: false, SelectedPage.Route: "apps/detail" };
        if (_observedModel is not { HasSearch: false, SelectedPage: not null } model) return;
        if (args.PropertyName == nameof(ISettingsNavigationPresentation.SelectedPage)
            || args.PropertyName == nameof(ISettingsNavigationPresentation.SearchQuery) && !model.IsRestoringNavigation)
            _scrollOffsets[model.CurrentNavigationRoute] = _scroll.Offset;
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ISettingsNavigationPresentation.HasSearch) && _observedModel is { } model)
        {
            if (model.HasSearch == _wasSearching) return;
            _wasSearching = model.HasSearch;
            if (model.HasSearch)
            {
                ClearHighlight();
                var searchGeneration = ++_navigationGeneration;
                Dispatcher.UIThread.Post(() =>
                {
                    if (searchGeneration != _navigationGeneration || _observedModel?.HasSearch != true) return;
                    _focusSearch();
                }, DispatcherPriority.Loaded);
                return;
            }
            // Escape returns to the pre-search position. A result reveal supersedes this callback.
        }
        else if (args.PropertyName != nameof(ISettingsNavigationPresentation.SelectedPage)) return;
        ClearHighlight();
        var generation = ++_navigationGeneration;
        var route = _observedModel?.CurrentNavigationRoute;
        var returningToApps = _leavingAppDetails && route == "apps";
        _leavingAppDetails = false;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _navigationGeneration || route != _observedModel?.CurrentNavigationRoute) return;
            _scroll.Offset = route is not null && _scrollOffsets.TryGetValue(route, out var offset) ? offset : default;
            if (returningToApps && _observedModel?.HasSearch == false)
                _pageContent.GetVisualDescendants().OfType<AppsPageView>()
                    .FirstOrDefault(view => view.IsEffectivelyVisible)?.RestoreApplicationFocus();
        }, DispatcherPriority.Loaded);
    }

    private void OnSearchResultOpened(SettingsSearchEntry entry)
    {
        ClearHighlight();
        var generation = ++_navigationGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _navigationGeneration || _observedModel is not { } model || model.SelectedPage?.Route != entry.Route || model.HasSearch) return;
            if (entry.SettingId.StartsWith("page.", StringComparison.Ordinal))
            {
                _scroll.Offset = default;
                _heading.Focus();
                return;
            }
            var target = SettingsSearchTarget.Find(_pageContent, entry.SettingId);
            model.SearchLocationStatus = target is null
                ? _labels("settings.search.location_unavailable")
                : string.Format(_labels("settings.search.located"), entry.Title);
            if (target is null) return;
            _highlight = SettingsSearchTarget.HighlightAndFocus(target, entry.Title);
            _highlightTimer.Start();
        }, DispatcherPriority.Loaded);
    }

    private void ResetNavigationContext()
    {
        ++_navigationGeneration;
        _scrollOffsets.Clear();
        _wasSearching = false;
        _leavingAppDetails = false;
        ClearHighlight();
        _closeDrawer();
    }

    public void ClearHighlight()
    {
        _highlightTimer.Stop();
        _highlight?.Dispose();
        _highlight = null;
    }

}

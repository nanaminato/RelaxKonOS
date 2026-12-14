using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RelaxKonOS.Client.Apps.AppInstaller.ViewModels;

namespace RelaxKonOS.Client.Apps.AppInstaller.Views;

public partial class AppInstallerView : UserControl
{
    private AppInstallerViewModel? _model;
    private Avalonia.Vector? _catalogOffset;
    private bool _returnToCatalog;
    private bool _hadFocusBeforeBusy;
    private bool _focusReview;

    public AppInstallerView()
    {
        InitializeComponent();
        AttachSearch(OfficialSearch, OfficialList, ClearOfficialSearch);
        AttachSearch(OfflineSearch, OfflineList, ClearOfflineSearch);
        SizeChanged += (_, e) =>
        {
            OpenPackage.IsVisible = e.NewSize.Width < 600;
            WideSources.IsVisible = !OpenPackage.IsVisible;
            if (!OpenPackage.IsVisible) OpenPackage.Flyout?.Hide();
        };
        AttachedToVisualTree += (_, _) => Observe(DataContext as AppInstallerViewModel);
        DetachedFromVisualTree += (_, _) => Observe(null);
        DataContextChanged += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not null) Observe(DataContext as AppInstallerViewModel);
        };
    }

    private void AttachSearch(TextBox box, ListBox list, Button clear)
    {
        void Clear()
        {
            box.Focus(NavigationMethod.Directional);
            box.Clear();
        }

        clear.Click += (_, _) => Clear();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled || !box.IsEffectivelyVisible || !box.IsEffectivelyEnabled) return;
            if ((e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta) ||
                (e.Key == Key.Up && e.KeyModifiers == KeyModifiers.None && list.IsKeyboardFocusWithin && list.SelectedIndex == 0))
            {
                if (!box.Focus(NavigationMethod.Directional)) return;
                box.SelectAll();
                box.BringIntoView();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
                     (box.IsFocused || list.IsKeyboardFocusWithin || clear.IsFocused) && !string.IsNullOrEmpty(box.Text))
            {
                Clear();
                e.Handled = true;
            }
            else if (e.Key is Key.Down or Key.Enter && e.KeyModifiers == KeyModifiers.None && box.IsFocused &&
                     list.IsEffectivelyVisible && list.SelectedIndex >= 0)
            {
                list.ScrollIntoView(list.SelectedIndex);
                if (list.ContainerFromIndex(list.SelectedIndex)?.Focus(NavigationMethod.Directional) != true)
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (box.IsFocused && list.SelectedIndex >= 0)
                            list.ContainerFromIndex(list.SelectedIndex)?.Focus(NavigationMethod.Directional);
                    }, DispatcherPriority.Loaded);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    private void Observe(AppInstallerViewModel? model)
    {
        if (_model is not null)
        {
            _model.PropertyChanging -= PackageChanging;
            _model.PropertyChanged -= PackageChanged;
        }
        _model = model;
        _catalogOffset = null;
        _returnToCatalog = _focusReview = _hadFocusBeforeBusy = false;
        if (model is not null)
        {
            model.PropertyChanging += PackageChanging;
            model.PropertyChanged += PackageChanged;
        }
        Body.Offset = default;
    }

    private void PackageChanging(object? sender, PropertyChangingEventArgs args)
    {
        if (_model is null) return;
        if (args.PropertyName == nameof(AppInstallerViewModel.IsBusy))
        {
            _hadFocusBeforeBusy = !_model.IsBusy && IsKeyboardFocusWithin;
            return;
        }
        if (args.PropertyName != nameof(AppInstallerViewModel.CurrentPackage)) return;
        _focusReview = IsKeyboardFocusWithin || _hadFocusBeforeBusy;
        // A queue can pass through null synchronously between two reviews.
        if (!_model.HasPackage && _catalogOffset is null)
        {
            _catalogOffset = Body.Offset;
            _returnToCatalog = _focusReview;
        }
    }

    private void PackageChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(AppInstallerViewModel.CurrentPackage)) return;
        var candidate = _model?.CurrentPackage;
        Dispatcher.UIThread.Post(() =>
        {
            if (_model is null || sender != _model || !ReferenceEquals(candidate, _model.CurrentPackage)) return;
            var canFocus = IsKeyboardFocusWithin || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null;
            if (candidate is not null)
            {
                if (canFocus && (_focusReview || _returnToCatalog)) Review.Focus();
                Body.Offset = default;
                return;
            }

            Body.UpdateLayout();
            Body.Offset = _catalogOffset ?? default;
            _catalogOffset = null;
            if (!canFocus || !_returnToCatalog) return;
            _returnToCatalog = false;
            var list = _model.ShowOfflineCatalog ? OfflineList : OfficialList;
            if (!list.IsEffectivelyVisible || list.SelectedIndex < 0)
            {
                var search = _model.ShowOfflineCatalog ? OfflineSearch : OfficialSearch;
                if (search.IsEffectivelyVisible) search.Focus(NavigationMethod.Directional);
                return;
            }
            list.ScrollIntoView(list.SelectedIndex);
            list.UpdateLayout();
            if (list.ContainerFromIndex(list.SelectedIndex) is { } row && row.Focus(NavigationMethod.Directional))
                row.BringIntoView();
        }, DispatcherPriority.Loaded);
    }
}

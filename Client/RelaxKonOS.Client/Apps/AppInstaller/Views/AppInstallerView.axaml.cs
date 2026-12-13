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
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
                     (box.IsFocused || list.IsKeyboardFocusWithin || clear.IsFocused) && !string.IsNullOrEmpty(box.Text))
            {
                Clear();
                e.Handled = true;
            }
            else if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.None && box.IsFocused &&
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
        if (_model is not null) _model.PropertyChanged -= PackageChanged;
        _model = model;
        if (model is not null) model.PropertyChanged += PackageChanged;
        Body.Offset = default;
    }

    private void PackageChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(AppInstallerViewModel.CurrentPackage)) return;
        var candidate = _model?.CurrentPackage;
        Dispatcher.UIThread.Post(() =>
        {
            if (_model is null || !ReferenceEquals(candidate, _model.CurrentPackage)) return;
            if (candidate is not null && IsKeyboardFocusWithin) Review.Focus();
            Body.Offset = default;
        }, DispatcherPriority.Loaded);
    }
}

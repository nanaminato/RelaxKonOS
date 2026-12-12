using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using RelaxKonOS.Client.Apps.AppInstaller.ViewModels;

namespace RelaxKonOS.Client.Apps.AppInstaller.Views;

public partial class AppInstallerView : UserControl
{
    private AppInstallerViewModel? _model;

    public AppInstallerView()
    {
        InitializeComponent();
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

    private void Search_KeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (sender is not TextBox box) return;
        if (e.Key == Avalonia.Input.Key.Escape && !string.IsNullOrEmpty(box.Text))
        {
            box.Text = "";
            e.Handled = true;
        }
        else if (e.Key == Avalonia.Input.Key.Down)
        {
            var list = box == OfficialSearch ? OfficialList : OfflineList;
            if (!list.IsVisible || list.SelectedIndex < 0) return;
            list.ScrollIntoView(list.SelectedIndex);
            if (list.ContainerFromIndex(list.SelectedIndex)?.Focus() != true)
                Dispatcher.UIThread.Post(() =>
                {
                    if (box.IsFocused && list.SelectedIndex >= 0)
                        list.ContainerFromIndex(list.SelectedIndex)?.Focus();
                }, DispatcherPriority.Loaded);
            e.Handled = true;
        }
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

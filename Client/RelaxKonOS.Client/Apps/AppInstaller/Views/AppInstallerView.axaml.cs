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
        AttachedToVisualTree += (_, _) => Observe(DataContext as AppInstallerViewModel);
        DetachedFromVisualTree += (_, _) => Observe(null);
        DataContextChanged += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not null) Observe(DataContext as AppInstallerViewModel);
        };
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

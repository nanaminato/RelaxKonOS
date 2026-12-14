using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.Registry;

public partial class RegistryValueDialogView : UserControl
{
    public IRegistryAppearancePreferences? AppearancePreferences { get; init; }
    public RegistryValueDialogView()
    {
        InitializeComponent();
        AddRow.Click += (_, _) => ListInput.Focus();
        ValidationError.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty && !string.IsNullOrEmpty(ValidationError.Text))
                Avalonia.Threading.Dispatcher.UIThread.Post(() => ValidationError.BringIntoView(), Avalonia.Threading.DispatcherPriority.Loaded);
        };
    }
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (AppearancePreferences is null) return;
        AppearancePreferences.Changed += ApplyAppearance;
        ApplyAppearance(null, EventArgs.Empty);
    }
    private void ApplyAppearance(object? sender, EventArgs args)
    {
        if (AppearancePreferences is not { } preferences) return;
        Resources["RegistryScrollbarThickness"] = (double)preferences.Registry.ScrollbarThickness;
        Resources["RegistryTreeRowHeight"] = (double)preferences.Registry.TreeRowHeight;
        Resources["RegistryIconSize"] = (double)preferences.Registry.IconSize;
    }
    protected override void OnUnloaded(RoutedEventArgs e)
    {
        if (AppearancePreferences is not null) AppearancePreferences.Changed -= ApplyAppearance;
        base.OnUnloaded(e);
    }

    private void RemoveListItem_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: RegistryListItem item } ||
            DataContext is not RegistryValueDialogViewModel { CanEdit: true } vm) return;
        var index = vm.ListItems.IndexOf(item);
        if (index < 0) return;
        var next = index + 1 < vm.ListItems.Count ? index + 1 : index - 1;
        var target = next < 0 ? ListInput : ListRows.ContainerFromIndex(next)?
            .GetVisualDescendants().OfType<TextBox>().FirstOrDefault() ?? ListInput;
        vm.RemoveListItemCommand.Execute(item);
        target.Focus();
        target.BringIntoView();
    }

    private void PickColor_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string color } && DataContext is RegistryValueDialogViewModel vm)
            vm.PickColorCommand.Execute(color);
    }
}

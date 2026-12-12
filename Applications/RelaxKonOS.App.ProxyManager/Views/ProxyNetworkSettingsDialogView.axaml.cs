using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.ProxyManager.Views;

public partial class ProxyNetworkSettingsDialogView : UserControl
{
    private readonly ModalDialog<bool>? _dialog;
    private readonly ProxyManagerViewModel _model;
    private readonly ProxySettingsDto? _initial;
    private bool _saving;

    public ProxyNetworkSettingsDialogView(ProxyManagerViewModel model, ModalDialog<bool>? dialog, Func<Task<bool>> confirmDiscard)
    {
        _dialog = dialog;
        _model = model;
        _initial = model.CapturePendingSettings();
        InitializeComponent();
        DataContext = model;
        var fields = this.GetLogicalDescendants().OfType<Grid>().Where(grid => grid.Classes.Contains("adaptive-field")).ToArray();
        var compact = false;
        FormScroll.SizeChanged += (_, e) =>
        {
            var stack = e.NewSize.Width < 440;
            if (stack == compact) return;
            compact = stack;
            foreach (var grid in fields)
            {
                var value = grid.Children[1];
                if (value is ToggleSwitch) continue;
                grid.ColumnDefinitions = new ColumnDefinitions(stack ? "*" : "*,Auto");
                grid.RowDefinitions = new RowDefinitions(stack ? "Auto,Auto" : "Auto");
                grid.RowSpacing = 6;
                Grid.SetColumn(value, stack ? 0 : 1);
                Grid.SetRow(value, stack ? 1 : 0);
            }
        };
        if (dialog is not null)
        {
            dialog.CanCancelAsync = async () =>
            {
                if (_saving || model.IsBusy) return false;
                if (!HasChanges || model.Settings is null) return true;
                if (!await confirmDiscard() || _saving || model.IsBusy) return false;
                model.RestorePendingSettings(_initial);
                return true;
            };
        }
        AttachedToVisualTree += (_, _) =>
        {
            model.PropertyChanged += OnModelChanged;
            UpdateButtons();
        };
        DetachedFromVisualTree += (_, _) => model.PropertyChanged -= OnModelChanged;
        UpdateButtons();
    }

    private bool HasChanges => _model.Settings != _initial;

    private void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProxyManagerViewModel.Settings)) SaveError.IsVisible = false;
        if (e.PropertyName is nameof(ProxyManagerViewModel.Settings) or nameof(ProxyManagerViewModel.IsBusy)
            or nameof(ProxyManagerViewModel.HasManagePermission) or "") UpdateButtons();
    }

    private void UpdateButtons()
    {
        SaveButton.IsEnabled = !_saving && HasChanges && _model.Settings is not null && _model.SaveSettingsCommand.CanExecute(null);
        CancelButton.IsEnabled = !_saving && !_model.IsBusy;
    }

    private void Cancel_Click(object? sender, RoutedEventArgs eventArgs) => _dialog?.Cancel();

    private async void Save_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (_dialog is null || _saving || !HasChanges || !_model.SaveSettingsCommand.CanExecute(null)) return;
        _saving = true;
        SaveError.IsVisible = false;
        UpdateButtons();
        try
        {
            if (await _model.TrySaveSettingsAsync()) _dialog.Close(true);
            else SaveError.IsVisible = true;
        }
        finally
        {
            _saving = false;
            UpdateButtons();
        }
    }
}

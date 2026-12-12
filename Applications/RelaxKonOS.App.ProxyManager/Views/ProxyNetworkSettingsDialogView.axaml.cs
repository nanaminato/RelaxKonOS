using Avalonia.Controls;
using Avalonia.Interactivity;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.ProxyManager.Views;

public partial class ProxyNetworkSettingsDialogView : UserControl
{
    private readonly ModalDialog<bool>? _dialog;
    private readonly ProxyManagerViewModel _model;
    private bool _saving;

    public ProxyNetworkSettingsDialogView(ProxyManagerViewModel model, ModalDialog<bool>? dialog, Func<Task<bool>> confirmDiscard)
    {
        _dialog = dialog;
        _model = model;
        InitializeComponent();
        DataContext = model;
        ProxySettingsLayout.Attach(FormScroll);
        if (dialog is not null)
        {
            dialog.CanCancelAsync = async () =>
            {
                if (_saving || model.IsBusy) return false;
                if (!HasChanges || model.Settings is null) return true;
                if (!await confirmDiscard() || _saving || model.IsBusy) return false;
                model.DiscardNetworkChanges();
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

    private bool HasChanges => _model.HasNetworkChanges;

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
            if (await _model.SaveNetworkSettingsAsync()) _dialog.Close(true);
            else SaveError.IsVisible = true;
        }
        finally
        {
            _saving = false;
            UpdateButtons();
        }
    }
}

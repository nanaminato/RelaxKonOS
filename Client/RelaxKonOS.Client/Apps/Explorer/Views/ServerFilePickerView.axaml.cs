using Avalonia.Controls;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using System.ComponentModel;
using RelaxKonOS.Client.Apps.Explorer.Converters;
using RelaxKonOS.UI.FileBrowser;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Apps.Explorer.ViewModels;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.Client.Apps.Explorer.Views;

/// <summary>Host file selection UI. Its model owns selection, filtering and navigation policy.</summary>
public sealed partial class ServerFilePickerView : UserControl
{
    internal static ServerFilePickerView ForDialog(ExplorerViewModel picker, Task completion)
    {
        // Visual detachment can be temporary. Only the modal result ends this model's lifetime.
        _ = DisposeOnCloseAsync();
        return new ServerFilePickerView { DataContext = picker };

        async Task DisposeOnCloseAsync()
        {
            try { await completion; }
            finally { picker.Dispose(); }
        }
    }

    private readonly FileBrowserPresentation _presentation;
    private ExplorerViewModel? _model;
    private LocalizationService? _localization;

    private void LanguageChanged(object? sender, SystemLanguageChangedEventArgs args) => _model?.RefreshPickerLabels();

    public ServerFilePickerView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => ArrangePicker(e.NewSize.Width);
        Loaded += (_, _) =>
        {
            if (_model?.IsSaveFilePickerMode != true || (IsKeyboardFocusWithin && !PickerAddress.IsFocused)) return;
            if (!PickerName.Focus(NavigationMethod.Tab)) return;
            var name = PickerName.Text ?? string.Empty;
            var dot = name.LastIndexOf('.');
            PickerName.SelectionStart = 0;
            PickerName.SelectionEnd = dot > 0 ? dot : name.Length;
        };
        ClearPickerFilter.Click += (_, _) => ClearFilter();
        ResetPickerFilter.Click += (_, _) => ClearFilter();
        AddHandler(KeyDownEvent, PickerKeyDown, RoutingStrategies.Tunnel);
        _presentation = new FileBrowserPresentation(FileList, EntriesTable, () => _model is { IsBusy: false },
            entry => entry is FileSystemEntryDto { Type: FileSystemEntryType.Drive } drive
                ? EntrySizeToStringConverter.FormatDriveCapacity(drive) : null);
        _presentation.AttachFilterNavigation(PickerFilter);
        _presentation.Items.DoubleTapped += Entries_DoubleTapped;
        _presentation.Items.KeyDown += Entries_KeyDown;
        AttachedToVisualTree += (_, _) =>
        {
            _localization = App.Services?.GetService(typeof(LocalizationService)) as LocalizationService;
            if (_localization is not null) _localization.LanguageChanged += LanguageChanged;
            AttachModel(DataContext as ExplorerViewModel);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (_localization is not null) _localization.LanguageChanged -= LanguageChanged;
            _localization = null;
            AttachModel(null);
        };
        DataContextChanged += (_, _) =>
        {
            if (this.IsAttachedToVisualTree()) AttachModel(DataContext as ExplorerViewModel);
        };
    }

    private void ArrangePicker(double width)
    {
        var compact = width < 520;
        if (compact && PickerFolders.IsKeyboardFocusWithin) PickerAddress.Focus();
        PickerFolders.IsVisible = !compact;
        Grid.SetRow(PickerType, compact ? 2 : 0);
        Grid.SetColumn(PickerType, compact ? 0 : 2);
        Grid.SetColumnSpan(PickerType, compact ? 2 : 1);
        PickerType.Width = compact ? double.NaN : 180;
        PickerType.Margin = compact ? new Avalonia.Thickness(0, 6, 0, 0) : default;

        var available = width - (compact ? 24 : 192);
        EntriesTable.Columns[1].IsVisible = available >= 470;
        EntriesTable.Columns[2].IsVisible = available >= 580;
        EntriesTable.Columns[3].IsVisible = available >= 360;
    }

    private void ClearFilter()
    {
        PickerFilter.Clear();
        PickerFilter.Focus();
    }

    private void PickerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None &&
            ((e.Key == Key.Enter && (PickerName.IsFocused || PickerAddress.IsFocused || FileList.IsKeyboardFocusWithin)) ||
             (e.Key == Key.Escape && (PickerAddress.IsFocused || PickerFilter.IsFocused))))
        {
            e.Handled = true;
            return;
        }
        if (PickerName.IsFocused && e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && _model is { } model)
        {
            if (!model.IsBusy && model.HasPendingPickerAddress)
            {
                PickerAddress.Focus(NavigationMethod.Directional);
                PickerAddress.SelectAll();
            }
            else if (model.ConfirmPickerCommand.CanExecute(null)) model.ConfirmPickerCommand.Execute(null);
            e.Handled = true;
        }
        else if ((e.KeyModifiers == KeyModifiers.Control && e.Key is Key.F or Key.L) ||
                 (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.D))
        {
            var target = e.Key == Key.F ? PickerFilter : PickerAddress;
            if (!target.Focus(NavigationMethod.Directional)) return;
            target.SelectAll();
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Escape &&
                 (PickerFilter.IsFocused || ClearPickerFilter.IsFocused || FileList.IsKeyboardFocusWithin) &&
                 !string.IsNullOrEmpty(PickerFilter.Text))
        {
            ClearFilter();
            e.Handled = true;
        }
        else if (_model is { IsBusy: false } browser &&
                 e.Source is Control source && !source.GetSelfAndVisualAncestors().OfType<TextBox>().Any())
        {
            System.Windows.Input.ICommand? command = (e.KeyModifiers, e.Key) switch
            {
                (KeyModifiers.None, Key.Back) when FileList.IsKeyboardFocusWithin => browser.GoBackCommand,
                (KeyModifiers.Alt, Key.Left) => browser.GoBackCommand,
                (KeyModifiers.Alt, Key.Right) => browser.GoForwardCommand,
                (KeyModifiers.Alt, Key.Up) => browser.GoUpCommand,
                (KeyModifiers.None, Key.F5) => browser.RefreshCommand,
                _ => null,
            };
            if (command?.CanExecute(null) != true) return;
            e.Handled = true;
            command.Execute(null);
        }
    }

    private void AttachModel(ExplorerViewModel? model)
    {
        if (ReferenceEquals(_model, model)) return;
        if (_model is not null)
        {
            _model.ConfirmPickerCommand.Cancel();
            _model.PropertyChanged -= ModelChanged;
            _model.RevealViewportAnchor = null;
        }
        _model = model;
        if (model is null) return;
        model.PropertyChanged += ModelChanged;
        model.RevealViewportAnchor = _presentation.RevealViewportAnchor;
        model.RefreshPickerLabels();
        _presentation.SetMode(model.ViewMode);
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ExplorerViewModel.ViewMode) && _model is { } model)
            _presentation.SetMode(model.ViewMode);
    }

    private async void Go_Click(object? sender, RoutedEventArgs e)
    {
        if (_model is not { IsBusy: false, HasPendingPickerAddress: true } model) return;
        PickerAddress.Focus();
        await NavigateAddressAsync(model);
    }

    private async Task NavigateAddressAsync(ExplorerViewModel model)
    {
        await model.AddressbarGoAsync(PickerAddress.Text);
        if (ReferenceEquals(model, DataContext) && PickerAddress.IsFocused)
            PickerAddress.SelectAll();
    }

    private async void Address_KeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not ExplorerViewModel model || sender is not TextBox) return;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (model.IsBusy) return;
            await NavigateAddressAsync(model);
        }
        else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            model.CancelAddressEdit();
            e.Handled = true;
        }
    }

    private void Entries_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is ExplorerViewModel model && sender is DataGrid grid)
            model.UpdatePickerSelection(grid.SelectedItems?.Cast<object>() ?? []);
    }

    private void Entries_DoubleTapped(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ExplorerViewModel { IsBusy: false } model && e.Source is Control origin
            && origin.GetSelfAndVisualAncestors().OfType<Control>()
                .FirstOrDefault(control => control is DataGridRow or ListBoxItem)?.DataContext is FileSystemEntryDto entry)
            _ = model.InvokeEntryAsync(entry);
    }

    private void Entries_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is ExplorerViewModel { IsBusy: false, SelectedEntry: { } entry } model)
        {
            _ = model.InvokeEntryAsync(entry);
            e.Handled = true;
        }
    }
}

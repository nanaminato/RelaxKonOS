using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.FileServices.Views;

public partial class FileServicesShareDialogView : UserControl
{
    private readonly FileServicesViewModel _viewModel;
    private readonly ModalDialog<bool> _dialog;
    private readonly bool _editing;
    public FileServicesShareDialogView(FileServicesViewModel viewModel, ModalDialog<bool> dialog, bool editing, Action<ModalDialog<bool>, Func<bool>, Func<bool>> attachDraftGuard)
    {
        _viewModel = viewModel;
        _dialog = dialog;
        _editing = editing;
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) =>
        {
            if (_viewModel.CanChangeShareLocation) NameBox.Focus();
            else if (_viewModel.SharePermissions.FirstOrDefault() is { } first) FocusPrincipal(first);
            else AddPermission.Focus();
        };
        var initial = (viewModel.ShareName, viewModel.SharePath, viewModel.ShareDescription,
            viewModel.ShareReadOnly, viewModel.ShareEnabled, viewModel.ShareGuestAllowed);
        var permissions = viewModel.SharePermissions.Select(permission => (permission.Principal, permission.SelectedAccess.Value)).ToArray();
        attachDraftGuard(dialog, () => !viewModel.CanCloseShareDraft,
            () => initial != (viewModel.ShareName, viewModel.SharePath, viewModel.ShareDescription,
                viewModel.ShareReadOnly, viewModel.ShareEnabled, viewModel.ShareGuestAllowed)
                || !permissions.SequenceEqual(viewModel.SharePermissions.Select(permission => (permission.Principal, permission.SelectedAccess.Value))));
    }
    private void Cancel_Click(object? sender, RoutedEventArgs e) => _dialog.Cancel();
    private async void BrowsePath_Click(object? sender, RoutedEventArgs e) => await _viewModel.PickSharePathAsync();
    private void PermissionRow_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (sender is not Grid row) return;
        var stack = e.NewSize.Width < 470;
        Grid.SetColumnSpan(row.Children[0], stack ? 2 : 1);
        Grid.SetRow(row.Children[1], stack ? 1 : 0);
        Grid.SetColumn(row.Children[1], stack ? 0 : 1);
        Grid.SetColumnSpan(row.Children[1], stack ? 2 : 1);
        row.RowSpacing = stack ? 6 : 0;
    }

    private void FocusPrincipal(FileSharePermissionEditor permission)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var input = Permissions.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(box => box.Name == "PrincipalBox" && box.DataContext == permission);
            input?.Focus();
            input?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void AddPermission_Click(object? sender, RoutedEventArgs e)
    {
        _viewModel.AddSharePermission();
        FocusPrincipal(_viewModel.SharePermissions[^1]);
    }
    private void RemovePermission_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: FileSharePermissionEditor permission }) return;
        var rows = _viewModel.SharePermissions;
        var index = rows.IndexOf(permission);
        if (index < 0) return;
        rows.RemoveAt(index);
        if (rows.Count == 0) AddPermission.Focus();
        else FocusPrincipal(rows[Math.Min(index, rows.Count - 1)]);
    }
    private async void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (await _viewModel.SaveShareAsync(_editing)) _dialog.Close(true);
        else if (string.IsNullOrWhiteSpace(_viewModel.ShareName)) NameBox.Focus();
        else if (string.IsNullOrWhiteSpace(_viewModel.SharePath)) PathBox.Focus();
        else if (_viewModel.SharePermissions.FirstOrDefault(item => !item.HasValidPrincipal) is { } permission)
            FocusPrincipal(permission);
    }
}

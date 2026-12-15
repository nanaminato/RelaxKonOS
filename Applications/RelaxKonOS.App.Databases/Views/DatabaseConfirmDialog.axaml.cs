using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.Databases.Views;

public partial class DatabaseConfirmDialog : UserControl
{
    private Action<bool>? _complete;

    public DatabaseConfirmDialog(ISystemLanguage language, string messageKey, string? detail, Action<bool> complete, string? target = null)
    {
        _complete = complete;
        InitializeComponent();
        Loaded += (_, _) => CancelButton.Focus(NavigationMethod.Tab);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Escape: Complete(false); break;
                case Key.PageDown: MessageScroll.PageDown(); break;
                case Key.PageUp: MessageScroll.PageUp(); break;
                case Key.Home: MessageScroll.ScrollToHome(); break;
                case Key.End: MessageScroll.ScrollToEnd(); break;
                default: return;
            }
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        var backup = messageKey == "database.backup_delete_confirm";
        var migration = messageKey == "database.migration_confirm";
        var deletion = backup || messageKey == "database.delete_instance_confirm";
        var targeted = migration || deletion;
        ConfirmButton.Classes.Set("primary", !deletion);
        ConfirmButton.Classes.Set("danger", deletion);
        var missing = targeted && string.IsNullOrWhiteSpace(detail) ? "database.missing_target"
            : migration && string.IsNullOrWhiteSpace(target) ? "database.missing_version"
            : backup && string.IsNullOrWhiteSpace(target) ? "database.missing_backup" : null;
        ConfirmButton.IsEnabled = missing is null;
        Targets.IsVisible = targeted && ConfirmButton.IsEnabled;
        InstanceValue.Text = detail;
        TargetLabel.IsVisible = TargetValue.IsVisible = migration || backup;
        TargetValue.Text = target;
        DatabaseDialogLanguage.Bind(this, language, text =>
        {
            InstanceLabel.Text = text("database.instance");
            TargetLabel.Text = text(backup ? "database.backup_id" : "database.target_version");
            Message.Text = missing != null ? text(missing)
                : targeted || string.IsNullOrWhiteSpace(detail) ? text(messageKey)
                : text(messageKey) + "\n\n" + detail;
            CancelButton.Content = text("database.dialog_cancel");
            ConfirmButton.Content = text(messageKey switch
            {
                "database.delete_instance_confirm" or "database.backup_delete_confirm" => "database.dialog_delete",
                "database.migration_confirm" => "database.dialog_migrate",
                "database.confirm.Start" => "database.start",
                "database.confirm.Stop" => "database.stop",
                "database.confirm.Verify" => "database.verify",
                "database.confirm.Initialize" => "database.initialize",
                _ => "database.dialog_confirm"
            });
        });
    }

    private void Accept(object? sender, RoutedEventArgs args)
    {
        if (ConfirmButton.IsEnabled) Complete(true);
    }

    private void Cancel(object? sender, RoutedEventArgs args) => Complete(false);

    private void Complete(bool accepted)
    {
        var complete = _complete;
        _complete = null;
        complete?.Invoke(accepted);
    }
}

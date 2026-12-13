using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.Databases.Views;

public partial class DatabaseConfirmDialog : UserControl
{
    private Action<bool>? _complete;

    public DatabaseConfirmDialog(ISystemLanguage language, string messageKey, string? detail, Action<bool> complete)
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
        var needsTarget = messageKey is "database.delete_instance_confirm" or "database.migration_confirm";
        ConfirmButton.IsEnabled = !(needsTarget || messageKey == "database.backup_delete_confirm")
            || !string.IsNullOrWhiteSpace(detail);
        DatabaseDialogLanguage.Bind(this, language, text =>
        {
            Message.Text = !ConfirmButton.IsEnabled ? text("database.missing_target")
                : needsTarget ? string.Format(text(messageKey), detail)
                : text(messageKey) + (string.IsNullOrWhiteSpace(detail) ? "" : "\n\n" + detail);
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

using RelaxKonOS.AppSDK;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.Client.Apps.FileServices.Views;

internal partial class HostAdministratorCredentialsDialogView : UserControl
{
    private readonly ModalDialog<HostAdministratorCredentials?> _dialog;

    public HostAdministratorCredentialsDialogView(ModalDialog<HostAdministratorCredentials?> dialog, string? message,
        string? errorMessage, string defaultAdministrator)
    {
        _dialog = dialog;
        InitializeComponent();
        MessageText.Text = message;
        MessageText.IsVisible = !string.IsNullOrEmpty(message);
        ErrorText.Text = errorMessage;
        ErrorText.IsVisible = !string.IsNullOrEmpty(errorMessage);
        AccountBox.Text = defaultAdministrator;
        AccountBox.TextChanging += (_, _) => UpdateAction();
        PasswordBox.TextChanging += (_, _) => UpdateAction();
        UpdateAction();
        Loaded += (_, _) => (string.IsNullOrWhiteSpace(AccountBox.Text) ? AccountBox : PasswordBox).Focus();
        DetachedFromVisualTree += (_, _) => PasswordBox.Text = null;
        AccountBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (!string.IsNullOrWhiteSpace(AccountBox.Text)) PasswordBox.Focus();
        };
        PasswordBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Submit();
        };
    }

    private void UpdateAction() => Confirm.IsEnabled = !string.IsNullOrWhiteSpace(AccountBox.Text)
        && !string.IsNullOrEmpty(PasswordBox.Text);

    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        PasswordBox.Text = null;
        _dialog.Cancel();
    }

    private void Confirm_Click(object? sender, RoutedEventArgs e) => Submit();

    private void Submit()
    {
        var account = AccountBox.Text?.Trim();
        if (string.IsNullOrEmpty(account) || PasswordBox.Text is not { Length: > 0 } password) return;
        PasswordBox.Text = null;
        _dialog.Close(new HostAdministratorCredentials(account, password));
    }
}

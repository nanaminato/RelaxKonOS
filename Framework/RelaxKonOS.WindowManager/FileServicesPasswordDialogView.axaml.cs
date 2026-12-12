using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RelaxKonOS.WindowManager;

public partial class FileServicesPasswordDialogView : UserControl
{
    private readonly ModalDialog<string?> _dialog;
    public FileServicesPasswordDialogView(ModalDialog<string?> dialog, Func<string, string> localize,
        string fieldLabel, string? message, string? errorMessage = null, Func<string, bool>? validate = null)
    {
        _dialog = dialog;
        InitializeComponent();
        AutomationProperties.SetName(PasswordBox, fieldLabel);
        ConfirmButton.IsEnabled = false;
        PasswordBox.TextChanging += (_, _) => ConfirmButton.IsEnabled =
            PasswordBox.Text is { Length: > 0 } value && (validate?.Invoke(value) ?? true);
        PasswordBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Submit();
        };
        Loaded += (_, _) => PasswordBox.Focus();
        DetachedFromVisualTree += (_, _) => PasswordBox.Text = null;
        CancelButton.Content = localize("common.cancel");
        ConfirmButton.Content = localize("file_services.confirm");
        MessageText.Text = message;
        MessageText.IsVisible = !string.IsNullOrEmpty(message);
        ErrorText.Text = errorMessage;
        ErrorText.IsVisible = !string.IsNullOrEmpty(errorMessage);
        Instructions.IsVisible = MessageText.IsVisible || ErrorText.IsVisible;
    }
    private void Cancel_Click(object? sender, RoutedEventArgs e) { PasswordBox.Text = null; _dialog.Cancel(); }
    private void Confirm_Click(object? sender, RoutedEventArgs e) => Submit();

    private void Submit()
    {
        if (!ConfirmButton.IsEnabled) return;
        var password = PasswordBox.Text;
        PasswordBox.Text = null;
        _dialog.Close(password);
    }
}

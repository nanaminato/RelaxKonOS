using Avalonia.Controls;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.FileServices.Views;

public partial class FileServicesConfirmationView : UserControl
{
    public static FileServicesConfirmationView ApplyPatch(string summary, ModalDialog<bool> dialog, Func<string, string> label) =>
        new(summary, dialog, label("file_services.patch_confirm"), label("file_services.patch_submit"), label("common.cancel"));

    public static FileServicesConfirmationView RemoveShare(string name, ModalDialog<bool> dialog, Func<string, string> label) =>
        new(name, dialog, label("file_services.delete_confirm"), label("file_services.delete"), label("common.cancel"));

    public static FileServicesConfirmationView ShareOutsideRoot(string path, ModalDialog<bool> dialog, Func<string, string> label) =>
        new(path, dialog, label("file_services.path_warning_message"), label("file_services.path_warning_continue"), label("common.cancel"));

    private FileServicesConfirmationView(string target, ModalDialog<bool> dialog, string message, string action, string cancel)
    {
        InitializeComponent();
        Target.Text = target;
        Message.Text = message;
        Confirm.Content = action;
        Cancel.Content = cancel;
        Confirm.Click += (_, _) => dialog.Close(true);
        Cancel.Click += (_, _) => dialog.Cancel();
        Loaded += (_, _) => Cancel.Focus();
    }
}

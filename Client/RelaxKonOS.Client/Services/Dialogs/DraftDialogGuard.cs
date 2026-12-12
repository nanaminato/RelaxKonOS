using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.Client.Services.Dialogs;

/// <summary>Uses the same cancellation policy for buttons and managed window gestures.</summary>
public static class DraftDialogGuard
{
    internal static readonly RelaxKonOS.Core.Primitives.Size PromptSize = new(420, 206);

    internal static string Message(ManagedWindow? window) =>
        string.IsNullOrWhiteSpace(window?.Title) ? LocalizedText.Get("common.discard_message")
            : LocalizedText.Format("common.discard_target", window.Title);

    public static void Attach<TResult>(ModalDialog<TResult> dialog, Func<bool> isBusy, Func<bool> hasChanges)
    {
        dialog.CanCancelAsync = () => CanCancelAsync(dialog, isBusy, hasChanges);
    }

    internal static async Task<bool> CanCancelAsync<TResult>(ModalDialog<TResult> dialog, Func<bool> isBusy,
        Func<bool> hasChanges, Action? discardDraft = null)
    {
        if (isBusy()) return false;
        if (!hasChanges()) return true;
        var discard = await dialog.ShowDialogAsync<bool>(LocalizedText.Get("common.discard_title"), confirmation =>
            new ConfirmDialogView
            {
                DataContext = new ConfirmDialogViewModel(Message(dialog.Window),
                    result => confirmation.Close(result), LocalizedText.Get("common.discard"))
            }, PromptSize);
        if (!discard || isBusy()) return false;
        discardDraft?.Invoke();
        return true;
    }
}

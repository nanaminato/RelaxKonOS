using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using RelaxKonOS.Client.Services;

internal static class ExplorerDialogChecks
{
    public static void Run(ShellSettings settings)
    {
        var original = settings.Language;
        var host = new Window { Width = 320, Height = 180 };
        try
        {
            host.Show();
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                settings.Language = culture;
                CheckConfirmation(host);
            }
            Console.WriteLine("PASS: Explorer shared dialogs in three languages.");
        }
        finally
        {
            host.Close();
            settings.Language = original;
        }
    }

    private static void CheckConfirmation(Window host)
    {
        bool? decision = null;
        var view = new ConfirmDialogView { DataContext = new ConfirmDialogViewModel(new string('x', 2000), value => decision = value) };
        host.Content = view;
        Dispatcher.UIThread.RunJobs();
        var cancel = view.FindControl<Button>("Cancel")!;
        var confirm = view.FindControl<Button>("Confirm")!;
        var scroll = view.FindControl<ScrollViewer>("MessageScroll")!;
        Check(scroll.Extent.Height > scroll.Viewport.Height && Fits(cancel, view) && Fits(confirm, view),
            "The message scrolls independently of the action buttons.");
        Check(cancel.IsFocused, "Confirmation starts on the safe action.");
        PressEnter(host);
        Check(decision == false, "Enter cannot accidentally confirm a destructive operation.");
        confirm.Focus();
        PressEnter(host);
        Check(decision == true, "Explicit confirmation succeeds.");
        view = new ConfirmDialogView { DataContext = new ConfirmDialogViewModel("Done", _ => { }, showCancel: false) };
        host.Content = view;
        Dispatcher.UIThread.RunJobs();
        Check(!view.FindControl<Button>("Cancel")!.IsVisible && view.FindControl<Button>("Confirm")!.IsFocused,
            "Informational messages have one dismissal action.");
    }

    private static void PressEnter(Window host)
    {
        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static bool Fits(Control action, Control view) =>
        action.TranslatePoint(default, view) is { } p && p.X >= 0 && p.Y >= 0 &&
        action.Bounds.Width > 0 && p.X + action.Bounds.Width <= view.Bounds.Width + 1 &&
        p.Y + action.Bounds.Height <= view.Bounds.Height + 1;

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}

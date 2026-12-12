using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using RelaxKonOS.Client.Views.Login;

internal static class LoginReviewChecks
{
    internal static void Run()
    {
        var owner = new Window { Width = 600, Height = 480 };
        owner.Show();
        try
        {
            var tls = new string('A', 64);
            var ssh = "SHA256:" + new string('B', 43);
            foreach (var mode in new[] { "escape", "close", "confirm", "empty" })
            {
                var changed = mode == "escape";
                var dialog = new SshHostKeyDialog("Verify", "example.test:22 · ssh-ed25519" + new string('x', 240),
                    "Current", mode == "empty" ? "" : changed ? ssh : tls, "Previous", changed ? tls : "",
                    "2026-12-01", "Replace key and connect", "Cancel")
                { Width = 320, MaxHeight = 360 };
                var result = dialog.ShowDialog<bool>(owner);
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();
                var cancel = dialog.FindControl<Button>("CancelButton")!;
                var confirm = dialog.FindControl<Button>("ConfirmButton")!;
                var scroll = dialog.FindControl<ScrollViewer>("ReviewScroll")!;
                Check(cancel.IsFocused && confirm.IsEnabled == (mode != "empty"), "Cancel receives focus and blank keys cannot be accepted.");
                Check(dialog.FindControl<Border>("PinnedPanel")!.IsVisible == changed, "Only changes show the prior key.");
                Check((!changed || scroll.Extent.Height > scroll.Viewport.Height) && confirm.Bounds.Width <= 288 && confirm.Bounds.Height >= 36, "Review scrolls independently of the actions.");
                if (changed)
                {
                    Check(dialog.FindControl<SelectableTextBlock>("FingerprintText")!.Text == ssh, "SSH fingerprint is intact.");
                    var old = dialog.FindControl<SelectableTextBlock>("PinnedFingerprintText")!.Text!;
                    Check(string.Concat(old.Where(char.IsAsciiHexDigit)) == tls, "Grouped TLS fingerprint retains all digits.");
                    dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                }
                else if (mode == "close") dialog.Close();
                else
                {
                    if (mode == "confirm") confirm.Focus();
                    dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                }
                Dispatcher.UIThread.RunJobs();
                Check(result.IsCompletedSuccessfully && result.Result == (mode == "confirm"), mode + " returns the expected trust decision.");
            }
        }
        finally { owner.Close(); }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }
}

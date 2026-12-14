using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.App.EventAlerts;
using RelaxKonOS.AppSDK;

internal static class AlertListChecks
{
    public static void Run(Window host, string output)
    {
        var view = new AlertListView();
        var entries = new ServerAlert[]
        {
            new("Critical", "deployment.operation_failed", "deployment.build_failed", "Open", 4),
            new("Warning", "certificate.expiring_soon", "certificate." + new string('m', 70), "Acknowledged", 1),
            new("Error", "custom.provider", "custom.code", "Resolved", 2),
        };
        var result = new ServerAlertsResult(AppCapabilityResult.Succeeded, new ServerAlertsSnapshot(1, 1, 1, entries));
        host.Content = view;
        host.Height = 520;
        void Pump()
        {
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        foreach (var locale in new[] { "zh-CN", "en-US", "ja-JP" })
        {
            host.Width = 320;
            var strings = EventAlertCenterApp.ReadStrings(locale);
            view.Display(result, strings);
            Pump();
            var codes = view.Rows.GetVisualDescendants().OfType<SelectableTextBlock>().ToArray();
            if (codes.Length != 3 || codes[1].TextLayout.TextLines.Count < 2 || view.Filter.Bounds.Width < 120)
                throw new Exception($"Alert code or search clipped in {locale}.");
            using var image = host.CaptureRenderedFrame() ?? throw new Exception("No alert frame.");
            image.Save(Path.Combine(output, $"alerts-{locale}.png"));
            view.Filter.Focus();
            view.Filter.Text = strings["alert.critical"];
            Pump();
            if (view.Rows.ItemCount != 1) throw new Exception("Localized severity filter failed.");
            if (view.Clear.Content is not Avalonia.Controls.Shapes.Path { Data: not null, Stroke: not null } ||
                view.Filter.Bounds.Width < 120 || !view.Clear.Focus())
                throw new Exception($"Alert filter action clipped in {locale}.");
            host.KeyPress(Key.F, RawInputModifiers.Meta, PhysicalKey.F, null);
            host.KeyRelease(Key.F, RawInputModifiers.Meta, PhysicalKey.F, null);
            Pump();
            if (!view.Filter.IsFocused || view.Filter.SelectedText != strings["alert.critical"])
                throw new Exception("Command+F must select the current alert filter.");
            host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            host.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Pump();
            if (!view.Rows.IsKeyboardFocusWithin || view.Rows.SelectedItem != entries[0]) throw new Exception("Down must focus the result.");
            host.Width = 950;
            view.Display(result, strings);
            Pump();
            if (view.Rows.SelectedItem != entries[0]) throw new Exception("Refresh lost selection.");
            view.Filter.Text = "absent";
            Pump();
            if (view.Status.Text != strings["no_match"] || !view.Clear.IsEffectivelyVisible) throw new Exception("Missing filter recovery.");
            view.Filter.Focus();
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump();
            if (!view.Filter.IsFocused || view.Rows.ItemCount != 3) throw new Exception("Escape must clear the query.");
            view.SetBusy(true);
            if (view.Status.Text != strings["loading"]) throw new Exception("Missing loading feedback.");
            view.SetBusy(false);
            view.Display(new ServerAlertsResult(AppCapabilityResult.Succeeded, new ServerAlertsSnapshot(0, 0, 0, [])), strings);
            if (view.Status.Text != strings["empty"] || view.Filter.IsVisible) throw new Exception("Incorrect empty state.");
            view.Display(new ServerAlertsResult(AppCapabilityResult.Unavailable), strings);
            if (view.Status.Text != strings["unavailable"]) throw new Exception("Missing service failure.");
            view.Display(result, strings);
            view.Filter.Text = "custom";
            Pump();
            view.Display(new ServerAlertsResult(AppCapabilityResult.PermissionDenied, result.Snapshot), strings);
            Pump();
            if (!string.IsNullOrEmpty(view.Filter.Text) || view.Rows.ItemCount != 0 || view.Status.Text != strings["denied"] || !Equals(view.RefreshButton.Content, strings["grant"]))
                throw new Exception("Permission loss must remove stale alerts.");
            Console.WriteLine($"PASS: {locale} alert list reflow, filtering, keyboard and permission loss.");
        }
    }
}

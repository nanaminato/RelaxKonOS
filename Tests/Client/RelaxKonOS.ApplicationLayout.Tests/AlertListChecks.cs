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
        var refreshes = 0;
        view.RefreshButton.Click += (_, _) => refreshes++;
        void Refresh()
        {
            host.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            host.KeyRelease(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            Pump();
        }
        var last = new DateTimeOffset(2026, 12, 1, 2, 3, 4, TimeSpan.FromHours(8));
        var entries = new ServerAlert[]
        {
            new(Guid.NewGuid(), "Critical", "deployment.operation_failed", "deployment.build_failed", "Open", 4, last),
            new(Guid.NewGuid(), "Warning", "certificate.expiring_soon", "certificate." + new string('m', 70), "Acknowledged", 1, last),
            new(Guid.NewGuid(), "Error", "custom.provider", "custom.code", "Resolved", 2, last),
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
            var timeout = new ServerAlert(Guid.NewGuid(), "Error", "docker.api_timeout", "docker.api_timeout", "Open", 1, last);
            var inventory = new ServerAlert(Guid.NewGuid(), "Error", "docker.inventory_timeout", "docker.inventory_timeout", "Open", 1, last);
            var version = new ServerAlert(Guid.NewGuid(), "Error", "docker.version_timeout", "docker.version_timeout", "Open", 1, last);
            var ping = new ServerAlert(Guid.NewGuid(), "Error", "docker.ping_timeout", "docker.ping_timeout", "Open", 1, last);
            var resources = new[] { "docker.container_list_timeout", "docker.image_list_timeout", "docker.network_list_timeout", "docker.volume_list_timeout",
                "docker.container_inspect_timeout", "docker.container_stats_timeout", "docker.container_logs_timeout", "docker.image_inspect_timeout", "docker.target_network_inspect_timeout", "docker.volume_inspect_timeout" };
            var network = new ServerAlert(Guid.NewGuid(), "Error", "docker.network_inspect_timeout", "docker.network_inspect_timeout", "Open", 1, last);
            var stopped = new ServerAlert(Guid.NewGuid(), "Error", "docker.engine_unavailable", "docker.engine_unavailable", "Open", 1, last);
            view.Display(new ServerAlertsResult(AppCapabilityResult.Succeeded,
                new ServerAlertsSnapshot(12, 0, 0, [timeout, inventory, network, version, ping, stopped,
                    .. resources.Select(type => new ServerAlert(Guid.NewGuid(), "Error", type, type, "Open", 1, last))])), strings);
            foreach (var type in resources)
            {
                var label = strings["alert." + type];
                view.Filter.Text = label;
                Pump();
                if (view.Rows.ItemCount != 1 || !view.Rows.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == label))
                    throw new Exception($"Missing {type} label in {locale}.");
            }
            var versionLabel = strings["alert.docker.version_timeout"];
            view.Filter.Text = versionLabel;
            Pump();
            if (view.Rows.ItemCount != 1 || !view.Rows.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == versionLabel))
                throw new Exception($"Docker version timeout was not distinct in {locale}.");
            var pingLabel = strings["alert.docker.ping_timeout"];
            view.Filter.Text = pingLabel;
            Pump();
            if (view.Rows.ItemCount != 1 || !view.Rows.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == pingLabel))
                throw new Exception($"Docker ping timeout was not distinct in {locale}.");
            var networkLabel = strings["alert.docker.network_inspect_timeout"];
            view.Filter.Text = networkLabel;
            Pump();
            if (view.Rows.ItemCount != 1 || !view.Rows.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == networkLabel))
                throw new Exception($"Docker network inspection timeout was not distinct in {locale}.");
            var inventoryLabel = strings["alert.docker.inventory_timeout"];
            view.Filter.Text = inventoryLabel;
            Pump();
            if (view.Rows.ItemCount != 1 || !view.Rows.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == inventoryLabel))
                throw new Exception($"Docker inventory timeout was not distinct in {locale}.");
            var apiLabel = strings["alert.docker.api_timeout"];
            view.Filter.Text = apiLabel;
            Pump();
            if (view.Rows.ItemCount != 1 || !view.Rows.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == apiLabel))
                throw new Exception($"Docker API timeout was not distinct from a service outage in {locale}.");
            view.Filter.Text = "";
            view.Display(result, strings);
            Pump();
            var codes = view.Rows.GetVisualDescendants().OfType<SelectableTextBlock>().ToArray();
            if (codes.Length != 3 || codes[1].TextLayout.TextLines.Count < 2 || view.Filter.Bounds.Width < 120)
                throw new Exception($"Alert code or search clipped in {locale}.");
            using var image = host.CaptureRenderedFrame() ?? throw new Exception("No alert frame.");
            image.Save(Path.Combine(output, $"alerts-{locale}.png"));
            view.Filter.Focus();
            void Navigate(Key key, PhysicalKey physical)
            {
                host.KeyPress(key, RawInputModifiers.None, physical, null);
                host.KeyRelease(key, RawInputModifiers.None, physical, null);
                Pump();
            }
            Navigate(Key.Up, PhysicalKey.ArrowUp);
            if (view.Rows.SelectedItem != entries[^1] || !view.Rows.IsKeyboardFocusWithin)
                throw new Exception("Up must reach the last alert.");
            host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Navigate(Key.Down, PhysicalKey.ArrowDown);
            if (!view.Filter.IsFocused) throw new Exception("Down past the last alert returns to the filter.");
            var combined = $"ＢＵＩＬＤ　{strings["alert.critical"]} open";
            view.Filter.Text = combined;
            Navigate(Key.Enter, PhysicalKey.Enter);
            if (view.Rows.ItemCount != 1 || view.Rows.SelectedItem != entries[0] || view.Filter.Text != combined)
                throw new Exception("Mixed width, localized severity, code and status must match the same alert.");
            host.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
            Navigate(Key.Up, PhysicalKey.ArrowUp);
            if (!view.Filter.IsFocused || view.Filter.SelectedText != combined) throw new Exception("Up must select the query for replacement.");
            view.Filter.Text = "custom build";
            Navigate(Key.Enter, PhysicalKey.Enter);
            if (view.Rows.ItemCount != 0 || view.Filter.SelectedText != "custom build")
                throw new Exception("Terms from different alerts cannot combine into one result.");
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
            refreshes = 0;
            Refresh();
            if (refreshes != 1 || !view.Rows.IsKeyboardFocusWithin) throw new Exception("F5 lost alert focus.");
            var updated = entries[0] with { OccurrenceCount = 5, Status = "Acknowledged", LastOccurredAt = last.AddMinutes(1) };
            var twin = updated with { AlertId = Guid.NewGuid() };
            view.Display(new ServerAlertsResult(AppCapabilityResult.Succeeded, new ServerAlertsSnapshot(0, 2, 1, [twin, updated])), strings);
            Pump();
            if (view.Rows.SelectedIndex != 1 || view.Rows.ContainerFromIndex(1)?.IsFocused != true ||
                !view.Rows.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                    t.Text == string.Format(strings["lastOccurrence"], "2026-11-30 18:04:04 UTC")))
                throw new Exception($"Lost updated alert, focus or UTC time in {locale}.");
            view.Display(new ServerAlertsResult(AppCapabilityResult.Succeeded, new ServerAlertsSnapshot(0, 1, 1, [twin])), strings);
            Pump();
            if (view.Rows.SelectedIndex != -1 || !view.Filter.IsFocused)
                throw new Exception("A different alert with identical labels inherited the selection.");
            view.Display(result, strings);
            view.Filter.Text = "absent";
            Pump();
            if (view.Status.Text != strings["no_match"] || !view.Clear.IsEffectivelyVisible) throw new Exception("Missing filter recovery.");
            view.Filter.Focus();
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump();
            if (!view.Filter.IsFocused || view.Rows.ItemCount != 3) throw new Exception("Escape must clear the query.");
            view.SetBusy(true);
            Refresh();
            if (refreshes != 1) throw new Exception("F5 repeated a pending refresh.");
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
            view.RefreshButton.Focus();
            Refresh();
            if (refreshes != 1) throw new Exception("F5 requested permission.");
            Console.WriteLine($"PASS: {locale} alert list reflow, filtering, keyboard and permission loss.");
        }
    }
}

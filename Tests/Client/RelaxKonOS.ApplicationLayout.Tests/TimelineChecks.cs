using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.App.EventAlerts;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Observability;

internal static class TimelineChecks
{
    public static void Run(Window host, string output)
    {
        host.Width = 320;
        host.Height = 480;
        void Pump()
        {
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        foreach (var locale in new[] { "zh-CN", "en-US", "ja-JP" })
        {
            var strings = EventAlertCenterApp.ReadStrings(locale);
            var target = new LogsTimelineTarget(LogsTimelineSource.Guardian, "guardian-fixture");
            var now = DateTimeOffset.UtcNow;
            var cursor = new LogsTimelineCursor(now, "next");
            LogsTimelinePage Page(string message) => new(
                [new(target, now, now.ToString("O"), "row", "log", message)],
                [new(target, LogsTimelineCoverage.Sampled)], cursor);
            var calls = new List<LogsTimelineQuery>();
            var view = new LogsTimelineView((query, grant, token) =>
            {
                calls.Add(query);
                return Task.FromResult(calls.Count switch
                {
                    1 => new LogsTimelineResult(AppCapabilityResult.Succeeded, Page("first")),
                    2 => new LogsTimelineResult(AppCapabilityResult.Unavailable),
                    3 => new LogsTimelineResult(AppCapabilityResult.Succeeded, Page("older")),
                    _ => new LogsTimelineResult(AppCapabilityResult.PermissionDenied)
                });
            }, CancellationToken.None, strings);
            host.Content = view;
            Pump();
            var controls = view.Children.OfType<StackPanel>().Single();
            var expander = controls.Children.OfType<Expander>().Single();
            var older = controls.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().Single(b => Equals(b.Content, strings["timeline.older"]));
            var rows = view.Children.OfType<ListBox>().Single();
            if (older.TranslatePoint(default, host)?.Y + older.Bounds.Height > host.Height)
                throw new Exception("Actions outside compact viewport.");
            using var form = host.CaptureRenderedFrame() ?? throw new Exception("Timeline form capture failed.");
            form.Save(Path.Combine(output, $"timeline-form-{locale}.png"));
            view.OpenAsync(target).GetAwaiter().GetResult();
            Pump();
            if (expander.IsExpanded || rows.Bounds.Height < 140 || rows.ItemCount != 1 || !older.IsEnabled)
                throw new Exception($"Timeline hidden in {locale}: {rows.Bounds} / {rows.ItemCount}");
            void ClickOlder()
            {
                older.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Pump();
            }
            var first = rows.Items[0];
            ClickOlder();
            if (!older.IsEnabled || !Equals(older.Content, strings["timeline.retry"]) || rows.Items[0] != first)
                throw new Exception($"Failed page: {calls.Count} {older.Content} {older.IsEnabled} {rows.ItemCount} {first == rows.Items[0]}");
            var feedback = controls.Children.OfType<ScrollViewer>().Single();
            if (feedback.Extent.Width > feedback.Viewport.Width + 1) throw new Exception("Clipped retry message.");
            using var image = host.CaptureRenderedFrame() ?? throw new Exception("Timeline capture failed.");
            image.Save(Path.Combine(output, $"timeline-{locale}.png"));
            ClickOlder();
            if (calls[1] != calls[2] || calls[2].Before != cursor || ((SelectableTextBlock)rows.Items[0]!).Text?.EndsWith("older") != true)
                throw new Exception("Retry changed the cursor or time range.");
            ClickOlder();
            if (rows.ItemCount != 0 || older.IsEnabled) throw new Exception("Permission loss retained logs.");
            expander.IsExpanded = true;
            Pump();
            var input = expander.GetVisualDescendants().OfType<TextBox>().First();
            input.Text = "second";
            input.Focus();
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump();
            if (calls.Count != 5 || calls.Last().Targets.All(t => t.ResourceId != "second"))
                throw new Exception("Enter did not submit edited sources.");
            Console.WriteLine($"PASS: {locale} compact timeline, page retry and permission loss.");
        }
    }
}

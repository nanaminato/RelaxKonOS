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
            TaskCompletionSource<LogsTimelineResult>? pending = null;
            CancellationToken pendingToken = default;
            LogsTimelineQuery? pendingQuery = null;
            bool pendingGrant = false;
            var view = new LogsTimelineView((query, grant, token) =>
            {
                if (pending is not null)
                {
                    pendingToken = token;
                    pendingQuery = query;
                    pendingGrant = grant;
                    return pending.Task;
                }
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
            var fields = (ScrollViewer)expander.Content!;
            var inputs = fields.GetVisualDescendants().OfType<TextBox>().ToArray();
            var from = inputs[^2];
            var to = inputs[^1];
            var actions = controls.Children.OfType<WrapPanel>().Single();
            var query = actions.Children.OfType<Button>().Single(button => Equals(button.Content, strings["timeline.query"]));
            var live = actions.Children.OfType<CheckBox>().Single();
            void Invalid(TextBox expected, string key)
            {
                query.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Pump();
                if (calls.Count != 0 || !expander.IsExpanded || !expected.IsFocused ||
                    expected.SelectedText != (expected.Text ?? "") ||
                    expected.TranslatePoint(default, fields) is not { } point || point.Y < -1 ||
                    point.Y + expected.Bounds.Height > fields.Viewport.Height + 1 ||
                    !view.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == strings[key]))
                    throw new Exception($"Timeline validation failed for {locale} {key} focus={expected.IsFocused} y={expected.TranslatePoint(default, fields)} viewport={fields.Viewport}");
            }
            Invalid(inputs[0], "timeline.missingSource");
            inputs[0].Text = "short-id";
            Invalid(inputs[0], "timeline.invalidContainer");
            using (var invalidId = host.CaptureRenderedFrame() ?? throw new Exception("Container validation capture failed."))
                invalidId.Save(Path.Combine(output, $"timeline-container-{locale}.png"));
            var fullId = new string('a', 64);
            inputs[0].Text = fullId;
            from.Text = "bad";
            expander.IsExpanded = false;
            Pump();
            Invalid(from, "timeline.invalidStart");
            from.Text = "2026-01-01T08:00:00Z";
            to.Text = "bad";
            Invalid(to, "timeline.invalidEnd");
            using (var invalid = host.CaptureRenderedFrame() ?? throw new Exception("Validation capture failed."))
                invalid.Save(Path.Combine(output, $"timeline-invalid-{locale}.png"));
            live.IsChecked = true;
            Invalid(to, "timeline.liveEnd");
            live.IsChecked = false;
            Pump();
            if (to.Text != "bad" || view.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                    text.IsEffectivelyVisible && text.Text == strings["timeline.liveEnd"]))
                throw new Exception("Turning off live refresh should dismiss the conflict without clearing the draft.");
            to.Text = from.Text;
            Invalid(to, "timeline.order");
            to.Text = "2026-02-02T08:00:00Z";
            Invalid(from, "timeline.range");
            if (inputs[0].Text != fullId) throw new Exception("Validation discarded the source.");
            var cancel = actions.Children.OfType<Button>().Single(button => Equals(button.Content, strings["timeline.cancel"]));
            var initial = pending = new();
            live.IsChecked = true;
            var lookup = view.OpenAsync(target);
            Pump();
            var draft = inputs.Select(field => field.Text).ToArray();
            if (!cancel.IsEffectivelyVisible || lookup.IsCompleted) throw new Exception("Missing initial cancellation.");
            using (var loading = host.CaptureRenderedFrame() ?? throw new Exception("Missing loading frame."))
                loading.Save(Path.Combine(output, $"timeline-loading-{locale}.png"), PngBitmapEncoderOptions.Default);
            cancel.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump();
            if (!pendingToken.IsCancellationRequested || !query.IsFocused || live.IsChecked == true ||
                !draft.SequenceEqual(inputs.Select(field => field.Text)) || older.IsEnabled || rows.ItemCount != 0)
                throw new Exception("Initial cancellation must stop live reads and preserve the query fields.");
            pending = null;
            view.OpenAsync(target).GetAwaiter().GetResult();
            initial.SetResult(new LogsTimelineResult(AppCapabilityResult.Succeeded, Page("obsolete")));
            Pump();
            if (!lookup.IsCompletedSuccessfully || ((SelectableTextBlock)rows.Items[0]!).Text?.EndsWith("first") != true)
                throw new Exception("Late first read replaced the new result.");
            Pump();
            if (expander.IsExpanded || rows.Bounds.Height < 140 || rows.ItemCount != 1 || !older.IsEnabled)
                throw new Exception($"Timeline hidden in {locale}: {rows.Bounds} / {rows.ItemCount}");
            void ClickOlder()
            {
                older.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Pump();
            }
            var first = (SelectableTextBlock)rows.Items[0]!;
            first.SelectAll();
            var selected = first.SelectedText;
            var delayed = pending = new();
            ClickOlder();
            if (!cancel.IsEffectivelyVisible || !cancel.Focus() || older.IsEnabled || query.IsEnabled ||
                cancel.TranslatePoint(default, host)!.Value.Y + cancel.Bounds.Height > host.Height)
                throw new Exception("Cancel must remain available while waiting for older logs.");
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump();
            if (!pendingToken.IsCancellationRequested || !older.IsFocused || cancel.IsVisible ||
                rows.Items[0] != first || string.IsNullOrEmpty(selected) || first.SelectedText != selected)
                throw new Exception("Cancel must preserve the current log selection and restore paging focus.");
            pending = null;
            ClickOlder();
            if (!older.IsEnabled || !Equals(older.Content, strings["timeline.retry"]) || rows.Items[0] != first)
                throw new Exception($"Failed page: {calls.Count} {older.Content} {older.IsEnabled} {rows.ItemCount} {first == rows.Items[0]}");
            var feedback = controls.Children.OfType<ScrollViewer>().Single();
            if (feedback.Extent.Width > feedback.Viewport.Width + 1) throw new Exception("Clipped retry message.");
            using var image = host.CaptureRenderedFrame() ?? throw new Exception("Timeline capture failed.");
            image.Save(Path.Combine(output, $"timeline-{locale}.png"));
            ClickOlder();
            delayed.SetResult(new LogsTimelineResult(AppCapabilityResult.Succeeded, Page("stale")));
            Pump();
            if (pendingQuery != calls[1] || calls[1] != calls[2] || calls[2].Before != cursor || ((SelectableTextBlock)rows.Items[0]!).Text?.EndsWith("older") != true)
                throw new Exception("Retry changed the cursor or time range.");
            ClickOlder();
            if (rows.ItemCount != 0 || older.IsEnabled) throw new Exception("Permission loss retained logs.");
            expander.IsExpanded = true;
            Pump();
            var input = expander.GetVisualDescendants().OfType<TextBox>().First();
            input.Text = fullId;
            input.Focus();
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump();
            if (calls.Count != 5 || !calls.Last().Targets.Contains(new LogsTimelineTarget(LogsTimelineSource.DockerContainer, fullId)))
                throw new Exception("Enter did not submit edited sources.");

            live.IsChecked = true;
            pending = new();
            var stale = view.OpenAsync(target);
            var previous = pending;
            pending = new();
            var active = view.OpenAsync(target);
            previous.SetResult(new LogsTimelineResult(AppCapabilityResult.PermissionDenied));
            pending.SetResult(new LogsTimelineResult(AppCapabilityResult.Succeeded, Page("live")));
            Pump();
            if (!stale.IsCompletedSuccessfully || active.IsCompleted || live.IsChecked != true || rows.ItemCount != 1)
                throw new Exception("A superseded request interrupted live refresh.");
            var current = rows.Items[0];
            view.Stop();
            Pump();
            if (!pendingToken.IsCancellationRequested || live.IsChecked == true || current != rows.Items[0])
                throw new Exception("Leaving the timeline must stop refresh and retain the displayed page.");

            var original = pendingQuery!;
            pending = new();
            live.Focus();
            host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            host.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            Pump();
            if (!cancel.IsVisible || pendingGrant || pendingQuery!.Before != null ||
                pendingQuery.From != original.From || !pendingQuery.Targets.SequenceEqual(original.Targets) ||
                current != rows.Items[0])
                throw new Exception("Enabling refresh must immediately read the latest page with the same filters.");
            cancel.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            pending.SetResult(new LogsTimelineResult(AppCapabilityResult.Succeeded, Page("late")));
            Pump();
            if (live.IsChecked == true || current != rows.Items[0] || !older.IsEnabled)
                throw new Exception("Cancelling live refresh discarded the previous page.");

            to.Text = DateTimeOffset.UtcNow.ToString("O");
            pending = new();
            query.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            pending.SetResult(new LogsTimelineResult(AppCapabilityResult.Succeeded, Page("fixed")));
            Pump();
            var fixedRow = rows.Items[0];
            var fixedEnd = to.Text;
            live.IsChecked = true;
            Pump();
            if (live.IsChecked == true || !to.IsFocused || to.Text != fixedEnd || fixedRow != rows.Items[0] || cancel.IsVisible)
                throw new Exception("Live refresh must surface a fixed end time without discarding the page.");
            live.IsChecked = false;
            to.Text = null;
            foreach (var failure in new[] { AppCapabilityResult.PermissionDenied, AppCapabilityResult.Unavailable })
            {
                live.IsChecked = true;
                pending = new();
                var failed = view.OpenAsync(target);
                pending.SetResult(new LogsTimelineResult(failure));
                Pump();
                if (!failed.IsCompletedSuccessfully || live.IsChecked == true || rows.ItemCount != 0)
                    throw new Exception($"Live refresh remained active after {failure}.");
            }
            Console.WriteLine($"PASS: {locale} compact timeline, page retry, permission loss and live refresh.");
        }
    }
}

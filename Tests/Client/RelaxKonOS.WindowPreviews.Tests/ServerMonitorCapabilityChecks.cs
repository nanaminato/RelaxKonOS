using Avalonia;
using Avalonia.Headless;
using Avalonia.VisualTree;
using RelaxKonOS.Examples.ServerMonitor.Controls;
using Avalonia.Input;
using RelaxKonOS.Examples.ServerMonitor.Services;
using RelaxKonOS.Examples.ServerMonitor.ViewModels;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using RelaxKonOS.Examples.ServerMonitor.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.TaskManager;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.SystemMonitor;
using RelaxKonOS.Protocol.Capabilities;
using RelaxKonOS.Protocol.Privileged;

internal static class ServerMonitorCapabilityChecks
{
    public static void CheckWorkspaceLayout(bool measureIntervals)
    {
        var monitor = DispatchProxy.Create<IServerMonitor, MonitorSampleFixture>();
        var auth = WorkspaceRecoveryChecks.Login();
        var session = (EventAlertsAuthFixture)(object)auth;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "monitor-ui-memory.json"));
        var connection = new ExternalServerConnection(memory.Capture(auth));
        int permissionRequests = 0;
        var delayedSettings = new TaskCompletionSource();
        Task OpenPermissions() => ++permissionRequests switch
        {
            1 => Task.FromException(new InvalidOperationException("Synthetic settings failure")),
            2 => Task.CompletedTask,
            _ => delayedSettings.Task
        };
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var target = Path.Combine(directory.FullName, "preferences.json");
            Directory.CreateDirectory(target);
            var store = new MonitorSettingsStore(target);
            var preferences = new ServerMonitorViewModel(monitor, connection, store.Load(), store, "en-US", OpenPermissions);
            preferences.SelectedRefreshOption = preferences.RefreshOptions.Single(option => option.Milliseconds == 2000);
            preferences.SelectedHistoryOption = preferences.HistoryOptions.Single(option => option.Samples == 120);
            Check(preferences.SettingsUnsaved, "An unwritable destination exposes retry.");
            var settingsView = new ServerMonitorMainView { DataContext = preferences };
            var settingsHost = new Window { Width = 340, Height = 480, Content = settingsView };
            try
            {
                settingsHost.Show();
                settingsView.FindControl<TabControl>("MonitorTabs")!.SelectedIndex = 1;
                Dispatcher.UIThread.RunJobs();
                settingsHost.UpdateLayout();
                var retry = settingsView.FindControl<Button>("RetrySave")!;
                void Retry()
                {
                    settingsHost.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    settingsHost.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    Dispatcher.UIThread.RunJobs();
                }
                foreach (var name in new[] { "IntervalChoice", "HistoryChoice" })
                {
                    var choice = settingsView.FindControl<ComboBox>(name)!;
                    Check(choice.Focus(NavigationMethod.Tab) && retry.Focus(NavigationMethod.Tab), "Retry is keyboard reachable.");
                    Retry();
                    Check(preferences.SettingsUnsaved && retry.IsFocused, "Failed save keeps retry focused.");
                    Directory.Delete(target);
                    Retry();
                    Check(!retry.IsEffectivelyVisible && choice.IsFocused, "Save returns to " + name);
                    if (name == "IntervalChoice")
                    {
                        File.Delete(target);
                        Directory.CreateDirectory(target);
                        preferences.SelectedHistoryOption = preferences.HistoryOptions.First(option => option.Samples != 120);
                        preferences.SelectedHistoryOption = preferences.HistoryOptions.Single(option => option.Samples == 120);
                        Dispatcher.UIThread.RunJobs();
                    }
                }
            }
            finally { settingsHost.Close(); }
            Check(!preferences.SettingsUnsaved && store.Load() == new MonitorSettings(2000, 120),
                "Retry saves both current choices.");
            if (measureIntervals)
                MeasureIntervals(preferences, (MonitorSampleFixture)(object)monitor, store);
        }
        finally { directory.Delete(true); }
        var model = new ServerMonitorViewModel(monitor, connection, new MonitorSettings(3000, 31), new MonitorSettingsStore(), "en-US", OpenPermissions);
        Check(model.SelectedRefreshOption?.Milliseconds == 1000 && model.SelectedHistoryOption?.Samples == 60,
            "Unsupported preferences resolve to selectable defaults.");
        Check(!model.ClearHistoryCommand.CanExecute(null), "Empty charts cannot be cleared.");
        Check(model.CpuPeakText == model.Labels.NoSamples && model.MemoryPeakText == model.Labels.NoSamples &&
            model.NetworkPeakText == model.Labels.NoSamples, "Empty charts never imply a zero peak.");
        var view = new ServerMonitorMainView { DataContext = model };
        var window = new Window { Width = 960, Height = 600, Content = view };
        window.Show();
        try
        {
            var refresh = model.RefreshCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            refresh.GetAwaiter().GetResult();
            Check(model.NetworkPeakText == "Peak: 4 MB/s", "Network chart exposes its measured peak.");
            Check(model.NetworkMaximum == 4194304 && model.NetworkMaximumText == "Scale limit: 4 MB/s",
                "Network scale includes the full combined transfer rate.");
            Check(model.ClearHistoryCommand.CanExecute(null), "Sample enables clear.");
            foreach (var (language, title, interval) in new[]
            {
                ("zh-CN", "服务器监控", "1 秒"),
                ("ja-JP", "サーバー モニター", "1 秒"),
                ("en-US", "Server Monitor", "1 s")
            })
            {
                model.SelectLanguage(language);
                Dispatcher.UIThread.RunJobs();
                var minute = language switch { "zh-CN" => "约 1 分钟", "ja-JP" => "約 1 分", _ => "~1 min" };
                Check(model.SelectedHistoryOption?.Label == $"60 · {minute}" &&
                    model.HistoryOptions[0].Label.EndsWith(language == "en-US" ? "30 s" : "30 秒", StringComparison.Ordinal),
                    "History estimates follow language without resetting the sample count.");
                Check(model.Labels.Title == title && model.SelectedRefreshOption?.Label == interval
                    && model.NetworkHistory.Count == 1 && model.CpuHistory.Count == 1,
                    "Language changes preserve samples and refresh settings.");
                Check(view.FindControl<TextBlock>("MonitorTitle")!.Text == title,
                    "The visible dashboard follows the workspace language.");
            }
            void Read(ServerMetricsResult? result)
            {
                ((MonitorSampleFixture)(object)monitor).Next = result;
                var task = model.RefreshCommand.ExecuteAsync(null);
                Dispatcher.UIThread.RunJobs();
                task.GetAwaiter().GetResult();
            }
            var historyCharts = view.GetVisualDescendants().OfType<HistoryChart>().ToArray();
            Check(historyCharts.Length == 3 && historyCharts[0].Focus(), "All three history charts are keyboard accessible.");
            void Inspect(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
                Dispatcher.UIThread.RunJobs();
            }
            Inspect(Key.Home, PhysicalKey.Home);
            Check(historyCharts.All(chart => chart.SampleIndex == 0) && model.NetworkChartText.EndsWith("4 MB/s")
                && model.CpuChartText.Contains("10"), "Inspecting one sample synchronizes all three charts.");
            var cpuReading = view.FindControl<Button>("CpuReading")!;
            void CheckReadingNames()
            {
                foreach (var (key, metric, reading) in new[]
                {
                    ("Cpu", model.Labels.CpuUsage, model.CpuChartText),
                    ("Memory", model.Labels.MemoryUsage, model.MemoryChartText),
                    ("Network", model.Labels.Throughput, model.NetworkChartText)
                })
                {
                    var chart = view.FindControl<HistoryChart>(key + "Chart")!;
                    var button = view.FindControl<Button>(key + "Reading")!;
                    var chartPeer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(chart);
                    var buttonPeer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(button);
                    var name = $"{metric} · {reading}";
                    Check(chartPeer?.GetName() == name && chartPeer.GetHelpText() == model.Labels.Inspect &&
                        buttonPeer?.GetName() == name && buttonPeer.GetHelpText() == model.ChartAction,
                        $"{key} exposes the metric, current reading and available action to automation.");
                }
            }
            CheckReadingNames();
            void ClickReading()
            {
                window.UpdateLayout();
                var at = cpuReading.TranslatePoint(new Point(cpuReading.Bounds.Width / 2, cpuReading.Bounds.Height / 2), window)!.Value;
                window.MouseDown(at, MouseButton.Left);
                window.MouseUp(at, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }
            ClickReading();
            CheckReadingNames();
            Check(model.SampleIndex == -1 && historyCharts[0].IsFocused, "Clicking a reading restores peaks and focuses the chart.");
            ClickReading();
            Check(historyCharts.All(chart => chart.SampleIndex == 0) && historyCharts[0].IsFocused,
                "Clicking a peak synchronizes all charts and keeps arrow navigation available.");
            var firstReading = model.CpuChartText;
            void CheckChartVisible(HistoryChart target)
            {
                var chartCard = target.GetVisualAncestors().OfType<Border>().First(border => border.Classes.Contains("card"));
                var viewport = target.GetVisualAncestors().OfType<ScrollViewer>().First();
                var top = chartCard.TranslatePoint(default, viewport)!.Value.Y;
                Check(top >= -1 && top + chartCard.Bounds.Height <= viewport.Bounds.Height + 1,
                    $"Keyboard inspection reveals the chart and its timestamp together at {window.Width} DIP ({top}, {chartCard.Bounds.Height}, {viewport.Bounds.Height}).");
            }
            Inspect(Key.Tab, PhysicalKey.Tab);
            Inspect(Key.Tab, PhysicalKey.Tab);
            foreach (var width in new[] { 340, 960 })
            {
                window.Width = width;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Check(historyCharts[2].IsFocused && model.CpuChartText == firstReading,
                    "Changing columns preserves the focused network chart and sample.");
                CheckChartVisible(historyCharts[2]);
            }
            historyCharts[0].Focus();
            window.Width = 340;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            foreach (var (target, modifiers) in new[]
            {
                (historyCharts[1], RawInputModifiers.None), (historyCharts[2], RawInputModifiers.None),
                (historyCharts[1], RawInputModifiers.Shift), (historyCharts[0], RawInputModifiers.Shift)
            })
            {
                Inspect(Key.Tab, PhysicalKey.Tab, modifiers);
                window.UpdateLayout();
                Check(target.IsFocused && historyCharts.All(chart => chart.SampleIndex == 0) &&
                    model.CpuChartText == firstReading, "Tab preserves the inspected sample across monitor charts.");
                CheckChartVisible(target);
            }
            view.FindControl<Button>("RefreshMetrics")!.Focus();
            Dispatcher.UIThread.RunJobs();
            Check(model.SampleIndex == -1 && model.NetworkChartText == model.NetworkPeakText,
                "Leaving the chart group restores peak readings.");
            window.Width = 960;
            window.UpdateLayout();
            historyCharts[0].Focus();
            Inspect(Key.Home, PhysicalKey.Home);
            Read(new(AppCapabilityResult.Unavailable, null));
            Check(model.CpuChartText == firstReading, "New samples do not move the inspected reading.");
            Inspect(Key.Right, PhysicalKey.ArrowRight);
            Check(historyCharts.All(chart => chart.SampleIndex == 1) && model.NetworkChartText == model.Labels.MissingSample,
                "A missing sample is not displayed as zero.");
            foreach (var locale in new[] { "zh-CN", "ja-JP", "en-US" })
            {
                model.SelectLanguage(locale);
                Dispatcher.UIThread.RunJobs();
                CheckReadingNames();
            }
            Inspect(Key.Escape, PhysicalKey.Escape);
            Check(historyCharts.All(chart => chart.SampleIndex == -1) && model.NetworkChartText == model.NetworkPeakText,
                "Escape restores peak labels.");
            model.SelectLanguage("zh-CN");
            Check(model.CpuPercentText == "—" && model.Networks.Count == 0 && model.LastUpdatedText.Length == 0
                && model.CpuHistory.SequenceEqual(new double?[] { 10, null }) && model.StatusText == model.Labels.Unavailable,
                "An unavailable sample leaves a gap and language changes cannot revive stale values.");
            Read(new(AppCapabilityResult.Succeeded, new ServerMetricsSnapshot(DateTimeOffset.Now, 0, 1, [double.NaN],
                0, 0, 0, 0, [new("data", 0, 0, 0, 0)], [], [], 10)));
            Check(model.CpuHistory.Last() == 0 && model.MemoryHistory.Last() == null && model.NetworkHistory.Last() == null
                && model.MemoryCapacityText.Length == 0 && model.NetworkRatesText.Length == 0
                && model.MemoryPercentText == "—" && model.NetworkRateText == "—" && model.StatusText.Length == 0,
                "Zero CPU is a real reading but missing capacity and adapters are not zero.");
            historyCharts[0].Focus();
            Inspect(Key.End, PhysicalKey.End);
            Inspect(Key.Enter, PhysicalKey.Enter);
            Check(historyCharts.All(chart => chart.SampleIndex == 0) && model.NetworkChartText.EndsWith("4 MB/s"),
                "Enter locates the CPU peak across a gap and synchronizes the other readings.");
            Inspect(Key.Escape, PhysicalKey.Escape);
            var sample = new ServerMetricsSnapshot(DateTimeOffset.Now.AddMinutes(1), 35, 1, [35],
                100, 10, 90, 10, [], [new("eth0", 1024, 2048)], [], 42);
            Read(new(AppCapabilityResult.Succeeded, sample));
            Check(model.MemoryCapacityText == string.Format(model.Labels.MemoryCapacity, "10 B", "100 B") &&
                model.NetworkRatesText == string.Format(model.Labels.NetworkRates, "2 KB/s", "1 KB/s") &&
                model.NetworkRateText == "3 KB/s", "Summary shows used capacity, received and sent rates in order.");
            var count = model.CpuHistory.Count;
            var updated = model.LastUpdatedText;
            Read(new(AppCapabilityResult.Succeeded, sample with { CpuPercent = 99 }));
            Read(new(AppCapabilityResult.Succeeded, sample with { Timestamp = sample.Timestamp.AddSeconds(-1), CpuPercent = 88 }));
            Check(model.CpuHistory.Count == count && model.CpuHistory.Last() == 35 && model.LastUpdatedText == updated
                && model.NetworkHistory.Count == count && model.MemoryHistory.Count == count,
                "Repeated and older readings cannot inflate history or rewind the displayed sample.");
            Check(model.StatusText == model.Labels.OlderSample, "An older sample explains why the display did not advance.");
            model.SelectLanguage("ja-JP");
            Check(model.StatusText == model.Labels.OlderSample && model.CpuHistory.Count == count,
                "Changing language preserves the stale sample notice without adding a reading.");
            var monitorTabs = view.FindControl<TabControl>("MonitorTabs")!;
            var restartTimeline = view.FindControl<Button>("RestartTimeline")!;
            Check(restartTimeline.IsEffectivelyVisible && restartTimeline.Content?.ToString() == model.Labels.Clear &&
                Avalonia.Automation.AutomationProperties.GetHelpText(restartTimeline) == model.Labels.ClockHint,
                "Performance offers a localized timeline reset with its consequence.");
            monitorTabs.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var hint = view.FindControl<TextBlock>("ClockHint")!;
            Check(hint.IsEffectivelyVisible && hint.Text == model.Labels.ClockHint,
                "Settings explain the manual clock adjustment path in the current language.");
            monitorTabs.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            Read(new(AppCapabilityResult.Succeeded, sample));
            restartTimeline.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Check(!restartTimeline.IsEffectivelyVisible && model.CpuHistory.Count == count,
                "A late reset click cannot clear a recovered timeline.");
            Check(!model.HasOlderSample && model.StatusText.Length == 0 && model.CpuHistory.Count == count,
                "Catching up clears the clock warning without duplicating the reading.");
            Read(new(AppCapabilityResult.Unavailable, null));
            Read(new(AppCapabilityResult.Succeeded, sample));
            Check(model.CpuHistory.Count == count + 1 && model.CpuHistory.Last() is null && model.CpuPercentText == "—"
                && model.StatusText == model.Labels.WaitingForSample && !model.HasOlderSample,
                "A successful replay clears the outage notice without reviving unavailable readings.");
            model.AutoRefresh = false;
            foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                model.SelectLanguage(language);
                Check(model.StatusText == model.Labels.ManualRefreshNeeded && model.StatusText.Contains("F5") &&
                    model.LastUpdatedText.Length == 0 && model.CpuHistory.Count == count + 1,
                    "Paused recovery offers manual refresh without reviving stale metrics.");
            }
            model.AutoRefresh = true;
            Check(model.StatusText == model.Labels.WaitingForSample, "Resuming switches back to automatic recovery.");
            Read(new(AppCapabilityResult.Succeeded, sample with { Timestamp = sample.Timestamp.AddMinutes(-5) }));
            Check(model.HasOlderSample && model.StatusText == model.Labels.OlderAfterGap &&
                model.CpuPercentText == "—" && model.CpuHistory.Count == count + 1 && model.CpuHistory.Last() is null,
                "An old successful poll after an outage explains the gap without reviving stale data.");
            Read(new(AppCapabilityResult.Succeeded, sample with { Timestamp = sample.Timestamp.AddSeconds(1), CpuPercent = 45 }));
            Check(model.CpuHistory.Last() == 45 && model.StatusText.Length == 0, "A new sample resumes after a gap.");
            var cpuChart = historyCharts[0];
            cpuChart.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var point = cpuChart.TranslatePoint(new Point(cpuChart.Bounds.Width - 3, cpuChart.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Check(cpuChart.IsFocused && historyCharts.All(item => item.SampleIndex == model.CpuHistory.Count - 1)
                && model.CpuChartText.StartsWith(sample.Timestamp.AddSeconds(1).LocalDateTime.ToString("HH:mm:ss")) &&
                model.CpuChartText.Contains("45"), "Clicking near the last sample shows its actual timestamp and value.");
            point = cpuChart.TranslatePoint(new Point(cpuChart.Bounds.Width - 3, cpuChart.Bounds.Height / 2), window)!.Value;
            var beforeChart = cpuChart.TranslatePoint(new Point(-8, cpuChart.Bounds.Height / 2), window)!.Value;
            var gapIndex = model.CpuHistory.Count - 2;
            var gapX = 6 + (cpuChart.Bounds.Width - 12) * gapIndex / (model.CpuHistory.Count - 1);
            var gapPoint = cpuChart.TranslatePoint(new Point(gapX, cpuChart.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseMove(gapPoint, RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();
            Check(historyCharts.All(item => item.SampleIndex == gapIndex) && model.CpuChartText == model.Labels.MissingSample,
                "Dragging through a sampling gap shows a missing reading across synchronized charts.");
            window.MouseMove(beforeChart, RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();
            Check(historyCharts.All(item => item.SampleIndex == 0), "Dragging past the chart synchronizes all charts at the first sample.");
            window.MouseUp(beforeChart, MouseButton.Left);
            window.MouseMove(point);
            Dispatcher.UIThread.RunJobs();
            Check(model.SampleIndex == 0, "Releasing outside the chart preserves the inspected reading.");
            window.MouseDown(point, MouseButton.Left);
            Inspect(Key.Escape, PhysicalKey.Escape);
            window.MouseMove(beforeChart, RawInputModifiers.LeftMouseButton);
            window.MouseUp(beforeChart, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Check(model.SampleIndex == -1, "Escape ends a drag even before the mouse button is released.");
            Inspect(Key.End, PhysicalKey.End);
            Inspect(Key.Left, PhysicalKey.ArrowLeft);
            Check(model.CpuChartText == model.Labels.MissingSample, "Left reaches a localized gap.");
            Inspect(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Control);
            Check(historyCharts.All(chart => chart.SampleIndex == gapIndex - 1), "Ctrl+Left locates the preceding reading.");
            Inspect(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Meta);
            Check(historyCharts.All(chart => chart.SampleIndex == gapIndex + 1) && model.CpuChartText.Contains("45"),
                "Command+Right skips the missing sample and synchronizes all charts.");
            Inspect(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Control);
            Check(model.SampleIndex == gapIndex + 1, "Valid sample navigation stops at the newest reading.");
            Inspect(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Meta);
            Check(model.SampleIndex == gapIndex - 1, "Command+Left skips the same gap in reverse.");
            Inspect(Key.End, PhysicalKey.End);
            var inspected = model.CpuChartText;
            var limit = model.SelectedHistoryOption!.Samples;
            for (var offset = 2; offset <= limit; offset++)
                Read(new(AppCapabilityResult.Succeeded, sample with { Timestamp = sample.Timestamp.AddSeconds(offset) }));
            Check(model.SampleIndex == 0 && model.CpuChartText == inspected,
                "Trimming older readings keeps the selected timestamp until it leaves the series.");
            Read(new(AppCapabilityResult.Succeeded, sample with { Timestamp = sample.Timestamp.AddSeconds(limit + 1) }));
            Check(model.SampleIndex == -1 && model.CpuChartText == model.CpuPeakText,
                "An evicted selection returns to the current peak.");
            Inspect(Key.PageUp, PhysicalKey.PageUp);
            Check(model.SampleIndex == limit - 1, "Page Up starts at the newest sample.");
            Inspect(Key.PageUp, PhysicalKey.PageUp);
            Check(historyCharts.All(chart => chart.SampleIndex == limit - 1 - limit / 10),
                "Page Up moves all charts back by one tenth of a full history.");
            Inspect(Key.PageDown, PhysicalKey.PageDown);
            Inspect(Key.PageDown, PhysicalKey.PageDown);
            Check(model.SampleIndex == limit - 1, "Paging stops at the newest sample.");
            Inspect(Key.Escape, PhysicalKey.Escape);
            Inspect(Key.PageDown, PhysicalKey.PageDown);
            Check(model.SampleIndex == 0, "Page Down starts at the oldest sample.");
            Inspect(Key.PageDown, PhysicalKey.PageDown);
            Check(historyCharts.All(chart => chart.SampleIndex == limit / 10), "Page Down advances all charts.");
            Inspect(Key.PageUp, PhysicalKey.PageUp);
            Inspect(Key.PageUp, PhysicalKey.PageUp);
            Check(model.SampleIndex == 0, "Paging stops at the oldest sample.");
            Inspect(Key.Home, PhysicalKey.Home);
            Inspect(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
            Check(model.SampleIndex == 0, "Modified Enter leaves chart inspection unchanged.");
            Inspect(Key.Enter, PhysicalKey.Enter);
            Check(model.SampleIndex == limit - 1, "Repeated peaks select the latest timestamp.");
            Read(new(AppCapabilityResult.Succeeded, sample));
            Check(model.HasOlderSample, "A clock adjustment is visible before manual reset.");
            model.ClearHistoryCommand.Execute(null);
            Check(!model.HasOlderSample && model.StatusText.Length == 0, "Reset removes the previous clock warning.");
            Inspect(Key.Enter, PhysicalKey.Enter);
            Check(!cpuReading.IsEffectivelyEnabled, "Empty chart readings cannot invoke peak inspection.");
            Check(model.SampleIndex == -1 && model.CpuChartText == model.Labels.NoSamples, "Clear discards the inspected sample.");
            Read(new(AppCapabilityResult.Succeeded, sample));
            Check(model.CpuHistory.Single() == 35
                && model.LastUpdatedText == string.Format(model.Labels.Updated, sample.Timestamp.LocalDateTime),
                "Clearing history accepts a new timeline after a clock adjustment.");
            Read(new(AppCapabilityResult.Succeeded, sample with
            {
                Timestamp = sample.Timestamp.AddSeconds(2),
                Networks = [new("eth0", 2048, 4096), new("eth1", -1, 1024)],
                Disks = [new("data", 100, 50, 50, 50)],
                UptimeSeconds = -1,
                Gpus = [new("GPU", 32, null, null, double.NaN)],
            }));
            Check(model.NetworkRatesText == string.Format(model.Labels.NetworkRates, "5 KB/s", "—") &&
                model.NetworkRateText == "—" && model.NetworkHistory.Last() is null
                && model.Networks[0].Value.Contains("4 KB/s") && model.Networks[1].Value.Contains("1 KB/s")
                && model.CpuHistory.Last() == 35 && model.MemoryHistory.Last() == 10 && model.Disks.Count == 1
                && model.StatusText.Length == 0 && model.UptimeText.EndsWith("—") && model.Gpus.Single().Value == "32%",
                "Invalid fields leave a network gap without hiding valid readings or fabricating uptime.");
            Read(new(AppCapabilityResult.Succeeded, sample with
            {
                Timestamp = sample.Timestamp.AddSeconds(3),
                Networks = [new("eth0", long.MaxValue, 1)],
                UptimeSeconds = long.MaxValue,
            }));
            Check(model.NetworkRateText == "8 EB/s" && model.NetworkMaximum > 0 && model.NetworkPeakText.Contains("8 EB/s")
                && model.CpuHistory.Last() == 35 && model.StatusText.Length == 0 && model.UptimeText.EndsWith("—"),
                "Large rate totals and out-of-range uptime do not turn a successful sample into a connection error.");
            Read(new(AppCapabilityResult.Succeeded, sample with
            {
                Timestamp = sample.Timestamp.AddSeconds(4),
                Networks = [new("eth0", 0, 1073636966)],
            }));
            window.Width = 680;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var rate = view.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == model.NetworkRateText);
            Check(view.FindControl<Grid>("MetricsGrid")!.ColumnDefinitions.Count == 3 && rate.Text!.EndsWith(" MB/s")
                && rate.TextLayout.Width <= rate.Bounds.Width + 1 && rate.TextLayout.Height <= rate.Bounds.Height + 1
                && rate.TextLayout.TextLines.All(line => !line.HasCollapsed),
                $"The full network rate fits at the three-column breakpoint: {rate.Text} ({rate.TextLayout.Width}/{rate.Bounds.Width}).");
            foreach (var locale in new[] { "zh-CN", "ja-JP", "en-US" })
            {
                model.SelectLanguage(locale);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var detail = view.FindControl<TextBlock>("NetworkRatesText")!;
                var capacity = view.FindControl<TextBlock>("MemoryCapacityText")!;
                Check(detail.Text == string.Format(model.Labels.NetworkRates, rate.Text, "0 B/s") &&
                    capacity.Text == string.Format(model.Labels.MemoryCapacity, "10 B", "100 B") &&
                    new[] { detail, capacity }.All(block => block.IsEffectivelyVisible &&
                        block.TextLayout.Width <= block.Bounds.Width + 1 && block.TextLayout.Height <= block.Bounds.Height + 1 &&
                        block.TextLayout.TextLines.All(line => !line.HasCollapsed)),
                    $"Summary details fit at the three-column breakpoint in {locale}.");
            }
            window.Width = 960;
            model.DeviceQuery = "eth0";
            Read(new(AppCapabilityResult.PermissionDenied, null));
            Check(string.IsNullOrEmpty(model.DeviceQuery) && model.MemoryCapacityText.Length == 0 && model.NetworkRatesText.Length == 0,
                "Permission denial clears the device query and summary details.");
            model.SelectLanguage("en-US");
            Check(!model.ClearHistoryCommand.CanExecute(null) && model.NetworkHistory.Count == 0 && model.Disks.Count == 0
                && model.CpuCores.Count == 0 && model.StatusText == model.Labels.Denied,
                "Permission denial clears previous readings and history.");
            var permissions = view.FindControl<Button>("OpenPermissions")!;
            window.UpdateLayout();
            Check(permissions.IsEffectivelyVisible && permissions.IsEffectivelyEnabled, "Denied metrics offer app permissions.");
            model.OpenPermissionsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Read(new(AppCapabilityResult.PermissionDenied, null));
            Check(model.StatusText == model.Labels.PermissionPath, "Polling retains the manual path if settings cannot open.");
            model.OpenPermissionsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(permissionRequests == 2 && model.NeedsPermission, "Opening settings does not imply a grant.");
            Check(permissions.Focus(NavigationMethod.Tab), "Permission recovery accepts keyboard focus.");
            var pendingSettings = model.OpenPermissionsCommand.ExecuteAsync(null);
            Check(!pendingSettings.IsCompleted && !permissions.IsEffectivelyEnabled, "Opening settings suppresses duplicate requests.");
            Read(null);
            delayedSettings.SetException(new InvalidOperationException("Late settings failure"));
            Dispatcher.UIThread.RunJobs();
            Check(pendingSettings.IsCompletedSuccessfully && model.StatusText.Length == 0,
                "A delayed settings failure cannot overwrite recovered metrics.");
            Check(!permissions.IsEffectivelyVisible && !model.OpenPermissionsCommand.CanExecute(null),
                "The permission action disappears on the first authorized reading.");
            Check(view.FindControl<Button>("RefreshMetrics")!.IsFocused, "Permission recovery returns focus to Refresh.");
            Check(model.NetworkMaximum == 4194304 && model.CpuHistory.Count == 1, "New permission starts a clean series.");
            var networkPeak = view.FindControl<TextBlock>("NetworkPeak")!;
            Check(networkPeak.Text == model.NetworkPeakText && networkPeak.Text != model.Labels.NoSamples,
                "The throughput card displays the measured peak.");
            var chart = new RelaxKonOS.Examples.ServerMonitor.Controls.HistoryChart
            {
                Width = 202, Height = 102, LineColor = Avalonia.Media.Colors.Red,
                Values = new double?[] { null, 50, null, 50, null },
            };
            var card = new Border { Padding = new Avalonia.Thickness(12, 34, 12, 12), Child = chart };
            card.Measure(new Avalonia.Size(226, 148));
            card.Arrange(new Avalonia.Rect(0, 0, 226, 148));
            using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(226, 148));
            bitmap.Render(card);
            using var pixels = new Avalonia.Media.Imaging.WriteableBitmap(bitmap.PixelSize, bitmap.Dpi, bitmap.Format);
            using (var buffer = pixels.Lock())
            {
                bitmap.CopyPixels(new Avalonia.PixelRect(bitmap.PixelSize), buffer.Address, buffer.RowBytes * buffer.Size.Height, buffer.RowBytes);
                int Pixel(int x) => System.Runtime.InteropServices.Marshal.ReadInt32(buffer.Address, (34 + 51) * buffer.RowBytes + (12 + x) * 4);
                Check(Pixel(53) == Pixel(148) && Pixel(53) != Pixel(101) && Pixel(101) == Pixel(81),
                    "Isolated readings render as points without drawing through the missing sample.");
            }
            chart.SampleIndex = 1;
            bitmap.Render(card);
            using (var buffer = pixels.Lock())
            {
                bitmap.CopyPixels(new Avalonia.PixelRect(bitmap.PixelSize), buffer.Address, buffer.RowBytes * buffer.Size.Height, buffer.RowBytes);
                int Pixel(int x, int y) => System.Runtime.InteropServices.Marshal.ReadInt32(buffer.Address, (34 + y) * buffer.RowBytes + (12 + x) * 4);
                Check(Pixel(55, 49) != Pixel(150, 49) && Pixel(101, 51) == Pixel(81, 51),
                    "The selected reading has a larger marker without bridging the gap.");
            }
            var tabs = view.FindControl<TabControl>("MonitorTabs")!;
            tabs.SelectedIndex = 1;
            window.Width = 420;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            foreach (var name in new[] { "RefreshSetting", "HistorySetting" })
            {
                var row = view.FindControl<Grid>(name)!;
                Check(row.IsEffectivelyVisible && Grid.GetRow(row.Children[1]) == 1
                    && row.Children[1].Bounds.Right <= row.Bounds.Width + 1,
                    "Narrow settings keep each dropdown below its label.");
            }
            tabs.SelectedIndex = 0;
            model.ClearHistoryCommand.Execute(null);
            Check(model.NetworkMaximum == 1048576 && !model.ClearHistoryCommand.CanExecute(null),
                "Clearing samples resets chart scale and command state.");
            Check(model.NetworkPeakText == model.Labels.NoSamples, "Clear removes the previous peak.");
            model.SelectLanguage("ja-JP");
            Check(model.CpuPeakText == "有効なサンプルはまだありません" && networkPeak.Text == model.CpuPeakText, "Empty charts follow language changes.");
            model.SelectLanguage("en-US");
            var gpuHint = view.FindControl<TextBlock>("GpuEmpty")!;
            Check(gpuHint.IsEffectivelyVisible && gpuHint.Text == model.Labels.NoGpu, "Missing GPU data has a visible explanation.");
            var devices = new ServerMetricsSnapshot(DateTimeOffset.Now, 10, 1, [10],
                100, 10, 90, 10,
                [new("/mnt/远程存储/プロジェクト/" + new string('x', 65), 122L << 40, 112L << 40, 10L << 40, 92)],
                [new("eth0", 1048576, 3145728), new("Virtual Ethernet Adapter for Workspace", 895798476, 1074266112)],
                [new("GPU 0", 75, null, null, 68)], 42);
            Read(new(AppCapabilityResult.Succeeded, devices));
            Check(!gpuHint.IsVisible && model.Gpus.Count == 1, "GPU readings replace the empty state.");
            window.Height = 340;
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var filter = view.FindControl<TextBox>("DeviceFilter")!;
            historyCharts[0].Focus();
            Inspect(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            window.UpdateLayout();
            Check(filter.IsFocused && filter.TranslatePoint(default, window) is { } filterPoint && filterPoint.Y >= 0 &&
                filterPoint.Y + filter.Bounds.Height <= window.ClientSize.Height, "Ctrl+F reveals and focuses the local device filter.");
            var filterWidth = filter.Bounds.Width;
            foreach (var language in new[] { "zh-CN", "ja-JP", "en-US" })
            {
                model.SelectLanguage(language);
                filter.Text = model.Labels.Adapters + "　WORKSPACE";
                Dispatcher.UIThread.RunJobs();
                Check(model.Networks.Last().Matches && !model.Networks.First().Matches &&
                    !model.ShowDisks && !model.ShowGpus && model.DeviceCount == "1 / 4",
                    language + " combines an adapter heading and name on a single device.");
                filter.Text = model.Labels.Disks;
                Dispatcher.UIThread.RunJobs();
                Check(model.ShowDisks && !model.ShowNetworks && !model.ShowGpus,
                    language + " finds volumes by their visible group heading.");
            }
            filter.Text = model.Labels.Adapters;
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var matches = view.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Where(name => name.Classes.Contains("device-name") && name.IsEffectivelyVisible).ToArray();
            Check(matches.Length == 2, "Device navigation excludes filtered groups.");
            Inspect(Key.Down, PhysicalKey.ArrowDown);
            Check(matches[0].IsFocused, "Down enters the first matching device.");
            Inspect(Key.End, PhysicalKey.End);
            Check(matches[1].IsFocused, "End reaches the last visible device.");
            Inspect(Key.Home, PhysicalKey.Home);
            Check(matches[0].IsFocused, "Home returns to the first visible device.");
            Inspect(Key.Up, PhysicalKey.ArrowUp);
            Check(filter.IsFocused && filter.SelectedText == model.Labels.Adapters, "Up at the first device selects the query.");
            Inspect(Key.Up, PhysicalKey.ArrowUp);
            Check(matches[1].IsFocused, "Up enters the last matching device.");
            Inspect(Key.Up, PhysicalKey.ArrowUp);
            Check(matches[0].IsFocused, "Up skips hidden groups.");
            Inspect(Key.Down, PhysicalKey.ArrowDown);
            Inspect(Key.Down, PhysicalKey.ArrowDown);
            Check(filter.IsFocused && filter.SelectedText == model.Labels.Adapters, "Down past the last device returns to search.");
            var previousDevice = view.FindControl<Button>("PreviousDevice")!;
            var nextDevice = view.FindControl<Button>("NextDevice")!;
            var deviceCommands = view.FindControl<StackPanel>("DeviceCommands")!;
            var automatic = view.FindControl<CheckBox>("AutoRefreshToggle")!;
            foreach (var width in new[] { 240, 420 })
            {
                window.Width = width;
                Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                var origin = deviceCommands.TranslatePoint(default, view)!.Value;
                var check = automatic.TranslatePoint(default, view)!.Value;
                Check(filter.IsFocused && filter.Text == model.Labels.Adapters &&
                    previousDevice.IsEffectivelyVisible && nextDevice.IsEffectivelyVisible &&
                    origin.X + deviceCommands.Bounds.Width <= view.Bounds.Width &&
                    (width == 240 ? origin.Y >= check.Y + automatic.Bounds.Height :
                        origin.X >= check.X + automatic.Bounds.Width),
                    $"At {width} DIP device commands preserve the focused search and fit beside or below polling.");
                if (width == 240)
                {
                    using var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(240, 340));
                    frame.Render(view);
                    var output = Directory.CreateDirectory(Path.Combine(System.AppContext.BaseDirectory, "preview-qa"));
                    frame.Save(Path.Combine(output.FullName, "monitor-navigation-240.png"),
                        Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }
            }
            void ClickDevice(Button button)
            {
                Check(button.IsEffectivelyVisible && button.Focus(NavigationMethod.Pointer), "Device navigation is available.");
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
            }
            ClickDevice(nextDevice);
            Check(matches[0].IsFocused, "Next starts at the first match.");
            ClickDevice(nextDevice);
            Check(matches[1].IsFocused, "Toolbar focus preserves the current device.");
            ClickDevice(previousDevice);
            Check(matches[0].IsFocused, "Previous moves back to the first match.");
            Inspect(Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
            Check(matches[1].IsFocused && Equals(matches[1].Background, view.FindResource("SelectionBackgroundBrush")),
                "Shift+F3 starts at the last filtered device with visible focus.");
            Inspect(Key.F3, PhysicalKey.F3);
            Check(matches[0].IsFocused, "F3 wraps to the first visible device.");
            Inspect(Key.Escape, PhysicalKey.Escape);
            Check(filter.IsFocused && filter.SelectedText == model.Labels.Adapters, "Escape returns to the selected query.");
            Check(nextDevice.Focus(), "Focus the device toolbar before returning to the query.");
            Inspect(Key.Escape, PhysicalKey.Escape);
            Check(filter.IsFocused && filter.SelectedText == model.Labels.Adapters, "Escape from a device arrow keeps the query.");
            previousDevice.Focus();
            Inspect(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            Check(filter.IsFocused && filter.SelectedText == model.Labels.Adapters, "Ctrl+F from an arrow reuses the current search.");
            nextDevice.Focus();
            filter.Text = "gpu";
            Dispatcher.UIThread.RunJobs();
            Check(filter.IsFocused && filter.SelectedText == "gpu", "Hiding a focused device arrow returns to the retained query.");
            Check(!nextDevice.IsEffectivelyVisible && !previousDevice.IsEffectivelyVisible, "One match hides navigation.");
            Check(model.ShowGpus && !model.ShowDisks && !model.ShowNetworks, "GPU group search ignores case.");
            filter.Text = "  WORKSPACE ";
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Check(model.Networks.Count == 2 && model.Networks.Last().Matches && !model.Networks.First().Matches &&
                model.DiskHint == model.Labels.NoMatch && model.GpuHint == model.Labels.NoMatch &&
                view.GetVisualDescendants().OfType<MetricRowPanel>().Count(row => row.IsEffectivelyVisible) == 1,
                "Filtering ignores case and whitespace without discarding device readings.");
            var matchCount = view.FindControl<TextBlock>("DeviceMatchCount")!;
            var clearDevices = view.FindControl<Button>("ClearDeviceFilter")!;
            var glyph = view.FindControl<Avalonia.Controls.Shapes.Path>("DeviceSearchGlyph")!;
            var textArea = filter.GetVisualDescendants().OfType<ScrollViewer>().First();
            var textLeft = textArea.TranslatePoint(default, filter)!.Value.X;
            var countLeft = matchCount.TranslatePoint(default, filter)!.Value.X;
            var clearLeft = clearDevices.TranslatePoint(default, filter)!.Value.X;
            Check(filter.Bounds.Width == filterWidth && textArea.Bounds.Width >= 80 &&
                glyph.TranslatePoint(default, filter)!.Value.X + glyph.Bounds.Width <= textLeft &&
                textLeft + textArea.Bounds.Width <= countLeft && countLeft + matchCount.Bounds.Width <= clearLeft &&
                clearLeft + clearDevices.Bounds.Width <= filterWidth,
                $"Device search controls fit without covering input: {filterWidth}, {textLeft}, {textArea.Bounds.Width}, {countLeft}, {clearLeft}.");
            var searchBar = view.FindControl<Grid>("DeviceSearch")!;
            var previewFolder = Path.Combine(System.AppContext.BaseDirectory, "preview-qa");
            Directory.CreateDirectory(previewFolder);
            using (var preview = new Avalonia.Media.Imaging.RenderTargetBitmap(
                new Avalonia.PixelSize((int)searchBar.Bounds.Width, (int)searchBar.Bounds.Height)))
            {
                preview.Render(searchBar);
                preview.Save(Path.Combine(previewFolder, "monitor-device-search.png"),
                    new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
            Check(matchCount.IsEffectivelyVisible && matchCount.Text == "1 / 4" &&
                Avalonia.Automation.AutomationProperties.GetName(matchCount) == string.Format(model.Labels.DeviceCount, 1, 4) &&
                !matchCount.TextLayout.TextLines.Any(line => line.HasCollapsed),
                "A compact filter reports the matching and total device rows without covering input.");
            var result = view.GetVisualDescendants().OfType<MetricRowPanel>().Single(row => row.IsEffectivelyVisible);
            Check(!model.ShowDisks && !model.ShowGpus && model.ShowNetworks &&
                result.TranslatePoint(default, window) is { } rowPoint && rowPoint.Y >= 0 &&
                rowPoint.Y + result.Bounds.Height <= window.ClientSize.Height,
                "The matching adapter is visible below the filter without empty device groups.");
            filter.Text = "  WORKSPACE　virtual  Ethernet ";
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Check(model.Networks.Last().Matches && !model.Networks.First().Matches &&
                !model.ShowDisks && !model.ShowGpus, "Device terms match one adapter in any order.");
            filter.Text = "eth";
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var matchedRows = view.GetVisualDescendants().OfType<MetricRowPanel>().Count(row => row.IsEffectivelyVisible);
            Check(matchedRows >= 2 && matchCount.Text == $"{matchedRows} / 4",
                "The count tracks individual matching rows, including several in one group.");
            filter.Text = "workspace eth0";
            Dispatcher.UIThread.RunJobs();
            Check(model.NoDeviceMatch && !matchCount.IsVisible, "A failed search replaces the count with a single empty state.");
            filter.Text = "プロジェクト　远程存储";
            Dispatcher.UIThread.RunJobs();
            Check(model.Disks.Single().Matches && !model.ShowNetworks && !model.ShowGpus,
                "A multi-term search matches separate segments of the same mount path.");
            Check(filter.Bounds.Width == filterWidth, "A long query keeps the device filter width stable.");
            Check(clearDevices.Focus(), "Keyboard focus reaches the clear filter button.");
            Inspect(Key.Escape, PhysicalKey.Escape);
            Check(filter.IsFocused && string.IsNullOrEmpty(filter.Text) && model.ShowNetworks && !clearDevices.IsVisible && !matchCount.IsVisible,
                "Escape on the clear button restores devices and returns to the filter.");
            filter.Text = "missing-device";
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Check(view.FindControl<TextBlock>("DeviceEmpty")!.IsEffectivelyVisible &&
                view.GetVisualDescendants().OfType<TextBlock>().Count(text => text.IsEffectivelyVisible && text.Text == model.Labels.NoMatch) == 1,
                "An unmatched filter shows one empty state.");
            Inspect(Key.F3, PhysicalKey.F3);
            Check(filter.IsFocused && filter.Text == "missing-device", "Empty device results retain query focus.");
            filter.CaretIndex = filter.Text.Length;
            Inspect(Key.Enter, PhysicalKey.Enter);
            Check(filter.IsFocused && filter.SelectedText == "missing-device",
                "Submitting an unmatched device query selects the entire term for replacement.");
            filter.Text = "workspace";
            Dispatcher.UIThread.RunJobs();
            model.SelectLanguage("ja-JP");
            Check(model.GpuHint == model.Labels.NoMatch && !model.Gpus.Single().Matches, "Language changes preserve device filters.");
            model.SelectLanguage("en-US");
            filter.Text = "プロジェクト";
            Dispatcher.UIThread.RunJobs();
            Check(model.Disks.Single().Matches && model.NetworkHint == model.Labels.NoMatch, "Search matches mount paths.");
            Inspect(Key.Escape, PhysicalKey.Escape);
            Check(filter.IsFocused && model.Networks.All(row => row.Matches) && model.GpuHint.Length == 0,
                "Escape restores all rows and retains filter focus.");
            Check(model.ShowDisks && model.ShowNetworks && model.ShowGpus && !model.NoDeviceMatch,
                "Clearing the filter restores all device groups.");
            Inspect(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            Inspect(Key.Escape, PhysicalKey.Escape);
            window.UpdateLayout();
            var overview = view.FindControl<ScrollViewer>("OverviewScroll")!;
            Check(historyCharts[0].IsFocused && historyCharts[0].TranslatePoint(default, overview) is { } restored &&
                restored.Y >= 0 && restored.Y + historyCharts[0].Bounds.Height <= overview.Viewport.Height + 1,
                "Escape from empty search reveals the original chart after repeated Ctrl+F.");
            historyCharts[1].Focus();
            Inspect(Key.F, PhysicalKey.F, RawInputModifiers.Meta);
            Check(filter.IsFocused, "Command+F opens device search.");
            Inspect(Key.Escape, PhysicalKey.Escape);
            Check(historyCharts[1].IsFocused, "A new search returns to its own chart.");
            Inspect(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            historyCharts[2].Focus();
            filter.Focus();
            Inspect(Key.Escape, PhysicalKey.Escape);
            Check(filter.IsFocused, "Leaving search discards its previous return target.");
            var refreshOrigin = view.FindControl<Button>("RefreshMetrics")!;
            Check(refreshOrigin.Focus(), "The refresh toolbar accepts keyboard focus.");
            overview.Offset = new Vector(0, 36);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var beforeSearch = overview.Offset;
            Inspect(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            Check(filter.IsFocused && overview.Offset.Y > beforeSearch.Y, "Toolbar search reveals the device list.");
            filter.Text = "missing-device";
            Dispatcher.UIThread.RunJobs();
            Inspect(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            Inspect(Key.Escape, PhysicalKey.Escape);
            Check(filter.IsFocused && string.IsNullOrEmpty(filter.Text), "First Escape only clears the device filter.");
            Inspect(Key.Escape, PhysicalKey.Escape);
            Check(refreshOrigin.IsFocused && overview.Offset == beforeSearch,
                "Returning to the toolbar restores the overview position from before the first search.");
            var findDevices = view.FindControl<Button>("FindDevicesButton")!;
            filter.Text = "eth0";
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var savedPosition = overview.Offset;
            var findPoint = findDevices.TranslatePoint(new Point(18, 18), window)!.Value;
            window.MouseDown(findPoint, MouseButton.Left);
            window.MouseUp(findPoint, MouseButton.Left);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Check(filter.IsFocused && filter.SelectedText == "eth0" && overview.Offset.Y > savedPosition.Y,
                "The toolbar reveals device search and selects the current query.");
            Inspect(Key.Escape, PhysicalKey.Escape);
            Inspect(Key.Escape, PhysicalKey.Escape);
            Check(findDevices.IsFocused && overview.Offset == savedPosition, "Search returns to the toolbar button and reading position.");
            tabs.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Check(!findDevices.IsEffectivelyVisible, "Settings hides the overview search action.");
            tabs.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            window.Height = 600;
            var charts = view.FindControl<Grid>("ChartsGrid")!;
            foreach (var width in new[] { 960, 340, 420, 680, 960 })
            {
                window.Width = width;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var rows = view.GetVisualDescendants().OfType<MetricRowPanel>().ToArray();
                Check(rows.Length >= 3 && rows.All(row => row.Children.Count == 2 &&
                    row.Children.All(child => child.Bounds.Width > 0 && child.Bounds.Right <= row.Bounds.Width + 1
                        && child.Bounds.Bottom <= row.Bounds.Height + 1)
                    && !row.Children[0].Bounds.Intersects(row.Children[1].Bounds)),
                    $"Device names and readings fit without overlap at {width}.");
                var disk = rows.Single(row => row.DataContext == model.Disks.Last());
                var gpu = rows.Single(row => row.DataContext == model.Gpus.Last());
                Check(disk.Children[1].Bounds.Top > disk.Children[0].Bounds.Bottom
                    && gpu.Children[1].Bounds.Top == gpu.Children[0].Bounds.Top,
                    "Long paths stack above readings while short readings stay inline.");
                Check(Math.Abs(gpu.Children[1].Bounds.Right - gpu.Bounds.Width) < 1 &&
                    rows.SelectMany(row => row.Children).OfType<TextBlock>().All(label =>
                        label.TextLayout.TextLines.All(line => !line.HasCollapsed) &&
                        label.TextLayout.Height <= label.Bounds.Height + 1),
                    "Readings align to the trailing edge and wrapped labels remain complete.");
                if (width is 340 or 680)
                {
                    var resources = view.FindControl<Grid>("ResourcesGrid")!;
                    var target = Path.Combine(System.AppContext.BaseDirectory, "preview-qa");
                    Directory.CreateDirectory(target);
                    using var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(
                        new Avalonia.PixelSize((int)resources.Bounds.Width, (int)resources.Bounds.Height));
                    frame.Render(resources);
                    frame.Save(Path.Combine(target, $"monitor-devices-{width}.png"),
                        new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                }
                var columns = width < 680 ? 1 : 2;
                Check(charts.ColumnDefinitions.Count == columns && Grid.GetRow(charts.Children[3]) == 3 / columns,
                    "Chart positions follow the available workspace width.");
                Check(charts.Bounds.Width <= window.ClientSize.Width && charts.Children.All(card => card.Bounds.Right <= charts.Bounds.Width + 1),
                    "All charts fit the visible window width.");
            }

            var diskRow = model.Disks.Single();
            var adapter = model.Networks[0];
            var path = view.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.DataContext == diskRow);
            path.Focus();
            path.SelectionStart = 0;
            path.SelectionEnd = 7;
            var next = devices with
            {
                Timestamp = devices.Timestamp.AddSeconds(1),
                Disks = [new(diskRow.Name, 1000, 500, 500, 50)],
                Networks = [devices.Networks[1], new("eth0", 512, 1024), new("eth0", 1024, 2048)],
                Gpus = []
            };
            Read(new(AppCapabilityResult.Succeeded, next));
            window.UpdateLayout();
            Check(ReferenceEquals(model.Disks.Single(), diskRow) && path.IsFocused && path.SelectedText == diskRow.Name[..7] &&
                diskRow.Value.Contains("50%") && Avalonia.Automation.AutomationProperties.GetHelpText(path) == diskRow.Value,
                "Changing a disk reading keeps its selected path and updates its accessible value.");
            Check(model.Networks.Count == 3 && ReferenceEquals(adapter, model.Networks[1]) &&
                adapter.Value != model.Networks[2].Value && model.Gpus.Count == 0 && gpuHint.IsVisible,
                "Reordering adapters, duplicate names and removed devices keep distinct current readings.");
            window.Width = 340;
            filter.Text = "ＥＴＨ０";
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Check(model.Networks.Count(row => row.Matches) == 2 && adapter.Position == "1 / 2" &&
                model.Networks[2].Position == "2 / 2" && model.Networks[0].Position == null,
                "Full-width input matches both original device names without renumbering the group.");
            var adapterName = view.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.DataContext == adapter);
            Check(adapterName.Text == "eth0" && Avalonia.Automation.AutomationProperties.GetName(adapterName) == "eth0 · 1 / 2",
                "The name remains copyable without its accessible position.");
            var devicesPanel = view.FindControl<Grid>("ResourcesGrid")!;
            using (var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(
                new Avalonia.PixelSize((int)devicesPanel.Bounds.Width, (int)devicesPanel.Bounds.Height)))
            {
                frame.Render(devicesPanel);
                frame.Save(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "monitor-duplicates.png"),
                    new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
            filter.Focus(NavigationMethod.Tab);
            Inspect(Key.Enter, PhysicalKey.Enter);
            Check(adapterName.IsFocused, "Enter focuses the first duplicate in display order.");
            Inspect(Key.Escape, PhysicalKey.Escape);
            Check(filter.IsFocused && filter.SelectedText == "ＥＴＨ０", "Escape preserves the original full-width search.");
            Inspect(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
            Check(view.GetVisualDescendants().OfType<SelectableTextBlock>().Any(item =>
                item.IsFocused && item.DataContext == model.Networks[2]), "Shift+Enter focuses the last duplicate.");
            Inspect(Key.Escape, PhysicalKey.Escape);
            Inspect(Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
            Check(view.GetVisualDescendants().OfType<SelectableTextBlock>().Any(item =>
                item.IsFocused && item.DataContext == model.Networks[2]), "Reverse search targets the second duplicate before removal.");
            Read(new(AppCapabilityResult.Succeeded, next with
            {
                Timestamp = next.Timestamp.AddMilliseconds(500),
                Networks = [next.Networks[1]]
            }));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var remainingName = view.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.DataContext == adapter);
            Check(model.Networks.Single() == adapter && adapter.Position == null &&
                Avalonia.Automation.AutomationProperties.GetName(remainingName) == "eth0",
                "The surviving row loses its ordinal as soon as its name is unique.");
            Check(filter.IsFocused && filter.SelectedText == "ＥＴＨ０",
                "Removing a focused duplicate returns to the query instead of another adapter.");
            window.Width = 960;

            filter.Text = "eth0";
            Dispatcher.UIThread.RunJobs();
            Inspect(Key.F3, PhysicalKey.F3);
            Check(remainingName.IsFocused, "The remaining device can be inspected after removal.");
            Read(new(AppCapabilityResult.Unavailable, null));
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Check(filter.IsFocused && filter.SelectedText == "eth0", "An interrupted reading returns device focus to the retained query.");
            Check(model.DeviceQuery == "eth0" && model.Networks.Count == 0 && !model.NoDeviceMatch && !matchCount.IsVisible, "A temporary interruption preserves the query alone.");
            Read(new(AppCapabilityResult.Succeeded, next with { Timestamp = next.Timestamp.AddSeconds(1) }));
            Check(model.Networks.Count(row => row.Matches) == 2 && model.GpuHint == model.Labels.NoGpu,
                "Refresh filters both matching adapters and distinguishes missing GPU data.");
            Dispatcher.UIThread.RunJobs();
            Check(filter.IsFocused, "Returning adapters do not steal focus from the search box.");
            Inspect(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            window.UpdateLayout();
            var clearAt = clearDevices.TranslatePoint(new Point(16, 16), window)!.Value;
            window.MouseDown(clearAt, MouseButton.Left);
            window.MouseUp(clearAt, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Check(filter.IsFocused && model.Networks.All(row => row.Matches), "The clear button restores the device list.");
            Read(new(AppCapabilityResult.Unavailable, null));
            Read(new(AppCapabilityResult.Succeeded, devices));
            Check(model.HasOlderSample && model.Networks.Count == 0, "Earlier device readings stay hidden after an outage.");
            restartTimeline.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var resetPoint = restartTimeline.TranslatePoint(new Point(12, 12), window)!.Value;
            window.MouseDown(resetPoint, MouseButton.Left);
            window.MouseUp(resetPoint, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Check(!restartTimeline.IsEffectivelyVisible && view.FindControl<Button>("RefreshMetrics")!.IsFocused &&
                model.CpuHistory.Count == 0 && model.NetworkHistory.Count == 0 && model.MemoryHistory.Count == 0,
                "Reset from Performance clears all charts and returns focus to Refresh.");
            Check(!model.HasOlderSample && model.StatusText == model.Labels.WaitingForSample && model.Networks.Count == 0,
                "Reset after a gap waits for another reading.");
            Read(new(AppCapabilityResult.Succeeded, devices));
            Check(model.CpuHistory.Count == 1 && model.Networks.Count == 2 && model.StatusText.Length == 0,
                "The first reading on the new timeline restores device values without a stale warning.");
            Console.WriteLine("PASS: Server Monitor clock rollback, outage gaps and manual timeline reset.");
            model.AutoRefresh = false;
            var quick = devices with { Timestamp = devices.Timestamp.AddMilliseconds(100) };
            Read(new(AppCapabilityResult.Succeeded, quick));
            Check(model.CpuHistory.Count == 2, "A quick manual reading does not add a pause gap.");
            model.SampleIndex = 0;
            var selectedReading = model.CpuChartText;
            var late = devices with { Timestamp = quick.Timestamp.AddMinutes(1) };
            Read(new(AppCapabilityResult.Succeeded, late));
            Check(model.CpuHistory.Count == 4 && model.CpuHistory[2] == null && model.MemoryHistory[2] == null &&
                model.NetworkHistory[2] == null && model.SampleIndex == 0 && model.CpuChartText == selectedReading,
                "A long pause separates manual readings on all charts without moving the inspected sample.");
            model.AutoRefresh = true;
            Read(new(AppCapabilityResult.Succeeded, late));
            Check(model.CpuHistory.Count == 4, "A replay on resume cannot consume the pause or duplicate history.");
            Read(new(AppCapabilityResult.Succeeded, late with { Timestamp = late.Timestamp.AddMinutes(1) }));
            Check(model.CpuHistory.Count == 6 && model.CpuHistory[4] == null && model.CpuHistory[5] == devices.CpuPercent,
                "The first fresh reading after resuming starts a new segment.");
            model.AutoRefresh = false;
            Read(new(AppCapabilityResult.Unavailable, null));
            model.AutoRefresh = true;
            Read(new(AppCapabilityResult.Succeeded, late with { Timestamp = late.Timestamp.AddMinutes(2) }));
            Check(model.CpuHistory.Count == 8 && model.CpuHistory[6] == null && model.CpuHistory[7].HasValue,
                "An outage already separates readings across a pause.");
            Console.WriteLine("PASS: Server Monitor pause gaps, replay and manual samples.");
            Console.WriteLine("PASS: Server Monitor device filtering, refresh, permission loss and recovery.");
            var fixture = (MonitorSampleFixture)(object)monitor;
            var joined = new ServerMonitorViewModel(monitor, connection, new MonitorSettings(10000, 60),
                new MonitorSettingsStore(), "en-US", OpenPermissions);
            using (var lifetime = new CancellationTokenSource())
            {
                fixture.Pending = new();
                var initialReads = fixture.Reads;
                var loop = joined.StartAsync(lifetime.Token);
                var manual = joined.RefreshCommand.ExecuteAsync(null);
                Check(!manual.IsCompleted && joined.RefreshCommand.IsRunning && fixture.Reads == initialReads + 1,
                    "Manual refresh waits for the active poll without a second read.");
                fixture.Pending.SetResult(new ServerMetricsResult(AppCapabilityResult.Succeeded,
                    new ServerMetricsSnapshot(DateTimeOffset.Now, 60, 1, [60], 100, 60, 40, 60, [], [], [], 42)));
                Dispatcher.UIThread.RunJobs();
                Check(manual.IsCompletedSuccessfully && !joined.RefreshCommand.IsRunning &&
                    joined.CpuHistory.Count == 1 && joined.CpuHistory.Single() == 60 && joined.LastUpdatedText.Length > 0,
                    "A shared sample updates the dashboard exactly once and releases the manual action.");
                lifetime.Cancel();
                Dispatcher.UIThread.RunJobs();
                Check(loop.IsCompletedSuccessfully, "The joined polling loop stops on close.");
            }
            var button = view.FindControl<Button>("RefreshMetrics")!;
            var busy = view.FindControl<TextBlock>("ManualRefreshStatus")!;
            var before = fixture.Reads;
            fixture.Pending = new();
            var activeTab = (TabItem)tabs.ContainerFromIndex(0)!;
            Check(activeTab.Focus(), "The active tab receives keyboard focus.");
            void RefreshFromKeyboard()
            {
                window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
                window.KeyRelease(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
                Dispatcher.UIThread.RunJobs();
            }
            RefreshFromKeyboard();
            RefreshFromKeyboard();
            Check(fixture.Reads == before + 1 && busy.IsEffectivelyVisible && !button.IsEffectivelyEnabled,
                "F5 shows a single pending manual refresh.");
            foreach (var paneWidth in new[] { 240, 340 })
            foreach (var language in new[] { "zh-CN", "ja-JP", "en-US" })
            {
                window.Width = paneWidth;
                model.SelectLanguage(language);
                Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                Check(activeTab.IsFocused && busy.Text == model.Labels.Refreshing &&
                    busy.TextLayout.Width <= busy.Bounds.Width + 1 && button.Bounds.Right <= window.ClientSize.Width,
                    "Manual refresh preserves tab focus and fits the narrow localized header.");
            }
            tabs.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var settingsTab = (TabItem)tabs.ContainerFromIndex(1)!;
            Check(settingsTab.Focus(), "Settings receives focus while a refresh is pending.");
            fixture.Pending.SetResult(new ServerMetricsResult(AppCapabilityResult.PermissionDenied, null));
            Dispatcher.UIThread.RunJobs();
            Check(!busy.IsEffectivelyVisible && button.IsEffectivelyEnabled && model.StatusText == model.Labels.Denied,
                "Denied refresh restores the action and displays the reason.");
            var status = view.FindControl<TextBlock>("MonitorStatus")!;
            var timestamp = view.FindControl<TextBlock>("LastReading")!;
            foreach (var paneWidth in new[] { 240, 340 })
            foreach (var language in new[] { "zh-CN", "ja-JP", "en-US" })
            {
                model.SelectLanguage(language);
                Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                window.Width = paneWidth;
                Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                var performance = activeTab.GetVisualDescendants().OfType<TextBlock>()
                    .Single(label => label.Text == model.Labels.Performance);
                Check(performance.TextLayout.Width <= performance.Bounds.Width + 1 &&
                    performance.TextLayout.TextLines.All(line => !line.HasCollapsed) &&
                    performance.Bounds.Width <= activeTab.Bounds.Width + 1,
                    "The localized performance tab fits beside Settings.");
                Check(settingsTab.IsFocused && status.IsEffectivelyVisible && status.Text == model.Labels.Denied &&
                    status.TextLayout.Width <= status.Bounds.Width + 1 && permissions.IsEffectivelyVisible &&
                    permissions.Classes.Contains("primary") && permissions.Bounds.Width <= status.Bounds.Width + 1 &&
                    Avalonia.Automation.AutomationProperties.GetHelpText(permissions) == status.Text &&
                    !timestamp.IsEffectivelyVisible && tabs.Bounds.Height > 100,
                    "Settings keeps the localized denial and permission action in view without taking focus.");
                using var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(
                    new Avalonia.PixelSize((int)view.Bounds.Width, (int)view.Bounds.Height));
                frame.Render(view);
                var suffix = paneWidth == 340 ? "" : $"-{paneWidth}";
                frame.Save(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", $"monitor-permission-{language}{suffix}.png"),
                    Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                var permissionLabel = permissions.GetVisualDescendants().OfType<TextBlock>()
                    .Single(t => t.Text == model.Labels.Permissions);
                Check(permissions.Bounds.Width >= permissionLabel.TextLayout.Width &&
                    permissionLabel.TextLayout.Width <= permissionLabel.Bounds.Width + 1 &&
                    permissionLabel.TextLayout.TextLines.All(line => !line.HasCollapsed),
                    $"{language} {paneWidth}: permission label fits.");
                Check(Math.Abs(activeTab.Bounds.Y - settingsTab.Bounds.Y) < 1,
                    $"{language} {paneWidth}: both tabs share a row.");
                foreach (var tab in new[] { activeTab, settingsTab })
                {
                    var title = tab.GetVisualDescendants().OfType<TextBlock>().First(t => !string.IsNullOrEmpty(t.Text));
                    var position = title.TranslatePoint(default, tabs)!.Value;
                    Check(position.X >= -1 && position.X + title.TextLayout.Width <= tabs.Bounds.Width + 1 &&
                        title.TextLayout.TextLines.All(line => !line.HasCollapsed),
                        $"{language} {paneWidth}: {title.Text} fits the tab strip at {position.X} of {tabs.Bounds.Width}.");
                }
            }
            fixture.Pending = null;
            Read(null);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Check(timestamp.IsEffectivelyVisible && timestamp.Text == model.LastUpdatedText &&
                !status.IsEffectivelyVisible && !permissions.IsEffectivelyVisible && settingsTab.IsFocused,
                "A recovered reading replaces the warning with its timestamp on Settings.");
            tabs.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            fixture.Pending = new();
            using var closed = new CancellationTokenSource();
            var polling = model.StartAsync(closed.Token);
            Check(!polling.IsCompleted && model.CpuHistory.Count == 1, "A refresh is pending while the latest sample remains visible.");
            var pollingReads = fixture.Reads;
            var auto = view.FindControl<CheckBox>("AutoRefreshToggle")!;
            auto.IsChecked = false;
            Check(!model.AutoRefresh && timestamp.IsEffectivelyVisible, "Pausing leaves the latest timestamp visible.");
            Check(!busy.IsEffectivelyVisible && activeTab.Focus(), "Automatic refresh does not flash a manual progress label.");
            RefreshFromKeyboard();
            RefreshFromKeyboard();
            Check(fixture.Reads == pollingReads && busy.IsEffectivelyVisible && !button.IsEffectivelyEnabled &&
                activeTab.IsFocused && model.CpuHistory.Count == 1,
                "F5 joins automatic sampling and preserves the last reading until it completes.");
            session.ServiceId = "https://next.invalid";
            Task.Run(session.NotifyStateChanged).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            Check(!busy.IsEffectivelyVisible && model.Networks.Count == 0 && model.CpuHistory.Count == 0 && model.CpuPercentText == "—"
                && model.StatusText == model.Labels.Reopen && !model.RefreshCommand.CanExecute(null) && !auto.IsEffectivelyEnabled,
                "Replacing the server clears the old dashboard and disables refresh immediately.");
            fixture.Pending.SetResult(new ServerMetricsResult(AppCapabilityResult.Succeeded,
                new ServerMetricsSnapshot(DateTimeOffset.Now, 90, 1, [90], 100, 90, 10, 90, [], [], [], 42)));
            Dispatcher.UIThread.RunJobs();
            model.SelectLanguage("ja-JP");
            Check(polling.IsCompletedSuccessfully && model.CpuHistory.Count == 0 && model.CpuPercentText == "—"
                && model.StatusText == model.Labels.Reopen, "A late sample cannot return after switching servers or languages.");
            var reads = fixture.Reads;
            model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(fixture.Reads == reads, "An expired window cannot issue further reads.");
            Console.WriteLine("PASS: Server Monitor clears on replacement and ignores delayed samples.");
        }
        finally { window.Close(); }
    }

    private static void MeasureIntervals(ServerMonitorViewModel model, MonitorSampleFixture fixture, MonitorSettingsStore store)
    {
        var view = new ServerMonitorMainView { DataContext = model };
        var window = new Window { Width = 340, Height = 600, Content = view };
        using var lifetime = new CancellationTokenSource();
        window.Show();
        var polling = model.StartAsync(lifetime.Token);
        try
        {
            var tabs = view.FindControl<TabControl>("MonitorTabs")!;
            tabs.SelectedIndex = tabs.ItemCount - 1;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var selector = view.FindControl<Grid>("RefreshSetting")!.Children.OfType<ComboBox>().Single();
            Check(selector.IsEffectivelyVisible, "The interval selector is visible in compact settings.");
            var history = view.FindControl<Grid>("HistorySetting")!.Children.OfType<ComboBox>().Single();
            var selected = model.SelectedHistoryOption!;
            model.SelectLanguage("en-US");
            foreach (var milliseconds in new[] { 10000, 1000, 5000, 2000 })
            {
                var before = fixture.Reads;
                var timer = System.Diagnostics.Stopwatch.StartNew();
                selector.SelectedItem = model.RefreshOptions.Single(option => option.Milliseconds == milliseconds);
                while (fixture.Reads == before && timer.ElapsedMilliseconds < milliseconds + 1500)
                {
                    Thread.Sleep(5);
                    Dispatcher.UIThread.RunJobs();
                }
                var elapsed = timer.ElapsedMilliseconds;
                window.UpdateLayout();
                var estimate = $"{selected.Samples} · ~{selected.Samples * milliseconds / 60000d:0.#} min";
                Check(ReferenceEquals(history.SelectedItem, selected) &&
                    history.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == estimate),
                    $"Changing the refresh interval updates the visible estimate to {estimate} without changing selection.");
                Console.WriteLine($"Monitor interval {milliseconds} ms, next sample after {elapsed} ms.");
                Check(fixture.Reads == before + 1 && elapsed >= milliseconds - 50 && elapsed < milliseconds + 1500
                    && store.Load().RefreshIntervalMilliseconds == milliseconds,
                    "Changing the selector replaces the pending delay and persists the interval.");
            }
            var auto = view.FindControl<CheckBox>("AutoRefreshToggle")!;
            auto.IsChecked = false;
            var paused = fixture.Reads;
            selector.SelectedItem = model.RefreshOptions.Single(option => option.Milliseconds == 1000);
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 1250)
            {
                Thread.Sleep(5);
                Dispatcher.UIThread.RunJobs();
            }
            Check(fixture.Reads == paused, "Changing the interval while paused does not schedule a read.");
            var once = model.RefreshCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            Check(once.IsCompletedSuccessfully && fixture.Reads == paused + 1 && !model.AutoRefresh,
                "Manual refresh samples once without resuming polling.");
            auto.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Check(fixture.Reads == paused + 2, "Resuming automatic refresh immediately requests a sample.");
        }
        finally
        {
            lifetime.Cancel();
            Dispatcher.UIThread.RunJobs();
            window.Close();
        }
        Check(polling.IsCompletedSuccessfully, "Closing stops the rescheduled timer.");
    }

    public static async Task RunAsync()
    {
        var auth = WorkspaceRecoveryChecks.Login();
        var session = (EventAlertsAuthFixture)(object)auth;
        var client = DispatchProxy.Create<ITaskManagerClient, PerformanceHistoryFixture>();
        var transport = (PerformanceHistoryFixture)(object)client;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "monitor-memory.json"));
        var permissions = new Permission(AppPermissions.ServerMetricsRead);
        var connection = new ExternalServerConnection(memory.Capture(auth));
        var mediaClient = DispatchProxy.Create<IAppCapabilityClient, MediaLeaseFixture>();
        var leases = (MediaLeaseFixture)(object)mediaClient;
        var fileGrant = new Permission(AppPermissions.ServerFilesRead) { Granted = true };
        var media = new ExternalAppContextFactory.ExternalMediaService(new AppId("relaxkonos.taskmanager"),
            fileGrant, connection, mediaClient);
        var firstLease = await media.OpenPlaybackAsync("/first.mp4");
        Check(firstLease.Lease != null, "The current connection can open a video.");
        await firstLease.Lease!.DisposeAsync();
        Check(leases.Revocations == 1, "Closing a current lease revokes it on its original server.");
        leases.Pending = new();
        var revoked = media.OpenPlaybackAsync("/revoked.mp4");
        fileGrant.Granted = false;
        leases.Pending.SetResult(new("revoked", DateTimeOffset.UtcNow.AddMinutes(2)));
        Check(await revoked is { Status: AppCapabilityResult.PermissionDenied, Lease: null } && leases.Revocations == 2,
            "A lease issued after grant loss is revoked before publication.");
        fileGrant.Granted = true;
        leases.Pending = new();
        var regranted = media.OpenPlaybackAsync("/regranted.mp4");
        fileGrant.Revision++;
        leases.Pending.SetResult(new("regranted", DateTimeOffset.UtcNow.AddMinutes(2)));
        Check(await regranted is { Status: AppCapabilityResult.PermissionDenied, Lease: null } && leases.Revocations == 3,
            "An older grant must not publish a lease after a new grant.");
        leases.Pending = null;
        var playing = await media.OpenPlaybackAsync("/playing.mp4");
        leases.Pending = new();
        var pendingMedia = media.OpenPlaybackAsync("/pending.mp4");
        var monitor = new ServerMonitorCapability(new AppId("relaxkonos.taskmanager"), permissions, connection, client);
        var invalidations = 0;
        using var observation = connection.ObserveInvalidation(() => invalidations++);
        connection.ObserveInvalidation(() => throw new InvalidOperationException("Disposed observation was invoked.")).Dispose();
        session.NotifyStateChanged();
        Check(invalidations == 0 && connection.IsCurrent, "An unchanged connection should not notify applications.");

        Check(await monitor.GetPerformanceHistoryAsync() is { Status: AppCapabilityResult.PermissionDenied, Data: null }
            && transport.Requests == 0, "Performance history must require the metrics read grant.");
        await using var stream = monitor.CreatePerformanceStream();
        Check(await stream.StartAsync() == AppCapabilityResult.PermissionDenied,
            "The real-time subscription must require the same metrics read grant.");
        permissions.Granted = true;
        var read = monitor.GetPerformanceHistoryAsync(int.MaxValue);
        Check(transport.Requests == 1 && transport.Seconds == 60, "Performance history must be capped at 60 seconds.");
        transport.Pending.SetResult([]);
        Check(await read is { Status: AppCapabilityResult.Succeeded, Data.Count: 0 }, "The authenticated performance result was lost.");

        transport.Pending = new();
        read = monitor.GetPerformanceHistoryAsync(int.MinValue);
        Check(transport.Requests == 2 && transport.Seconds == 1, "Performance history must request at least one second.");
        session.ServiceId = "https://replacement.invalid";
        session.NotifyStateChanged();
        session.NotifyStateChanged();
        Check(invalidations == 1 && !connection.IsCurrent, "A replaced connection must notify its applications exactly once.");
        leases.Pending.SetResult(new("late", DateTimeOffset.UtcNow.AddMinutes(2)));
        Check(await pendingMedia is { Status: AppCapabilityResult.Unavailable, Lease: null },
            "A late media response cannot create a playback address for the next server.");
        await playing.Lease!.DisposeAsync();
        Check(await media.OpenPlaybackAsync("/other.mp4") is { Status: AppCapabilityResult.Unavailable }
            && leases.Creates == 5 && leases.Revocations == 3, "An expired context cannot create or revoke leases on another server.");
        Console.WriteLine("PASS: Media lease creation, late responses and revocation stay bound to the original server.");
        using var lateObservation = connection.ObserveInvalidation(() => invalidations++);
        Check(invalidations == 2, "Observing after a server replacement must detect the expired connection.");
        transport.Pending.SetResult([]);
        Check(await read is { Status: AppCapabilityResult.Unavailable, Data: null }, "The former server's response must be discarded.");
        Check(await monitor.GetSnapshotAsync() is { Status: AppCapabilityResult.Unavailable, Snapshot: null }
            && transport.Requests == 2, "The old monitoring context must not contact the replacement server.");
        Check(await stream.StartAsync() == AppCapabilityResult.Unavailable,
            "A stream created for the former server must not open the replacement connection.");
        Console.WriteLine("Server monitoring permission, sampling bounds and connection isolation passed.");
        await RunProcessesAsync(memory);
        await VerifyBoundDispatchAsync(memory);
    }

    private static async Task VerifyBoundDispatchAsync(UsageMemoryStore memory)
    {
        var auth = WorkspaceRecoveryChecks.Login();
        var login = (WorkspaceLoginFixture)(object)auth;
        var wire = new ProcessWire();
        using var http = new HttpClient(new AuthenticatedHttpHandler(auth) { InnerHandler = wire });
        var api = new TaskManagerClient(http, auth);
        var connection = new ExternalServerConnection(memory.Capture(auth));
        var app = new AppId("relaxkonos.taskmanager");
        var access = new Permission(AppPermissions.ServerProcessesManage) { Granted = true };
        var metrics = new Permission(AppPermissions.ServerMetricsRead) { Granted = true };
        var monitor = new ServerMonitorCapability(app, metrics, connection, api);
        var broker = new ProcessBroker();
        IServerProcesses commands = new ServerProcessesCapability(app, access, connection, api, broker);
        var start = DateTimeOffset.UtcNow;
        login.Role = RelaxKonOS.Protocol.Workspace.DeviceRole.Observer;
        await commands.QueryAsync();
        await RejectAsync<UnauthorizedAccessException>(() => commands.TerminateAsync(42, start));
        await RejectAsync<UnauthorizedAccessException>(() => commands.AuthorizeAdministratorAsync());
        await RejectAsync<UnauthorizedAccessException>(() => commands.GetIconAsync(42, start, true));
        Check(wire.Calls == 1 && broker.Requests == 0, "Observer crossed process control boundary.");
        await using var stream = monitor.CreatePerformanceStream();
        login.OnToken = () => metrics.Revision++;
        Check(await monitor.GetPerformanceHistoryAsync() is { Status: AppCapabilityResult.PermissionDenied, Data: null }
            && await stream.StartAsync() == AppCapabilityResult.PermissionDenied && wire.Calls == 1,
            "Regrant revived old performance history or stream.");
        login.Role = RelaxKonOS.Protocol.Workspace.DeviceRole.Controller;
        broker.BeforeOperation = () => access.Revision++;
        await RejectAsync<UnauthorizedAccessException>(() => commands.TerminateAsync(42, start, true));
        broker.BeforeOperation = null;
        login.OnToken = () => access.Revision++;
        await RejectAsync<UnauthorizedAccessException>(() => commands.TerminateAsync(42, start));
        Check(wire.Calls == 1, "Old process authorization survived grant revision.");
        await commands.GetIconAsync(42, start, true);
        wire.Deny = true;
        await RejectAsync<RelaxKonOsAuthException>(() => commands.GetIconAsync(42, start, true));
        await RejectAsync<RelaxKonOsAuthException>(() => commands.TerminateAsync(42, start));
        Check(wire.Calls == 4 && wire.Deletes == 1 && broker.Requests == 1, "Cached administrator icon or automatic termination retry.");
        wire.Deny = false;
        wire.OnRead = () => metrics.Revision++;
        Check(await monitor.GetPerformanceHistoryAsync() is { Status: AppCapabilityResult.PermissionDenied, Data: null },
            "Late sample from earlier grant escaped.");
        login.Login = login.Login! with { };
        await RejectAsync<InvalidOperationException>(() => commands.QueryAsync());
        Check(wire.Calls == 5, "Replaced login reached HTTP.");
        Console.WriteLine("PASS Task Manager observer read, controller-only termination, revision at elevation, bearer and reply, stream retirement, icon recheck and 401 single DELETE.");
    }

    private sealed class ProcessWire : HttpMessageHandler
    {
        public int Calls, Deletes;
        public bool Deny;
        public Action? OnRead;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Check(request.Headers.Authorization?.Parameter == "fixture-token" &&
                request.Options.TryGetValue(RelaxKonOS.Client.Services.Diagnostics.NetworkDiagnosticsHandler.SkipRequestBodyCapture,
                    out var skip) && skip, "Unprotected task request.");
            if (request.Method == HttpMethod.Delete) Deletes++;
            if (Deny) return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized));
            OnRead?.Invoke();
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK);
            if (request.RequestUri!.AbsolutePath.EndsWith("/icon"))
            {
                response.Content = new ByteArrayContent([1]);
                response.Content.Headers.ContentType = new("image/png");
            }
            else if (request.RequestUri.AbsolutePath.EndsWith("/history"))
                response.Content = System.Net.Http.Json.JsonContent.Create(Array.Empty<PerformanceRealtimeSnapshotDto>());
            else response.Content = System.Net.Http.Json.JsonContent.Create(new ProcessPageDto([], 0, DateTimeOffset.UtcNow));
            return Task.FromResult(response);
        }
    }

    private static async Task RunProcessesAsync(UsageMemoryStore memory)
    {
        var auth = WorkspaceRecoveryChecks.Login();
        var session = (EventAlertsAuthFixture)(object)auth;
        var client = DispatchProxy.Create<ITaskManagerClient, ProcessTransportFixture>();
        var transport = (ProcessTransportFixture)(object)client;
        var permissions = new Permission(AppPermissions.ServerProcessesManage);
        var broker = new ProcessBroker();
        IServerProcesses processes = new ServerProcessesCapability(new AppId("relaxkonos.taskmanager"), permissions,
            new ExternalServerConnection(memory.Capture(auth)), client, broker);
        var start = DateTimeOffset.UtcNow;

        await RejectAsync<UnauthorizedAccessException>(() => processes.QueryAsync());
        await RejectAsync<UnauthorizedAccessException>(() => processes.GetIconAsync(123, start));
        await RejectAsync<UnauthorizedAccessException>(() => processes.AuthorizeAdministratorAsync());
        await RejectAsync<UnauthorizedAccessException>(() => processes.TerminateAsync(123, start));
        Check(transport.Reads.Count == 0 && transport.Icons.Count == 0 && transport.Terminations.Count == 0 && broker.Requests == 0,
            "Denied process calls must reach neither transport nor the host authorization broker.");

        permissions.Granted = true;
        await RejectAsync<ArgumentException>(() => processes.TerminateAsync(123, default, true));
        await RejectAsync<ArgumentException>(() => processes.TerminateAsync(0, start, true));
        Check(broker.Requests == 0 && transport.Terminations.Count == 0,
            "Incomplete process identity must never prompt or submit.");
        await processes.QueryAsync(page: 2, pageSize: 50);
        await processes.GetIconAsync(123, start);
        await processes.AuthorizeAdministratorAsync();
        Check(transport.Reads.SequenceEqual([(2, 50, false), (1, 1, true)]) && transport.Icons.SequenceEqual([(123, start)])
            && broker.Requests == 1,
            "Administrator authorization must probe a read through the existing process grant.");
        var terminated = await processes.TerminateAsync(123, start);
        Check(terminated.Success && transport.Terminations.SequenceEqual([(123, start, false), (123, start, true)])
            && broker.Requests == 2, "Explicit permission failure may escalate only the same process instance.");

        broker.BeforeOperation = () => session.ServiceId = "https://replacement.invalid";
        await RejectAsync<OperationCanceledException>(() => processes.TerminateAsync(123, start));
        await RejectAsync<InvalidOperationException>(() => processes.QueryAsync());
        Check(transport.Terminations.Count == 3 && !transport.Terminations.Last().Elevated && transport.Reads.Count == 2,
            "A changed server must not receive a retry or a read from the former context.");
        Console.WriteLine("Server process permission, administrator probe and termination connection isolation passed.");
    }

    private static async Task RejectAsync<T>(Func<Task> operation) where T : Exception
    {
        try { await operation(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Permission(string permitted) : IAppPermissionManager
    {
        public bool Granted { get; set; }
        public bool IsGranted(AppId id, string permission) =>
            Granted && id.Value == "relaxkonos.taskmanager" && permission == permitted;
        public long Revision;
        public long GetRevision(AppId id, string permission) => Revision;
        public AppPermissionStatus GetUserDecision(AppId id, string permission) => AppPermissionStatus.Undecided;
        public AppPermissionStatus GetStatus(AppId id, string permission) =>
            IsGranted(id, permission) ? AppPermissionStatus.Granted : AppPermissionStatus.Denied;
        public void SetStatus(AppId id, string permission, AppPermissionStatus status) => throw new NotSupportedException();
        public void SetGranted(AppId id, string permission, bool granted) => throw new NotSupportedException();
        public void Clear(AppId id) => throw new NotSupportedException();
    }

    private sealed class ProcessBroker : IHostElevationBroker
    {
        public int Requests { get; private set; }
        public Action? BeforeOperation { get; set; }

        public Task<T> ExecuteAsync<T>(HostElevationCapability capability, string target, Func<Task<T>> operation,
            CancellationToken cancellationToken)
        {
            Check(capability == HostElevationCapability.ProcessManage && target == "host/processes",
                "Process elevation must request the server's process-management grant.");
            Requests++;
            BeforeOperation?.Invoke();
            return operation();
        }

        public Task<bool> RequestGrantAsync(HostElevationCapability capability, string target, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}

public class ProcessTransportFixture : DispatchProxy
{
    internal List<(int Page, int PageSize, bool Elevated)> Reads { get; } = [];
    internal List<(int Id, DateTimeOffset Start)> Icons { get; } = [];
    internal List<(int Id, DateTimeOffset Start, bool Elevated)> Terminations { get; } = [];

    protected override object Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name == nameof(ITaskManagerClient.QueryProcessesAsync))
        {
            Reads.Add(((int)args![0]!, (int)args[1]!, (bool)args[5]!));
            return Task.FromResult(new ProcessPageDto([], 0, DateTimeOffset.UtcNow));
        }
        if (method?.Name == nameof(ITaskManagerClient.KillProcessAsync))
        {
            var elevated = (bool)args![2]!;
            Terminations.Add(((int)args[0]!, (DateTimeOffset)args[1]!, elevated));
            return Task.FromResult(new KillProcessResultDto(elevated, !elevated,
                elevated ? string.Empty : "process.permission_denied", null));
        }
        if (method?.Name == nameof(ITaskManagerClient.GetProcessIconAsync))
        {
            Icons.Add(((int)args![0]!, (DateTimeOffset)args[1]!));
            return Task.FromResult<(byte[] Data, string ContentType)?>(null);
        }
        throw new NotSupportedException(method?.Name);
    }
}

public class PerformanceHistoryFixture : DispatchProxy
{
    internal TaskCompletionSource<IReadOnlyList<PerformanceRealtimeSnapshotDto>> Pending { get; set; } = new();
    internal int Requests { get; private set; }
    internal int Seconds { get; private set; }

    protected override object Invoke(MethodInfo? method, object?[]? args)
    {
        Requests++;
        if (method?.Name != nameof(ITaskManagerClient.GetPerformanceHistoryAsync))
            throw new NotSupportedException(method?.Name);
        Seconds = (int)args![0]!;
        return Pending.Task;
    }
}

public class MonitorSampleFixture : DispatchProxy
{
    public ServerMetricsResult? Next { get; set; }
    public TaskCompletionSource<ServerMetricsResult>? Pending { get; set; }
    public int Reads { get; private set; }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name != nameof(IServerMonitor.GetSnapshotAsync)) throw new NotSupportedException();
        Reads++;
        if (Pending != null) return Pending.Task;
        return Task.FromResult(Next ?? new ServerMetricsResult(AppCapabilityResult.Succeeded,
            new ServerMetricsSnapshot(DateTimeOffset.Now, 10, 1, [10], 100, 10, 90, 10, [],
                [new ServerNetworkMetric("eth0", 1048576, 3145728)], [], 42)));
    }
}

public class MediaLeaseFixture : DispatchProxy
{
    public int Creates { get; private set; }
    public int Revocations { get; private set; }
    public TaskCompletionSource<MediaLeaseDto>? Pending { get; set; }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method?.Name)
        {
            case nameof(IAppCapabilityClient.CreateMediaLeaseAsync):
                Creates++;
                return Pending?.Task ?? Task.FromResult(new MediaLeaseDto($"sample-{Creates}", DateTimeOffset.UtcNow.AddMinutes(2)));
            case nameof(IAppCapabilityClient.RevokeMediaLeaseAsync):
                Revocations++;
                return Task.CompletedTask;
            default: throw new NotSupportedException();
        }
    }
}

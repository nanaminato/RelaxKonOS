using RelaxKonOS.App.Settings.Views;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Settings.Contracts;
using RelaxKonOS.Client.Apps.Settings.ViewModels;
using RelaxKonOS.Client.Apps.Settings.Views;
using RelaxKonOS.Client.Apps.Settings.Views.Pages;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Diagnostics;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.Theming;

internal static class DesktopDeviceSettingsChecks
{
    public static void Run(ShellSettings settings, AppearanceService appearance)
    {
        var directory = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "device-settings");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".json");
        var blocker = path + ".blocked";
        var preferences = new DesktopDevicePreferences(path);
        var reducedMotion = appearance.ReducedMotion;
        var contrast = appearance.HighContrast;
        Application.Current!.Resources.TryGetResource("DesktopInterfaceTransform", null, out var originalTransform);
        using var runtime = new DesktopAccessibilityService(Application.Current!, preferences, appearance);
        try
        {
            var presentation = new SettingsPackagePresentation();
            using var accessibilityPage = new AccessibilityPageViewModel(settings, preferences, presentation);
            var accessibility = (AccessibilityPageContent)accessibilityPage.Content;
            using var dailyPage = new DailySettingsPageViewModel(settings, preferences, presentation);
            var daily = (DailySettingsPageContent)dailyPage.Content;
            Check(!accessibility.ResetAccessibilityCommand.CanExecute(null) && accessibility.SaveStatus == "" &&
                !accessibility.RetrySaveCommand.CanExecute(null), "Default settings offered redundant actions or a false save message.");
            accessibility.InterfaceScale = 150;
            Check(accessibility.ResetAccessibilityCommand.CanExecute(null), "Scale changes did not enable accessibility reset.");
            var developer = new DeveloperModeService(path + ".developer");
            developer.SetEnabled(true);
            var inspectorSession = DispatchProxy.Create<IAuthSession, NetworkInspectorChecks.InspectorSession>();
            using var diagnostics = new NetworkDiagnosticsService(developer, () => inspectorSession);
            using var inspector = new NetworkInspectorView(diagnostics,
                (LocalizationService)RelaxKonOS.Client.App.Services.GetService(typeof(LocalizationService))!);
            var waiting = new ProgressBar { Width = 80, Height = 3, IsIndeterminate = true };
            Avalonia.Automation.AutomationProperties.SetName(waiting, "Loading");
            var transfer = new ProgressBar { Value = 42 };
            var motionWindow = new Window
            {
                Width = 1200, Height = 800,
                Content = new Grid { Children = { inspector, ApplicationDeploymentsWorkspaceChecks.BusyWorkspace(),
                    new RelaxKonOS.App.ImageViewer.ImageViewerView(),
                    new RelaxKonOS.App.ProxyManager.Views.ProxyOverviewView(), waiting, transfer } }
            };
            try
            {
                motionWindow.Show();
                inspector.FindControl<Button>("RecordButton")!.RaiseEvent(
                    new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                var indicators = new[] { "loading-pulse", "runtime-pulse", "rec-dot", "deployment-spin" }
                    .Select(name => motionWindow.GetVisualDescendants().OfType<Control>().First(b => b.Classes.Contains(name)))
                    .ToArray();
                var originalTemplate = waiting.Template;
                var transferTemplate = transfer.Template;
                void CheckMotion(bool enabled)
                {
                    Dispatcher.UIThread.RunJobs();
                    motionWindow.UpdateLayout();
                    var mark = waiting.GetVisualDescendants().OfType<StackPanel>().SingleOrDefault(panel => panel.Name == "StaticWaitMark");
                    Check((enabled ? mark == null && waiting.Template == originalTemplate : mark is { Bounds.Width: > 0 }) &&
                        waiting.IsIndeterminate && Avalonia.Automation.AutomationProperties.GetName(waiting) == "Loading" &&
                        transfer.Value == 42 && transfer.Template == transferTemplate,
                        $"Motion setting updates pending progress without changing measured progress ({enabled}).");
                    Check(indicators.All(b => b.Classes.Contains("motion") == enabled) && indicators[2].Classes.Contains("recording"),
                        $"All four indicators follow looping motion ({enabled}) without stopping recording.");
                    if (!enabled)
                        Check(indicators.All(b => !b.IsAnimating(Visual.OpacityProperty)) &&
                            indicators[3].RenderTransform is RotateTransform rotation && !rotation.IsAnimating(RotateTransform.AngleProperty),
                            "Reduced motion stops opacity and rotation animations.");
                }
                CheckMotion(true);
                accessibility.ReducedMotion = true;
                CheckMotion(false);
                waiting.Value = 65;
                waiting.IsIndeterminate = false;
                Dispatcher.UIThread.RunJobs();
                motionWindow.UpdateLayout();
                Check(waiting.Template == transferTemplate && waiting.Value == 65 &&
                    !waiting.GetVisualDescendants().OfType<StackPanel>().Any(panel => panel.Name == "StaticWaitMark"),
                    "A task reporting its first percentage restores measured progress while motion stays reduced.");
                waiting.IsIndeterminate = true;
                CheckMotion(false);
                accessibility.ReducedMotion = false;
                CheckMotion(true);
                accessibility.ReducedMotion = true;
            }
            finally { motionWindow.Close(); }
            accessibility.HighContrast = true;
            Check(!preferences.SaveFailed && appearance.ReducedMotion && appearance.HighContrast, "Device choices apply immediately");
            Check(Application.Current.Resources.TryGetResource("DesktopInterfaceTransform", null, out var transform)
                && transform is ScaleTransform { ScaleX: 1.5, ScaleY: 1.5 }, "Desktop scale is applied");
            Check(Application.Current.Resources.TryGetResource("TextPrimaryColor", null, out var text) && text is Color color
                && color == Colors.White, "Contrast uses the live resource graph");
            var sshPath = Path.Combine(directory, "ssh-" + Guid.NewGuid().ToString("N") + ".json");
            var sshPreferences = new DesktopDevicePreferences(sshPath);
            using (var sshDailyPage = new DailySettingsPageViewModel(settings, preferences, presentation, sshPreferences))
            {
                var sshDaily = (DailySettingsPageContent)sshDailyPage.Content;
                Check(sshDaily.IsSshDesktop && sshDaily.OpenTerminalOnSshLogin, "SSH terminal autostart defaults to enabled.");
                daily.RestoreTerminals = false;
                Check(!sshDaily.ResetDailySettingsCommand.CanExecute(null) && sshDaily.SaveStatus == "",
                    "SSH reset included an unrelated terminal preference.");
                sshDaily.OpenTerminalOnSshLogin = false;
                Check(sshDaily.ResetDailySettingsCommand.CanExecute(null), "SSH change did not enable reset.");
                Check(!new DesktopDevicePreferences(sshPath).Value.OpenTerminalOnSshLogin && preferences.Value.OpenTerminalOnSshLogin,
                    "Disabling SSH terminal autostart persists independently from device settings.");
                var scopes = new List<PreferenceResetGroup>();
                sshDaily.ConfirmResetAsync = intent =>
                {
                    scopes.Add(intent.Group);
                    Check(intent.Changes.All(field => field.LabelKey != "settings.device.restore"),
                        "SSH preview included server terminal restoration.");
                    return Task.FromResult(intent.Group == PreferenceResetGroup.Daily);
                };
                daily.DoNotDisturb = true;
                sshDaily.ResetDailySettingsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Check(scopes.SequenceEqual([PreferenceResetGroup.Daily, PreferenceResetGroup.SshStartup]) &&
                    !daily.DoNotDisturb && !sshDaily.OpenTerminalOnSshLogin, "Independent SSH confirmation was bypassed.");
                sshDaily.ConfirmResetAsync = intent => Task.FromResult(intent.Group == PreferenceResetGroup.SshStartup &&
                    intent.Changes.Single().LabelKey == "settings.device.ssh_terminal");
                sshDaily.ResetDailySettingsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Check(!daily.RestoreTerminals && !sshDaily.ResetDailySettingsCommand.CanExecute(null) &&
                    sshDaily.OpenTerminalOnSshLogin && new DesktopDevicePreferences(sshPath).Value.OpenTerminalOnSshLogin,
                    "Resetting SSH startup settings restores and persists the default.");
            }
            File.Delete(sshPath);
            daily.RestoreTerminals = false;
            daily.KeepConnectionBarVisible = true;
            preferences.Update(p => p with { PinnedSettings = ["home", "personalization/colors", "personalization/colors", "invalid"] });
            var loaded = new DesktopDevicePreferences(path);
            Check(loaded.Value.InterfaceScale == 150 && loaded.Value.ReducedMotion && loaded.Value.HighContrast
                && !loaded.Value.RestoreTerminals && loaded.Value.KeepConnectionBarVisible
                && loaded.Value.PinnedSettings.SequenceEqual(new[] { "personalization/colors" }), "Persisted choices and route normalization");

            var session = DispatchProxy.Create<IAuthSession, SettingsWindowSession>();
            var auth = (SettingsWindowSession)session;
            auth.State = AuthSessionState.Authenticated;
            using var notifications = new DesktopNotificationService(preferences, session, new SilentDiagnostics());
            notifications.Notify("Test", "Visible"); Dispatcher.UIThread.RunJobs();
            Check(notifications.HasNotification && notifications.IsAutoDismissScheduled, "Notifications enabled");
            notifications.SetReading(true);
            Check(!notifications.IsAutoDismissScheduled, "Reading pauses dismissal");
            notifications.Notify("Next", "Replacement"); Dispatcher.UIThread.RunJobs();
            Check(notifications.Message == "Replacement" && !notifications.IsAutoDismissScheduled,
                "Replacement stays visible while reading");
            notifications.SetReading(false);
            Check(notifications.IsAutoDismissScheduled, "Leaving restarts dismissal");
            notifications.SetReading(true);
            notifications.DismissCommand.Execute(null);
            notifications.SetReading(false);
            Check(!notifications.HasNotification && !notifications.IsAutoDismissScheduled, "Dismiss while reading");
            notifications.Notify("Test", "Visible"); Dispatcher.UIThread.RunJobs();
            Check(notifications.IsAutoDismissScheduled, "New banner starts with its own countdown");
            notifications.SetReading(true);
            daily.DoNotDisturb = true; Dispatcher.UIThread.RunJobs();
            Check(!notifications.HasNotification, "Do not disturb removes existing banner");
            notifications.Notify("Test", "Suppressed"); Dispatcher.UIThread.RunJobs();
            Check(!notifications.HasNotification, "Do not disturb suppresses future banners");
            notifications.Notify("Test", "During quiet time");
            daily.DoNotDisturb = false;
            Dispatcher.UIThread.RunJobs();
            Check(!notifications.HasNotification, "Leaving quiet time does not replay notifications awaiting dispatch.");
            notifications.Notify("Test", "Old workspace"); auth.SwitchWorkspace(); Dispatcher.UIThread.RunJobs();
            Check(!notifications.HasNotification, "Workspace changes invalidate queued notifications");
            daily.NotificationsEnabled = false;
            notifications.Notify("Test", "Disabled"); Dispatcher.UIThread.RunJobs();
            Check(!notifications.HasNotification, "Notification master switch");

            notifications.Notify("Test", "During disabled interval");
            daily.NotificationsEnabled = true;
            Dispatcher.UIThread.RunJobs();
            Check(!notifications.HasNotification, "Re-enabling notifications does not replay a muted message.");
            notifications.Notify("Test", "New message");
            Dispatcher.UIThread.RunJobs();
            Check(notifications.HasNotification && notifications.Message == "New message" && notifications.IsAutoDismissScheduled,
                "Only a fresh notification starts the countdown after re-enabling.");
            daily.NotificationsEnabled = false;
            Dispatcher.UIThread.RunJobs();

            static void CheckFeedback(Window host, string status, bool failed)
            {
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                var page = (UserControl)host.Content!;
                var message = page.FindControl<TextBlock>("SaveFeedback")!;
                Check(message.IsEffectivelyVisible == (status.Length > 0) && (status.Length == 0 || message.Text == status),
                    "Only current device save feedback should occupy layout space.");
                Check(page.FindControl<Button>("RetrySave")!.IsEffectivelyVisible == failed,
                    "Retry is only visible after a failed device save.");
            }

            static void RetryWithKeyboard(Window host, string id, bool succeeds, bool direct = false)
            {
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                var page = (UserControl)host.Content!;
                var setting = SettingsSearchTarget.Find(page, id)!;
                var descriptions = page.GetVisualDescendants().OfType<TextBlock>()
                    .Where(text => text.IsEffectivelyVisible).Select(text => text.Text).ToHashSet();
                foreach (var field in page.GetVisualDescendants().OfType<Control>()
                    .Where(field => field.IsEffectivelyVisible && field is ToggleSwitch or ComboBox))
                {
                    var hint = Avalonia.Automation.AutomationProperties.GetHelpText(field);
                    Check(!string.IsNullOrWhiteSpace(hint) && !hint.StartsWith("settings.") && descriptions.Contains(hint),
                        $"Device setting exposes its visible description: {SettingsSearchTarget.GetId(field)}");
                }
                var retry = page.FindControl<Button>("RetrySave")!;
                Check(page.FindControl<PathIcon>("SaveWarning")!.IsEffectivelyVisible &&
                    retry.TranslatePoint(new Point(retry.Bounds.Width, 0), host)!.Value.X <= host.Bounds.Width &&
                    (direct || setting.Focus(NavigationMethod.Tab)) && retry.Focus(NavigationMethod.Tab), "Save recovery remains accessible.");
                var output = Directory.CreateDirectory(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "device-retry"));
                using var frame = host.CaptureRenderedFrame() ?? throw new Exception("Missing retry feedback frame.");
                frame.Save(Path.Combine(output.FullName, id + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs();
                Check(succeeds ? setting.IsFocused && !retry.IsVisible : retry.IsFocused && retry.IsVisible,
                    $"Unexpected retry focus for {id}, success={succeeds}, focused={host.FocusManager?.GetFocusedElement()}.");
            }

            var window = new Window { Width = 640, Height = 480, Content = new AccessibilityPageView { DataContext = accessibility } };
            window.Show(); Dispatcher.UIThread.RunJobs();
            try
            {
                CheckFeedback(window, "", false);
                Check(SettingsSearchTarget.Find(window, "client.interfaceScale") is not null
                    && SettingsSearchTarget.Find(window, "client.reducedMotion") is not null
                    && SettingsSearchTarget.Find(window, "client.highContrast") is not null, "Accessibility controls and search targets");
                window.Content = new DailySettingsPageView { DataContext = daily }; Dispatcher.UIThread.RunJobs();
                CheckFeedback(window, "", false);
                Check(SettingsSearchTarget.Find(window, "client.notifications") is not null
                    && SettingsSearchTarget.Find(window, "client.restoreTerminals") is not null, "Daily settings controls and search targets");
            }
            finally { window.Close(); }
            var beforeCancel = File.ReadAllBytes(path);
            accessibility.ConfirmResetAsync = _ => Task.FromResult(false);
            accessibility.ResetAccessibilityCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(beforeCancel.SequenceEqual(File.ReadAllBytes(path)), "Cancellation changed preferences.");
            var decision = new TaskCompletionSource<bool>();
            accessibility.ConfirmResetAsync = _ => decision.Task;
            var pending = accessibility.ResetAccessibilityCommand.ExecuteAsync(null);
            accessibility.InterfaceScale = 175;
            accessibility.InterfaceScale = 150;
            decision.SetResult(true);
            Dispatcher.UIThread.RunJobs();
            pending.GetAwaiter().GetResult();
            Check(preferences.Value.InterfaceScale == 150 && preferences.Value.HighContrast,
                "A stale reset applied after intervening edits.");
            accessibility.ConfirmResetAsync = intent =>
            {
                Check(intent.Group == PreferenceResetGroup.Accessibility && intent.Revision == preferences.Revision &&
                    intent.Changes.Count == 3 && intent.Changes[0] == new PreferenceResetChange("settings.device.scale", "150%", "100%"),
                    "Accessibility preview did not describe the selected fields.");
                return Task.FromResult(true);
            };
            accessibility.ResetAccessibilityCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(preferences.Value.InterfaceScale == 100 && !appearance.HighContrast && !appearance.ReducedMotion
                && !preferences.Value.RestoreTerminals, "Accessibility reset leaves startup settings alone");
            Check(!accessibility.ResetAccessibilityCommand.CanExecute(null), "Reset stayed enabled at default values.");
            daily.ConfirmResetAsync = intent => Task.FromResult(intent.Group == PreferenceResetGroup.Daily &&
                intent.Changes.All(field => field.LabelKey is "settings.device.notifications" or "settings.device.dnd"
                    or "settings.device.restore" or "settings.device.connection_bar"));
            daily.ResetDailySettingsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(preferences.Value.RestoreTerminals && preferences.Value.NotificationsEnabled && !preferences.Value.DoNotDisturb
                && !preferences.Value.KeepConnectionBarVisible && preferences.Value.PinnedSettings.Length == 1, "Daily reset leaves pins alone");

            File.WriteAllText(blocker, "not a directory");
            var failed = new DesktopDevicePreferences(Path.Combine(blocker, "prefs.json"));
            failed.Update(p => p with { InterfaceScale = 125 });
            Check(failed.SaveFailed && failed.Value.InterfaceScale == 125, "Failed persistence preserves live choices and exposes retry");
            using var recoveryPage = new AccessibilityPageViewModel(settings, failed, presentation);
            var recovery = (AccessibilityPageContent)recoveryPage.Content;
            var recoveryHost = new Window { Width = 320, Height = 700, Content = new AccessibilityPageView { DataContext = recovery } };
            recoveryHost.Show();
            CheckFeedback(recoveryHost, recovery.SaveStatus, true);
            Check(recovery.RetrySaveCommand.CanExecute(null) && recovery.SaveStatus.Length > 0, "Failed save has no retry action.");
            RetryWithKeyboard(recoveryHost, "client.interfaceScale", false);
            Check(recovery.SaveFailed && recovery.InterfaceScale == 125, "Failed retry discarded the selected scale.");
            using var failedDaily = new DailySettingsPageViewModel(settings, preferences, presentation, failed);
            var retry = (DailySettingsPageContent)failedDaily.Content;
            recoveryHost.Content = new DailySettingsPageView { DataContext = retry };
            retry.OpenTerminalOnSshLogin = false;
            Check(retry.RetrySaveCommand.CanExecute(null) && retry.SaveStatus.Length > 0, "SSH save failure is missing.");
            File.Delete(blocker);
            CheckFeedback(recoveryHost, retry.SaveStatus, true);
            var deviceWrites = 0;
            preferences.PropertyChanged += (_, _) => deviceWrites++;
            RetryWithKeyboard(recoveryHost, "client.sshTerminal", true);
            CheckFeedback(recoveryHost, retry.SaveStatus, false);
            recoveryHost.Content = new AccessibilityPageView { DataContext = recovery };
            Check(deviceWrites == 0 && !retry.RetrySaveCommand.CanExecute(null) && retry.SaveStatus.Length > 0 &&
                !new DesktopDevicePreferences(Path.Combine(blocker, "prefs.json")).Value.OpenTerminalOnSshLogin,
                "SSH retry did not isolate the failed preference store.");
            File.Delete(Path.Combine(blocker, "prefs.json"));
            Directory.Delete(blocker);
            File.WriteAllText(blocker, "not a directory");
            // A fresh store may retry creation. The previous store observed a file that was deleted.
            var fresh = new DesktopDevicePreferences(Path.Combine(blocker, "prefs.json"));
            using var freshPage = new AccessibilityPageViewModel(settings, fresh, presentation);
            recovery = (AccessibilityPageContent)freshPage.Content;
            recoveryHost.Content = new AccessibilityPageView { DataContext = recovery };
            recovery.InterfaceScale = 150;
            recovery.InterfaceScale = 125;
            File.Delete(blocker);
            RetryWithKeyboard(recoveryHost, "client.interfaceScale", true, direct: true);
            CheckFeedback(recoveryHost, recovery.SaveStatus, false);
            var saved = Path.Combine(blocker, "prefs.json");
            Check(!recovery.RetrySaveCommand.CanExecute(null) && recovery.SaveStatus.Length > 0 &&
                new DesktopDevicePreferences(saved).Value.InterfaceScale == 125, "Successful retry did not persist the selected scale.");
            recovery.HighContrast = true;
            CheckFeedback(recoveryHost, "", false);
            recoveryHost.Close();
            Check(recovery.SaveStatus == "", "A later edit retained the retry confirmation.");
            var stale = new DesktopDevicePreferences(path);
            preferences.Update(p => p with { ReducedMotion = true });
            var newer = File.ReadAllText(path);
            stale.Update(p => p with { HighContrast = true });
            stale.Save();
            Check(stale.WriteBlocked && !stale.Value.HighContrast && File.ReadAllText(path) == newer,
                "Stale device preferences applied a rejected change or overwrote another writer.");
            using var closing = new AccessibilityPageViewModel(settings, preferences, presentation);
            var closingPage = (AccessibilityPageContent)closing.Content;
            var approval = new TaskCompletionSource<bool>();
            closingPage.ConfirmResetAsync = _ => approval.Task;
            var late = closingPage.ResetAccessibilityCommand.ExecuteAsync(null);
            closing.Dispose();
            approval.SetResult(true);
            Dispatcher.UIThread.RunJobs();
            late.GetAwaiter().GetResult();
            Check(preferences.Value.ReducedMotion && File.ReadAllText(path) == newer, "Closed settings page applied a late reset.");
            File.Delete(path);
            preferences.Update(p => p with { InterfaceScale = 150 });
            Check(preferences.WriteBlocked && !File.Exists(path), "A deleted preference file was silently recreated.");
            foreach (var invalid in new[] { "null", "{ invalid", "{\"InterfaceScale\":-1}", "{\"Unknown\":true}" })
            {
                File.WriteAllText(path, invalid);
                var broken = new DesktopDevicePreferences(path);
                broken.Update(p => p with { InterfaceScale = 125 });
                broken.Save();
                Check(broken.WriteBlocked && File.ReadAllText(path) == invalid, "A damaged document was silently replaced.");
            }
            File.WriteAllText(path, "{ invalid");
            Check(new DesktopDevicePreferences(path).Value.InterfaceScale == 100, "Malformed local preference file uses defaults");
            Console.WriteLine("PASS: Device preference persistence, accessibility resources, grouped reset, notification suppression and search targets.");
        }
        finally
        {
            appearance.SetAccessibility(reducedMotion, contrast);
            Application.Current.Resources["DesktopInterfaceTransform"] = originalTransform ?? new ScaleTransform(1, 1);
            File.Delete(path);
            if (Directory.Exists(blocker))
            {
                File.Delete(Path.Combine(blocker, "prefs.json"));
                Directory.Delete(blocker);
            }
            else File.Delete(blocker);
        }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private sealed class SilentDiagnostics : IAppActivationDiagnostics { public void Record(string message) { } }
}

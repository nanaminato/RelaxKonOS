using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using System.Runtime.InteropServices;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.VirtualSystemDrive;
using RelaxKonOS.Runtime;
using RelaxKonOS.Client.Services.SystemUi;
using RelaxKonOS.Client.Views;
using RelaxKonOS.Protocol.Workspace.SystemStyles;
using RelaxKonOS.UI.Themes.SystemStyle;
using RelaxKonOS.WindowManager;
using ShapePath = Avalonia.Controls.Shapes.Path;
using WindowManagerService = RelaxKonOS.WindowManager.WindowManager;

/// <summary>
/// The host's *own* caption - the outer desktop window's minimize / maximize-restore / close cluster,
/// which is not a managed application caption and had never been rendered by a check.
///
/// It is drawn by hand (the host declares WindowDecorations="None"), and it used to draw three
/// characters: U+2212, U+2750 and U+00D7, with a hand-tuned FontSize on the restore mark because the
/// character was optically smaller than the other two. U+2750 is absent from Segoe UI, so which glyph
/// a user saw depended on their installed fonts. These assertions hold the host caption to the same
/// contract as a managed one: the mark is the style's geometry, its box is the style's mark box, its
/// stroke is the platform hairline, and what it announces follows the window's real state rather than
/// the last click.
/// </summary>
internal static class HostTitleBarChecks
{
    public static void Run(ShellSettings settings, LocalizationService localization)
    {
        var original = settings.ToPreferences();
        var previousServices = RelaxKonOS.Client.App.Services;
        var windows = new WindowManagerService();
        using var overview = new WindowOverviewController(windows);
        using var coordinator = new SystemUiCoordinator(windows, overview);
        var shellSettings = new ShellSettings(null!);
        var drive = new VirtualSystemDrive(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "host-drive"));
        var factory = new RelaxKonOS.Example.Windows11DesktopShell.Windows11ShellFactory();
        RelaxKonOS.Shell.IDesktopShell? activated = null;
        var attempts = 0;
        using var services = new ServiceCollection()
            .AddSingleton(localization)
            .AddSingleton(new DesktopDevicePreferences(
                Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "desktop-device.json")))
            .AddSingleton<RelaxKonOS.AppSDK.IAppActivationDiagnostics, UriSchemeRoutingDiagnostics>()
            .AddSingleton(System.Reflection.DispatchProxy.Create<
                RelaxKonOS.Client.Services.Auth.IAuthSession, DisconnectSessionProxy>())
            .AddSingleton<DesktopNotificationService>()
            .AddSingleton(coordinator)
            .AddSingleton(sp =>
            {
                var packages = new DeveloperPackageManager(new ApplicationManager(windows, sp), null!, windows,
                    new RoappCatalogChecks.Permissions(), new RoappCatalogChecks.Diagnostics(), drive);
                var catalog = new ShellCatalog(packages, localization);
                var factories = (Dictionary<string, Func<RelaxKonOS.Shell.IDesktopShell>>)typeof(ShellCatalog)
                    .GetField("_factories", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(catalog)!;
                factories.Add(factory.Descriptor.Id, () => ++attempts <= 2
                    ? throw new InvalidOperationException("Synthetic activation failure")
                    : activated = factory.Create());
                return new ShellRuntime(catalog, windows, shellSettings,
                    new ShellPreferenceStore(drive), null!, coordinator);
            })
            .BuildServiceProvider();
        typeof(RelaxKonOS.Client.App).GetProperty(nameof(RelaxKonOS.Client.App.Services))!.SetValue(null, services);

        var window = new MainWindow { Width = 1200, Height = 800 };
        try
        {
            window.Show();
            window.WindowState = WindowState.Normal;
            Pump();

            var runtime = services.GetRequiredService<ShellRuntime>();
            var shellHost = Control<ContentControl>(window, "ShellHost");
            typeof(ShellRuntime).GetField("_host", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(runtime, shellHost);
            var prior = shellSettings.ShellSelection;
            var failure = Control<Border>(window, "ShellFailure");
            var dismiss = Control<Button>(window, "DismissShellFailureButton");
            var existing = new TextBox();
            shellHost.Content = existing;
            Pump();
            var notifications = services.GetRequiredService<DesktopNotificationService>();
            var banner = Control<Border>(window, "NotificationBanner");
            foreach (var key in new[] { Key.Escape, Key.Enter })
            {
                Check(existing.Focus(), "The editor accepts focus before the notification.");
                notifications.Notify("Automation", "Finished");
                Pump();
                Check(existing.IsFocused && banner.IsVisible, "Notifications do not interrupt editing.");
                var closeBanner = Control<Button>(window, "DismissBannerButton");
                window.MouseMove(closeBanner.TranslatePoint(new Point(8, 8), window)!.Value);
                Pump();
                Check(!notifications.IsAutoDismissScheduled, "Hover pauses the countdown.");
                Check(closeBanner.Focus(NavigationMethod.Tab), "Keyboard reaches the notification.");
                window.MouseMove(new Point(80, 120));
                Pump();
                Check(!notifications.IsAutoDismissScheduled, "Keyboard focus keeps the banner open after pointer exit.");
                Check(existing.Focus() && notifications.IsAutoDismissScheduled, "Leaving with both inputs resumes dismissal.");
                Check(closeBanner.Focus(NavigationMethod.Tab), "Keyboard returns to the notification.");
                var physical = key == Key.Escape ? PhysicalKey.Escape : PhysicalKey.Enter;
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
                Pump();
                Check(!banner.IsVisible && existing.IsFocused, $"{key} dismisses and returns focus to the editor.");
            }
            window.Width = 800;
            window.Height = 520;
            var device = services.GetRequiredService<DesktopDevicePreferences>();
            foreach (var mute in new[] { true, false })
            {
                notifications.Notify("Automation", "Reading");
                Pump();
                Check(Control<Button>(window, "DismissBannerButton").Focus(NavigationMethod.Tab),
                    "Focus the notification before changing delivery settings.");
                device.Update(value => value with { DoNotDisturb = mute, NotificationsEnabled = mute });
                Pump();
                Check(existing.IsFocused && !banner.IsVisible && !notifications.IsAutoDismissScheduled,
                    "Muting a focused notification restores the editor and stops the countdown.");
                device.Update(value => value with { DoNotDisturb = false, NotificationsEnabled = true });
            }
            var longMessage = string.Join("\n", Enumerable.Range(1, 80).Select(i => $"Step {i} · 操作记录"));
            var longTitle = "Automation · " + new string('長', 100);
            notifications.Notify(longTitle, longMessage);
            Pump();
            var body = Control<SelectableTextBlock>(window, "NotificationMessage");
            var noticeScroll = Control<ScrollViewer>(window, "NotificationScroll");
            var noticeClose = Control<Button>(window, "DismissBannerButton");
            var heading = Control<TextBlock>(window, "NotificationTitle");
            var titlePosition = heading.TranslatePoint(default, window);
            Check(heading.TextLayout.TextLines.Count <= 2 && Equals(ToolTip.GetTip(heading), longTitle),
                "The notification preserves the complete title behind its compact heading.");
            var closePosition = noticeClose.TranslatePoint(default, window)!.Value;
            Check(existing.IsFocused && noticeScroll.Extent.Height > noticeScroll.Viewport.Height &&
                closePosition.Y + noticeClose.Bounds.Height <= window.ClientSize.Height &&
                banner.TranslatePoint(default, window)!.Value.Y > 0 && body.Text == longMessage,
                "A long notification leaves its complete message and dismiss action accessible.");
            noticeClose.Focus(NavigationMethod.Tab);
            void ReadNotice(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
                Pump();
            }
            ReadNotice(Key.PageDown, PhysicalKey.PageDown);
            Check(noticeScroll.Offset.Y > 0 && !notifications.IsAutoDismissScheduled, "Reading pauses dismissal.");
            ReadNotice(Key.End, PhysicalKey.End);
            Check(noticeScroll.Offset.Y + noticeScroll.Viewport.Height >= noticeScroll.Extent.Height - 1 &&
                heading.TranslatePoint(default, window) == titlePosition &&
                noticeClose.TranslatePoint(default, window) == closePosition, "End reveals the last line without moving Dismiss.");
            var preview = Directory.CreateDirectory(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "notifications"));
            Capture(window, Path.Combine(preview.FullName, "long-message.png"));
            body.SelectAll();
            Check(body.SelectedText == longMessage, "The full notification text can be selected.");
            notifications.Notify(longTitle, "Updated\n" + longMessage);
            Pump();
            Check(string.IsNullOrEmpty(body.SelectedText) && noticeScroll.Offset.Y == 0 && noticeClose.IsFocused && !notifications.IsAutoDismissScheduled,
                "Replacing a notification resets reading position without losing keyboard focus.");
            ReadNotice(Key.Escape, PhysicalKey.Escape);
            Check(!banner.IsVisible && existing.IsFocused, "Escape from a long notification returns to the editor.");
            window.Width = 1200;
            window.Height = 800;
            Pump();
            for (var attempt = 0; attempt < 2; attempt++)
            {
                Check(!runtime.SelectDesktopStyleAsync(factory.Descriptor.Id).GetAwaiter().GetResult(),
                    "An unavailable shell reports a failed activation.");
                Pump();
                Check(failure.IsVisible && shellSettings.ShellSelection == prior && shellHost.Content == existing,
                    "A failed switch retains desktop content and preference, and a retry reports failure again.");
                if (attempt != 0) continue;
                dismiss.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Check(!failure.IsVisible, "The desktop switch error can be dismissed.");
            }
            var loading = Control<Border>(window, "DesktopLoadingOverlay");
            var disconnecting = Control<Border>(window, "DisconnectingOverlay");
            loading.IsVisible = true;
            Pump();
            Check(RelaxKonOS.UI.NativeSurfaceLayer.GetHostOverlayOpen(shellHost),
                "Loading covers native desktop content.");
            disconnecting.IsVisible = true;
            loading.IsVisible = false;
            Pump();
            Check(RelaxKonOS.UI.NativeSurfaceLayer.GetHostOverlayOpen(shellHost),
                "Disconnecting still covers native content after loading ends.");
            disconnecting.IsVisible = false;
            Pump();
            Check(!RelaxKonOS.UI.NativeSurfaceLayer.GetHostOverlayOpen(shellHost),
                "Dismissing the final blocking overlay releases native content.");
            var retry = Control<Button>(window, "RetryShellButton");
            Check(retry.Focus(NavigationMethod.Tab), "Retry can receive keyboard focus.");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            while (!retry.IsEnabled && timeout.Elapsed < TimeSpan.FromSeconds(5)) { Pump(); Thread.Sleep(5); }
            Check(retry.IsEnabled && !failure.IsVisible && runtime.FailedShellId is null && attempts == 3 &&
                shellHost.Content == activated?.View && shellSettings.SelectedShellId == factory.Descriptor.Id,
                "A successful retry activates Windows 11, commits the selection and clears the failure.");
            var editors = Enumerable.Range(0, 3).Select(_ => new TextBox { Text = "draft" }).ToArray();
            for (var index = 0; index < editors.Length; index++)
                windows.Create(new WindowCreateOptions(new RelaxKonOS.Core.Applications.AppId("preview.tests"),
                    $"Overview {index}", editors[index]));
            coordinator.ShowOverview();
            Pump();
            Check(coordinator.Cards.Count == 3, "Task view lists three open windows.");
            foreach (var (key, physical) in new[] { (Key.Space, PhysicalKey.Space), (Key.Delete, PhysicalKey.Delete) })
            {
                window.KeyTextInput("Overview");
                window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
                window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
                Check(coordinator.IsQuerySelected, "The host selects the overview query.");
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
                Pump();
                Check(coordinator.IsOverviewVisible && !coordinator.IsSearching && coordinator.Cards.Count == 3,
                    $"Holding {key} after clearing the selected query cannot activate or close a window.");
            }
            void PressDelete()
            {
                window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
                Pump();
            }
            PressDelete();
            Check(coordinator.Cards.Count == 2, "Delete closes the selected window.");
            PressDelete();
            Check(coordinator.Cards.Count == 2, "Holding Delete must not close the adjacent window.");
            window.KeyRelease(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            PressDelete();
            Check(coordinator.Cards.Count == 1, "A new Delete press can close the next window.");
            coordinator.HideOverview();
            Pump();
            var survivor = (TextBox)windows.Windows.Single().View.Content!;
            Check(survivor.Focus(), "The surviving editor accepts keyboard input.");
            survivor.SelectAll();
            PressDelete();
            Check(survivor.Text == "draft", "Held Delete cannot erase text after task view closes.");
            window.KeyRelease(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            PressDelete();
            window.KeyRelease(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            Check(string.IsNullOrEmpty(survivor.Text), "Releasing Delete restores normal editor input.");
            foreach (var (key, physical) in new[] { (Key.Enter, PhysicalKey.Enter), (Key.Space, PhysicalKey.Space) })
            {
                var received = 0;
                void Count(object? sender, KeyEventArgs args)
                {
                    if (args.Key == key) received++;
                }
                survivor.AddHandler(InputElement.KeyDownEvent, Count, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                survivor.AddHandler(InputElement.KeyUpEvent, Count, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                coordinator.ShowOverview();
                Pump();
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                Pump();
                Check(!coordinator.IsOverviewVisible && survivor.Focus(), $"{key} activates the selected window.");
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
                Check(received == 0, $"Holding {key} through activation must not send input to the document.");
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
                Check(received > 0, $"A new {key} press reaches the document.");
                survivor.RemoveHandler(InputElement.KeyDownEvent, Count);
                survivor.RemoveHandler(InputElement.KeyUpEvent, Count);
            }
            windows.ForceClose(windows.Windows.Single());
            Pump();
            loading.IsVisible = true;
            runtime.DetachHostAsync(shellHost).GetAwaiter().GetResult();
            activated!.DisposeAsync().GetAwaiter().GetResult();
            Console.WriteLine("PASS: desktop style activation failure, dismissal, repeated failure and successful retry.");
            var minimize = Control<Button>(window, "MinimizeButton");
            var maximize = Control<Button>(window, "MaximizeButton");
            var close = Control<Button>(window, "CloseButton");
            var root = window.FindControl<Grid>("Root")!;
            var host = window;

            // The host opens maximized (the markup says so), so its caption must already offer the
            // restore action before anything has been clicked. A caption that only corrected itself
            // on its own click would advertise the wrong action for the window's whole first life.
            window.WindowState = WindowState.Maximized;
            Pump();
            Check(AutomationProperties.GetName(maximize) == localization.Get("common.restore", "Restore"),
                $"A maximized host caption announces '{AutomationProperties.GetName(maximize)}', expected restore.");
            Check(VisibleMark(maximize) is { } maximizedMark
                  && ReferenceEquals(maximizedMark, window.FindResource(SystemStyleDerivedKeys.WindowCaptionRestoreGlyph)),
                "A maximized host caption does not draw the restore mark.");
            window.WindowState = WindowState.Normal;
            Pump();

            // The three marks, per style, measured off a rendered frame.
            var output = Path.Combine(AppContext.BaseDirectory, "preview-qa", "host-titlebar");
            Directory.CreateDirectory(output);

            foreach (var styleId in new[] { SystemStyleIds.WindowsLike, SystemStyleIds.MacOsLike, SystemStyleIds.UbuntuLike })
            {
                settings.SystemStyleId = styleId;
                Pump();

                BuiltInSystemStyles.TryGet(styleId, out var profile);
                var tokens = profile.ResolveTokens(dark: false);
                var glyphBox = tokens["WindowCaptionGlyphSize"];
                var controlWidth = tokens["WindowControlWidth"];
                var titleBarHeight = tokens["WindowTitleBarHeight"];

                // A mark is never text: that is the whole point of the change, and a stray TextBlock
                // would silently reintroduce a font-dependent mark.
                var marks = WindowCaptionMarks.All.Select(entry => window.FindResource(entry.Key)).ToArray();
                foreach (var button in new[] { minimize, maximize, close })
                {
                    Check(!button.GetVisualDescendants().OfType<TextBlock>().Any(),
                        $"{styleId}: the host caption's {button.Name} still draws its mark from text.");
                    var painted = button.GetVisualDescendants().OfType<ShapePath>().ToArray();
                    Check(painted.Length > 0, $"{styleId}: the host caption's {button.Name} paints no mark.");
                    Check(painted.All(mark => marks.Any(resource => ReferenceEquals(resource, mark.Data))),
                        $"{styleId}: the host caption's {button.Name} does not paint one of the style's marks.");
                    Check(painted.All(mark => Math.Abs(mark.StrokeThickness - 1) < 0.01),
                        $"{styleId}: the host caption strokes its mark at {painted[0].StrokeThickness}px, "
                        + "expected the platform's hairline.");
                    Check(painted.All(mark => Math.Abs(mark.Width - glyphBox) < 0.01 && Math.Abs(mark.Height - glyphBox) < 0.01),
                        $"{styleId}: the host caption's {button.Name} is not drawn in the style's {glyphBox}px box.");
                }

                // The host's caption is sized by the style's own window chrome, not by the
                // desktop bar's numbers: it is the outer window, but its buttons are window buttons.
                Check(new[] { minimize, maximize, close }.All(button =>
                          Math.Abs(button.Bounds.Width - controlWidth) < 0.5
                          && Math.Abs(button.Bounds.Height - titleBarHeight) < 0.5),
                    $"{styleId}: the host caption buttons are not {controlWidth}x{titleBarHeight} "
                    + $"({close.Bounds.Width}x{close.Bounds.Height}).");
                Check(maximize.GetVisualDescendants().OfType<ShapePath>().Count(mark => mark.IsVisible) == 1,
                    $"{styleId}: the host's maximize button does not offer exactly one of its two marks.");

                var background = ((ISolidColorBrush)window.FindResource("SurfaceRaisedBrush")!).Color;
                var whitespace = (controlWidth - glyphBox) / 2;
                foreach (var (button, expected, slack) in new[]
                         {
                             // A hairline and an outline are grid-aligned and land on whole pixels,
                             // so any half-pixel offset would smear them into two grey rows; only the
                             // diagonal cross is antialiased by nature. Hence per-mark slack.
                             (minimize, new PixelSize((int)glyphBox, 1), 0),
                             (maximize, new PixelSize((int)glyphBox, (int)glyphBox), 0),
                             (close, new PixelSize((int)glyphBox, (int)glyphBox), 1),
                         })
                {
                    var ink = InkBox(host, button, background);
                    Check(ink is not null, $"{styleId}: the host caption's {button.Name} drew no mark.");
                    var centreX = ink!.Value.X + ink.Value.Width / 2.0;
                    var centreY = ink.Value.Y + ink.Value.Height / 2.0;
                    Check(Math.Abs(centreX - (LeftEdge(button, host) + button.Bounds.Width / 2)) <= 1
                          && Math.Abs(centreY - (TopEdge(button, host) + button.Bounds.Height / 2)) <= 1,
                        $"{styleId}: the host caption's {button.Name} mark is off the button's centre line.");
                    Check(Math.Abs(ink.Value.Width - expected.Width) <= slack
                          && Math.Abs(ink.Value.Height - expected.Height) <= slack,
                        $"{styleId}: the host caption's {button.Name} mark measures "
                        + $"{ink.Value.Width}x{ink.Value.Height}, expected the style's "
                        + $"{expected.Width}x{expected.Height} in a {glyphBox}px box.");
                    // The whitespace around the mark is a consequence, not a number: it is whatever
                    // the style's button has left once the style's mark box sits on its centre line.
                    Check(Math.Abs(ink.Value.X - (LeftEdge(button, host) + whitespace)) <= 1,
                        $"{styleId}: the host caption's {button.Name} leaves "
                        + $"{ink.Value.X - LeftEdge(button, host)}px of whitespace, expected the platform's {whitespace}.");
                }

                // Nothing about the caption may be announced as a symbol, and the two actions a
                // single button offers must each carry their own name.
                Check(AutomationProperties.GetName(minimize) == localization.Get("common.minimize", "Minimize")
                      && AutomationProperties.GetName(close) == localization.Get("common.close", "Close"),
                    $"{styleId}: the host caption announces '{AutomationProperties.GetName(minimize)}' / "
                    + $"'{AutomationProperties.GetName(close)}' instead of its two action names.");
                Check(AutomationProperties.GetName(maximize) == localization.Get("common.maximize", "Maximize"),
                    $"{styleId}: a restored host caption announces '{AutomationProperties.GetName(maximize)}', "
                    + "expected maximize.");

                Capture(host, Path.Combine(output, $"host-titlebar-{styleId}.png"));

                window.WindowState = WindowState.Maximized;
                Pump();
                Check(AutomationProperties.GetName(maximize) == localization.Get("common.restore", "Restore"),
                    $"{styleId}: a maximized host caption announces '{AutomationProperties.GetName(maximize)}', "
                    + "expected restore.");
                Check(VisibleMark(maximize) is { } shown
                      && ReferenceEquals(shown, window.FindResource(SystemStyleDerivedKeys.WindowCaptionRestoreGlyph)),
                    $"{styleId}: a maximized host caption still draws the maximize mark.");

                // Entering and leaving full screen must not desynchronise the caption: the state it
                // keys off is the window's, and full screen is one of the values it can take.
                SetFullScreen(window, true);
                Pump();
                Check(root.Classes.Contains("host-full-screen") && Math.Abs(root.Margin.Top) < 0.01,
                    $"{styleId}: the host still reserves {root.Margin.Top}px of title bar in full screen.");
                SetFullScreen(window, false);
                Pump();
                Check(!root.Classes.Contains("host-full-screen"),
                    $"{styleId}: leaving full screen did not give the title bar its reservation back.");
                Check(Math.Abs(root.Margin.Top - titleBarHeight) < 0.01,
                    $"{styleId}: the desktop reserves {root.Margin.Top}px below the host title bar after a "
                    + $"full-screen round trip, expected the style's {titleBarHeight}.");
                Check(AutomationProperties.GetName(maximize) == localization.Get("common.restore", "Restore")
                      && VisibleMark(maximize) is { } afterFullScreen
                      && ReferenceEquals(afterFullScreen, window.FindResource(SystemStyleDerivedKeys.WindowCaptionRestoreGlyph)),
                    $"{styleId}: a full-screen round trip left the host caption in its maximize form.");

                window.WindowState = WindowState.Normal;
                Pump();
            }

            var bar = Control<Border>(window, "ConnectionBar");
            var info = Control<Border>(window, "ConnectionInfo");
            var full = Control<Button>(window, "FullScreenButton");
            var title = Control<Border>(window, "WindowTitleBar");
            var editor = new TextBox();
            shellHost.Content = editor;
            window.WindowState = WindowState.FullScreen;
            Pump();
            Check(!title.IsVisible && root.Classes.Contains("host-full-screen") &&
                AutomationProperties.GetName(full) == localization.Get("shell.full_screen.exit", "Exit full screen"),
                "Native full-screen entry synchronizes the host and action name.");
            var handled = false;
            editor.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape && !handled) handled = e.Handled = true;
            };
            void Escape()
            {
                editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                Pump();
            }
            Escape();
            Check(handled && window.WindowState == WindowState.FullScreen, "The active application gets Escape before the host.");
            var infoButton = Control<Button>(window, "InfoButton");
            void SwitchPane(Control source, KeyModifiers modifiers = KeyModifiers.None)
            {
                source.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F6, KeyModifiers = modifiers });
                Pump();
            }
            editor.Focus();
            typeof(MainWindow).GetField("_isPinned", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, false);
            void HideBar() => typeof(MainWindow).GetMethod("HideConnectionBar", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
            HideBar();
            Check(!bar.IsVisible, "Unpinned chrome hides while editing.");
            SwitchPane(editor);
            Check(bar.IsVisible && infoButton.IsFocused, "F6 reveals the hidden connection bar.");
            HideBar();
            Check(bar.IsVisible && infoButton.IsFocused, "Auto-hide preserves keyboard navigation.");
            SwitchPane(infoButton);
            Check(editor.IsFocused, "F6 returns to the desktop editor.");
            SwitchPane(editor, KeyModifiers.Shift);
            Check(infoButton.IsFocused, "Shift+F6 reaches the connection bar.");
            var replacement = new TextBox();
            shellHost.Content = new StackPanel
            {
                Children = { new Button { IsEnabled = false }, new TextBox { IsVisible = false }, replacement }
            };
            Pump();
            SwitchPane(infoButton, KeyModifiers.Shift);
            Check(replacement.IsFocused, "Shift+F6 skips unavailable controls after the editor is replaced.");
            SwitchPane(replacement);
            shellHost.Content = editor;
            Pump();
            SwitchPane(infoButton);
            Check(editor.IsFocused, "F6 finds the restored editor after a second refresh.");
            var infoClose = Control<Button>(window, "CloseConnectionInfo");
            void Click(Button button)
            {
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Pump();
            }
            Click(infoButton);
            Check(infoClose.IsFocused && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(infoClose)),
                "Connection details focus their named close action.");
            var copyStatus = Control<TextBlock>(window, "ConnectionCopyStatus");
            foreach (var field in new[] { "Server", "User", "Workspace" })
            {
                var value = field + "-長い名前-" + new string('x', 95);
                Control<SelectableTextBlock>(window, "Connection" + field + "Value").SetCurrentValue(TextBlock.TextProperty, value);
                Pump();
                Check(!copyStatus.IsVisible && string.IsNullOrEmpty(copyStatus.Text),
                    "Changing connection details clears the old clipboard receipt.");
                var copy = Control<Button>(window, "CopyConnection" + field);
                Check(copy.Focus(NavigationMethod.Tab) && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(copy)),
                    "Copy action must be named and keyboard accessible.");
                Click(copy);
                Check(window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == value &&
                    copyStatus.IsVisible && copy.IsFocused &&
                    copyStatus.Text == localization.Get("shell.connection.copied_" + field.ToLowerInvariant(), ""),
                    "Copy must identify the field, preserve its complete value and keep keyboard focus.");
            }
            var copyServer = Control<Button>(window, "CopyConnectionServer");
            var previousLanguage = localization.CurrentLanguage;
            var setLanguage = typeof(LocalizationService).GetMethod("SetLanguage",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            try
            {
                foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
                {
                    var changedLanguage = localization.CurrentLanguage != language;
                    setLanguage.Invoke(localization, [language]);
                    Pump();
                    if (changedLanguage) Check(!copyStatus.IsVisible, "Language change clears earlier copy feedback.");
                    Click(copyServer);
                    Check(copyStatus.IsVisible && copyStatus.Text == localization.Get("shell.connection.copied_server", "") &&
                        !string.IsNullOrWhiteSpace(copyStatus.Text), "Server copy feedback follows " + language);
                }
            }
            finally { setLanguage.Invoke(localization, [previousLanguage]); Pump(); }
            Click(copyServer);
            var unavailable = Control<Button>(window, "CopyConnectionUser");
            unavailable.SetCurrentValue(InputElement.IsEnabledProperty, false);
            Pump();
            Click(unavailable);
            Check(!copyStatus.IsVisible && window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == (string)copyServer.Tag!,
                "A disabled copy action cannot overwrite the clipboard with an unavailable value.");
            unavailable.SetCurrentValue(InputElement.IsEnabledProperty, true);
            Click(copyServer);
            HideBar();
            Check(info.IsVisible && bar.IsVisible, "The hide timer preserves an open connection detail panel.");
            Escape();
            Check(!info.IsVisible && infoButton.IsFocused && window.WindowState == WindowState.FullScreen,
                "Escape dismisses connection information first and restores focus.");
            Escape();
            Check(window.WindowState == WindowState.Normal && title.IsVisible, "Unhandled Escape returns to the previous normal state.");
            SetFullScreen(window, true);
            window.WindowState = WindowState.Maximized;
            Pump();
            Check(title.IsVisible && !root.Classes.Contains("host-full-screen"), "Native maximize exits full-screen layout.");
            window.WindowState = WindowState.Normal;
            window.Width = 800;
            Pump();
            var handle = Control<Border>(window, "ConnectionDragHandle");
            void MoveBar(Key key, PhysicalKey physical, RawInputModifiers modifiers = default)
            {
                Check(handle.Focus(NavigationMethod.Tab), "Connection bar position is keyboard accessible.");
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
                Pump();
            }
            double BarX() => bar.TranslatePoint(default, window)!.Value.X;
            MoveBar(Key.Home, PhysicalKey.Home);
            var minimum = BarX();
            MoveBar(Key.Right, PhysicalKey.ArrowRight);
            Check(BarX() == minimum + 16 && handle.IsFocused && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(handle)),
                "Right moves the named handle one step while retaining focus.");
            MoveBar(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
            Check(BarX() == minimum + 16, "Modified keys do not reposition the bar.");
            MoveBar(Key.Left, PhysicalKey.ArrowLeft);
            Check(BarX() == minimum, "Left reverses one step.");
            MoveBar(Key.End, PhysicalKey.End);
            var maximum = BarX();
            MoveBar(Key.Space, PhysicalKey.Space);
            Check(BarX() == Math.Clamp((window.ClientSize.Width - bar.Bounds.Width) / 2, minimum, maximum),
                "Space restores the closest permitted position to the centre.");
            void CheckPanelAnchor()
            {
                Click(infoButton);
                Check(!copyStatus.IsVisible, "Reopening details clears earlier copy feedback.");
                var panelStart = info.TranslatePoint(default, window)!.Value.X;
                var barStart = bar.TranslatePoint(default, window)!.Value.X;
                Check(Math.Abs(panelStart - barStart) <= 1 && panelStart >= 0 &&
                    panelStart + info.Bounds.Width <= window.ClientSize.Width, "Details follow the connection bar within the window.");
            }
            MoveBar(Key.End, PhysicalKey.End);
            CheckPanelAnchor();
            Click(infoClose);
            Check(!info.IsVisible && infoButton.IsFocused, "The details close action returns to its opener.");
            editor.Focus();
            Click(infoClose);
            Check(!info.IsVisible && editor.IsFocused, "A late close action cannot reopen details or steal editor focus.");
            Click(infoButton);
            Click(infoButton);
            Check(!info.IsVisible && infoButton.IsFocused, "The connection bar button still toggles the details panel.");
            var right = bar.TranslatePoint(new Point(bar.Bounds.Width, 0), window)!.Value.X;
            var captionLeft = minimize.TranslatePoint(default, window)!.Value.X;
            Check(right <= captionLeft, "The connection bar cannot cover the caption controls.");
            MoveBar(Key.Home, PhysicalKey.Home);
            CheckPanelAnchor();
            window.KeyPress(Key.F4, RawInputModifiers.Alt, PhysicalKey.F4, null);
            window.KeyRelease(Key.F4, RawInputModifiers.Alt, PhysicalKey.F4, null);
            Pump();
            Check(!info.IsVisible && infoButton.IsFocused && window.IsVisible, "Alt+F4 dismisses only the details panel.");
            var leftEdge = bar.TranslatePoint(default, window)!.Value.X;
            var titleStart = Control<TextBlock>(window, "HostTitle").TranslatePoint(default, window)!.Value.X;
            Check(leftEdge >= titleStart, "The connection bar cannot cover the application icon.");
            window.WindowState = WindowState.FullScreen;
            Pump();
            MoveBar(Key.Home, PhysicalKey.Home);
            Check(bar.TranslatePoint(default, window)!.Value.X == 8, "Full screen releases the icon reservation.");
            window.WindowState = WindowState.Normal;
            Pump();
            Check(bar.TranslatePoint(default, window)!.Value.X >= titleStart, "Restoring the caption protects its icon again.");
            Check(new[] { "PinButton", "InfoButton", "FullScreenButton", "DisconnectButton" }.All(name =>
                !string.IsNullOrWhiteSpace(AutomationProperties.GetName(Control<Button>(window, name)))),
                "All connection actions expose accessible names.");
            Console.WriteLine("PASS: native state transitions, nested Escape handling, connection action names and drag limits.");

            Console.WriteLine("PASS: host caption geometry (marks, mark box, hairline, whitespace, "
                              + "action names across three system styles), window-state following and the "
                              + "full-screen title-bar reservation.");
        }
        finally
        {
            window.Close();
            settings.Apply(original);
            Pump();
            typeof(RelaxKonOS.Client.App).GetProperty(nameof(RelaxKonOS.Client.App.Services))!.SetValue(null, previousServices);
        }
    }

    private static void SetFullScreen(MainWindow window, bool fullScreen) =>
        typeof(MainWindow).GetMethod("SetFullScreen", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [fullScreen]);

    private static Geometry? VisibleMark(Button button) =>
        button.GetVisualDescendants().OfType<ShapePath>().SingleOrDefault(mark => mark.IsVisible)?.Data;

    private static T Control<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static double LeftEdge(Visual visual, Visual ancestor) =>
        visual.TranslatePoint(default, ancestor)!.Value.X;

    private static double TopEdge(Visual visual, Visual ancestor) =>
        visual.TranslatePoint(default, ancestor)!.Value.Y;

    /// <summary>
    /// Bounding box, in host coordinates, of everything painted inside <paramref name="target"/> that
    /// is not the surface behind it. Read off a rendered frame rather than off the visual tree, because
    /// the question - where did the mark's ink land - has no answer in the visual tree.
    /// </summary>
    private static PixelRect? InkBox(Window host, Visual target, Color background, int tolerance = 32)
    {
        using var frame = host.CaptureRenderedFrame() ?? throw new Exception("The host window did not render a frame.");
        using var locked = frame.Lock();
        var origin = target.TranslatePoint(default, host)!.Value;
        // The trailing button reaches the frame's own edge, which is not the surface behind it: the
        // probe ignores the outermost two pixels so only the mark itself can qualify.
        const int inset = 2;
        var left = (int)Math.Round(origin.X) + inset;
        var top = (int)Math.Round(origin.Y) + inset;
        var width = (int)Math.Round(target.Bounds.Width) - inset * 2;
        var height = (int)Math.Round(target.Bounds.Height) - inset * 2;

        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        for (var y = top; y < top + height; y++)
        for (var x = left; x < left + width; x++)
        {
            var pixel = locked.Address + y * locked.RowBytes + x * 4;
            // Channel order differs per platform; only "differs from the surface" matters here.
            if (Math.Abs(Marshal.ReadByte(pixel) - background.B) <= tolerance
                && Math.Abs(Marshal.ReadByte(pixel + 1) - background.G) <= tolerance
                && Math.Abs(Marshal.ReadByte(pixel + 2) - background.R) <= tolerance)
                continue;
            minX = Math.Min(minX, x); minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
        }

        return minX == int.MaxValue ? null : new PixelRect(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    private static void Capture(Window window, string path)
    {
        using var frame = window.CaptureRenderedFrame() ?? throw new Exception("The host window did not render a frame.");
        frame.Save(path, PngBitmapEncoderOptions.Default);
    }

    private static void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Host title bar check failed: " + message);
    }
}

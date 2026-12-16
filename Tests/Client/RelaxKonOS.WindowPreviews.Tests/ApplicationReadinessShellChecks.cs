using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.ComponentCenter;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.ViewModels.Shell;
using RelaxKonOS.Client.Views.Shell;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Desktop;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Runtime;
using RelaxKonOS.Shell;

internal static class ApplicationReadinessShellChecks
{
    public static void Run(ShellSettings settings, LocalizationService localization, IServiceProvider services, string? startupPackage = null)
    {
        var previous = settings.ToPreferences([]);
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        windows.Attach(new Canvas { Width = 1000, Height = 720 });
        var applications = new ApplicationManager(windows, services);
        const string installerId = "relaxkonos.appinstaller";
        const string packageId = "test.package-with-dependency";
        foreach (var id in new[] { "relaxkonos.proxy-server", "relaxkonos.component-center", "relaxkonos.settings", installerId, "test.no-component", packageId })
            applications.Register(new ReadinessApplication(id));
        var availability = new ReadinessProvider();
        var session = DispatchProxy.Create<IAuthSession, ConnectionPreviewSession>();
        var ssh = new SshDesktopSession(null!, new ShellSettings(null!));
        var vm = new DesktopShellViewModel(windows, applications, settings, localization, session,
            ssh, () => { },
            null!, null!, new RelaxKonOS.Client.Apps.Explorer.RemoteFileClipboard(), null!, null!, null!, null!, null!, null!, null!, null!, null!, availability);
        var state = new ShellStateStore(); state.Publish(vm);
        using var adapter = new DesktopShellStateAdapter(vm, state, new NoShellCatalog());
        var appId = new AppId("relaxkonos.proxy-server");
        try
        {
            if (startupPackage is not null)
            {
                settings.ShowBuiltInApps = true;
                settings.VisibleAppIds = [];
                settings.OnlyReadyApplications = false;
                vm.PopulateDesktop();
                Dispatcher.UIThread.RunJobs();
                ShellPackageStartupChecks.Run(startupPackage, windows, applications, localization, vm, settings);
                return;
            }
            var originalTime = vm.Clock;
            var originalDate = vm.DateText;
            var originalCompactDate = vm.CompactDateText;
            var originalFullDate = vm.FullDateText;
            vm.CompactDateText = "1/2";
            var catalog = adapter.Current.Applications;
            vm.Clock = "23:59";
            vm.DateText = "2032/01/02";
            vm.FullDateText = "Friday, January 2, 2032";
            Check(state.Desktop is { Clock: "23:59", DateText: "2032/01/02", CompactDateText: "1/2", FullDateText: "Friday, January 2, 2032" }
                && ReferenceEquals(catalog, state.Desktop.Applications), "Host clock updates preserve the projected app catalog.");
            vm.Clock = originalTime;
            vm.DateText = originalDate;
            vm.CompactDateText = originalCompactDate;
            vm.FullDateText = originalFullDate;
            settings.ShowBuiltInApps = true; settings.VisibleAppIds = []; settings.OnlyReadyApplications = false;
            vm.PopulateDesktop(); Dispatcher.UIThread.RunJobs();
            vm.OpenTerminalCommand.Execute(null);
            var recovery = windows.Windows.Single();
            Check(recovery.Info.OwnerAppId.Value == installerId,
                "Opening Terminal without its package starts App Installer");
            windows.ForceClose(recovery);
            vm.OpenTaskManagerCommand.Execute(null);
            recovery = windows.Windows.Single();
            Check(recovery.Info.OwnerAppId.Value == installerId,
                "Opening Task Manager without its package starts App Installer");
            windows.ForceClose(recovery);
            Check(vm.StartApps.Any(app => app.Id == appId) && vm.StartApps.Single(app => app.Id == appId).HasAvailabilityBadge,
                "Unknown dependencies stay discoverable with a separate state badge by default");
            availability.Set(ComponentAvailabilityKind.Missing); Dispatcher.UIThread.RunJobs();
            Check(adapter.Current.Applications.Single(app => app.Id == appId).Availability is { State: "Missing", IsReady: false },
                "External shells receive the same host-resolved component badge");
            settings.PinnedAppIds = [appId.Value];
            Dispatcher.UIThread.RunJobs();
            vm.ShowLauncherPins(true);
            Check(vm.CanShowAllApps && vm.StartSearchResults.Single().Id == appId, "The current pin is visible before filtering.");
            settings.OnlyReadyApplications = true; Dispatcher.UIThread.RunJobs();
            Check(!vm.CanShowPinnedApps && !vm.CanShowAllApps && vm.StartSearchResults.SequenceEqual(vm.StartApps),
                "Filtering the last catalog pin returns the launcher to all visible applications.");
            Check(!vm.StartApps.Any(app => app.Id == appId) && !vm.DesktopIcons.Any(app => app.Id == appId),
                "Ready-only mode filters both launch lists and desktop icons");
            Check(!vm.StartApps.Any(app => app.Id.Value == packageId)
                && vm.AllApplications.Single(app => app.Id.Value == packageId).HasAvailabilityBadge,
                "Ready-only mode filters an external package with an unavailable manifest dependency");
            Check(vm.StartApps.Any(app => app.Id.Value == "relaxkonos.component-center")
                && vm.StartApps.Any(app => app.Id.Value == "relaxkonos.settings")
                && vm.StartApps.Any(app => app.Id.Value == "test.no-component"),
                "Component Center, Settings and apps without independent components remain visible");
            Check(applications.IsRegistered(appId) && vm.TaskbarGroups.Any(group => group.AppId == appId),
                "Readiness filtering neither unregisters the application nor removes pinned launch paths");
            vm.StartSearchQuery = "SERVER　proxy";
            Check(vm.HasFilteredMatches && !vm.StartSearchResults.Any(app => app.Id == appId),
                "Readiness notices use the same reordered keywords as the launcher.");
            vm.StartSearchQuery = "proxy";
            Check(vm.HasFilteredMatches && !vm.StartSearchResults.Any(app => app.Id == appId),
                "Application search explains a readiness-filtered match");
            availability.Set(ComponentAvailabilityKind.Installed); Dispatcher.UIThread.RunJobs();
            Check(!vm.HasFilteredMatches && vm.StartSearchQuery == "proxy" && vm.StartSearchResults.Any(app => app.Id == appId),
                "An installed component replaces the filter notice without changing the search");
            Check(vm.StartApps.Any(app => app.Id.Value == packageId),
                "A satisfied manifest dependency returns the external package to the ready list");
            availability.Set(ComponentAvailabilityKind.NotRequired); Dispatcher.UIThread.RunJobs();
            Check(vm.StartApps.Any(app => app.Id == appId)
                && !vm.AllApplications.Single(app => app.Id == appId).HasAvailabilityBadge,
                "A dependency the host cannot provide is ready without a misleading badge");
            availability.Set(null); Dispatcher.UIThread.RunJobs();
            Check(!vm.StartApps.Any(app => app.Id == appId), "Invalidating host observations removes stale readiness");
            settings.OnlyReadyApplications = false; Dispatcher.UIThread.RunJobs();
            Check(vm.StartApps.Any(app => app.Id == appId), "Disabling the filter restores discoverability without installing anything");
            Check(settings.ToPreferences([]).DesktopDisplay!.OnlyReadyApplications == false,
                "Ready-only state is projected to the workspace preference contract");
            availability.Set(ComponentAvailabilityKind.Missing); vm.StartSearchQuery = ""; Dispatcher.UIThread.RunJobs();
            Check(!vm.CanCopyServer && !vm.CanCopyUser && !vm.CanCopyWorkspace,
                "Missing connection values do not offer to copy localized placeholders.");
            var identity = (ConnectionPreviewSession)session;
            var changed = new HashSet<string?>();
            vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
            identity.ChangeAddress("https://fixture.invalid/");
            Dispatcher.UIThread.RunJobs();
            Check(vm.CanCopyServer && vm.ConnectionServer == identity.Address &&
                changed.IsSupersetOf([nameof(vm.ConnectionBarHost), nameof(vm.ConnectionBarPort), nameof(vm.ConnectionServer), nameof(vm.ConnectionUser), nameof(vm.ConnectionWorkspace),
                    nameof(vm.CanCopyServer), nameof(vm.CanCopyUser), nameof(vm.CanCopyWorkspace)]),
                "A session change refreshes all displayed fields and copy actions.");
            Check(vm.ConnectionBarHost == "fixture.invalid" && vm.ConnectionBarPort == "", "HTTPS root omits default port and scheme.");
            foreach (var (address, label, port) in new[]
            {
                ("https://[2001:db8::1]:8443/", "[2001:db8::1]", ":8443"),
                ("http://fixture.invalid:8080/", "http://fixture.invalid", ":8080"),
                ("https://fixture.invalid/team/", "https://fixture.invalid/team/", "")
            })
            {
                identity.ChangeAddress(address);
                Dispatcher.UIThread.RunJobs();
                Check(vm.ConnectionBarHost == label && vm.ConnectionBarPort == port && vm.ConnectionServer == address,
                    "Compact connection labels preserve address identity and copy source for " + address);
            }
            identity.ChangeAddress(null);
            Dispatcher.UIThread.RunJobs();
            Check(!vm.CanCopyServer && vm.ConnectionBarPort == "" && vm.ConnectionBarHost == vm.ConnectionServer, "Clearing a session removes its copy target and port.");
            Render(vm, settings, state, windows, availability, applications);
            typeof(SshDesktopSession).GetProperty(nameof(SshDesktopSession.Endpoint))!.SetValue(ssh,
                ServerCenterSshEndpoint.Create("fixture.invalid", 22, "fixture"));
            Check(vm.ConnectionBarHost == "fixture.invalid" && vm.ConnectionBarPort == ":22" && vm.CanCopyServer && vm.CanCopyUser && vm.ConnectionUser == "fixture" &&
                !vm.IsWorkspaceDesktop && !vm.CanCopyWorkspace, "SSH exposes only its own address and user.");
            settings.OnlyReadyApplications = true;
            vm.PopulateDesktop();
            Check(vm.StartApps.Any(app => app.Id.Value == installerId)
                && !vm.StartApps.Any(app => app.Id == appId),
                "An SSH desktop with no external packages still lists App Installer in ready-only mode");
            foreach (var shell in new LauncherDesktopShellBase[] { new WindowsLikeDesktopShell(), new MacosLikeDesktopShell(), new UbuntuLikeDesktopShell() })
            {
                var surfaces = new PreviewSurfaceRegistry(windows);
                shell.InitializeAsync(new ShellPresentationContext(state, null!, null!, surfaces, null!), default).GetAwaiter().GetResult();
                var host = new Window { Width = 800, Height = 600, Content = shell.View };
                host.Show(); Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                var buttons = shell.View.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
                var clock = buttons.Single(b => b.Name == "HostClockButton");
                Check(clock.Flyout is Flyout { Content: StackPanel clockPanel } && !clockPanel.Children.OfType<Button>().Any(),
                    shell.GetType().Name + " omits workspace time settings on SSH.");
                host.Height = 220;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(clock.Focus(), "The SSH clock accepts keyboard focus.");
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(clock.Flyout!.IsOpen, "Enter opens the read-only SSH clock.");
                var readOnlyPanel = (StackPanel)((Flyout)clock.Flyout).Content!;
                var clockDetails = readOnlyPanel.Children.OfType<ScrollViewer>().Single();
                // Keep the sample stable while the dispatcher processes resize events and clock ticks.
                var zone = ((StackPanel)clockDetails.Content!).Children.OfType<TextBlock>().Last();
                var sampleZone = string.Join(" ", Enumerable.Repeat("UTC+05:45 · Asia/Kathmandu", 30));
                using var zoneText = zone.SetValue(TextBlock.TextProperty, sampleZone, Avalonia.Data.BindingPriority.Animation);
                using var zoneVisible = zone.SetValue(Visual.IsVisibleProperty, true, Avalonia.Data.BindingPriority.Animation);
                var clockRoot = TopLevel.GetTopLevel(readOnlyPanel)!;
                clockRoot.UpdateLayout();
                Check(readOnlyPanel.IsFocused, "The SSH clock receives keyboard focus.");
                readOnlyPanel.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.PageDown });
                clockRoot.UpdateLayout();
                Check(clockDetails.Offset.Y > 0 && clockDetails.Bounds.Height <= 124 && readOnlyPanel.IsFocused,
                    shell.GetType().Name + " SSH clock pages through long details in a short window.");
                var pageOffset = clockDetails.Offset.Y;
                foreach (var height in new[] { 480, 220 })
                {
                    host.Height = height;
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    clockRoot.UpdateLayout();
                    Check(clock.Flyout.IsOpen && readOnlyPanel.IsFocused &&
                        clockDetails.Bounds.Height == (height == 480 ? 260 : 124) &&
                        clockDetails.Offset.Y == pageOffset,
                        shell.GetType().Name + $" resizes the open clock at {height} DIP without losing the reading position.");
                }
                host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(!clock.Flyout.IsOpen && clock.IsFocused,
                    shell.GetType().Name + " Escape dismisses the read-only SSH clock and restores focus.");
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs();
                Check(readOnlyPanel.IsFocused, "The read-only clock can be reopened.");
                host.KeyPress(Key.BrowserBack, RawInputModifiers.None, PhysicalKey.BrowserBack, null);
                host.KeyRelease(Key.BrowserBack, RawInputModifiers.None, PhysicalKey.BrowserBack, null);
                Dispatcher.UIThread.RunJobs();
                Check(!clock.Flyout.IsOpen && clock.IsFocused,
                    shell.GetType().Name + " Browser Back returns from the SSH clock.");
                host.Height = 600;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(buttons.All(b => b.Command != vm.OpenTaskManagerCommand),
                    shell.GetType().Name + " omits Task Manager on the SSH desktop.");
                var start = buttons.First(b => b.Command == vm.ToggleStartCommand);
                Check(start.Focus(), "SSH users can reach the application launcher.");
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                var commands = shell.View.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled).Select(b => b.Command).ToList();
                Check(vm.IsStartOpen && !commands.Contains(vm.OpenTaskManagerCommand) && commands.Contains(vm.OpenSettingsCommand),
                    shell.GetType().Name + " keeps settings and omits the unavailable SSH task manager.");
                Check(!shell.View.GetVisualDescendants().OfType<Control>().SelectMany(control => control.KeyBindings)
                    .Any(binding => binding.Command == vm.PasteDesktopCommand || binding.Command == vm.OpenDesktopDisplaySettingsCommand),
                    shell.GetType().Name + " omits workspace desktop gestures on SSH.");
                if (shell is UbuntuLikeDesktopShell or MacosLikeDesktopShell)
                {
                    var filesShortcut = shell.View.GetVisualDescendants().OfType<Button>()
                        .Single(button => button.Command == vm.OpenFileExplorerCommand && button.Content is Image);
                    var explorerGroup = new TaskbarGroupViewModel(new AppId("relaxkonos.explorer"), "Explorer", []);
                    var sshGroup = new TaskbarGroupViewModel(new AppId("relaxkonos.ssh-files"), "SSH Files", []);
                    vm.TaskbarGroups.Add(explorerGroup);
                    Check(filesShortcut.IsEffectivelyVisible, "Workspace Explorer must not replace SSH Files in the Dock.");
                    vm.TaskbarGroups.Add(sshGroup);
                    Check(!filesShortcut.IsEffectivelyVisible, "SSH Files takes over its own Dock shortcut.");
                    vm.TaskbarGroups.Remove(sshGroup);
                    vm.TaskbarGroups.Remove(explorerGroup);
                    Check(filesShortcut.IsEffectivelyVisible, "The SSH Files shortcut returns after removing its group.");
                }
                vm.IsStartOpen = false;
                vm.DesktopItems.Clear();
                var installer = vm.AllApplications.Single(a => a.Id.Value == installerId);
                vm.DesktopItems.Add(installer);
                vm.DesktopItems.Add(vm.AllApplications.First(a => a != installer));
                host.UpdateLayout();
                var icons = shell.View.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.Classes.Contains("desktop-shortcut")).ToArray();
                void PressIconKey(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
                {
                    host.KeyPress(key, modifiers, physical, null);
                    host.KeyRelease(key, modifiers, physical, null);
                    Dispatcher.UIThread.RunJobs();
                    host.UpdateLayout();
                }
                Check(icons.Length == 2 && icons[0].Focus(NavigationMethod.Tab), "Keyboard can reach desktop icons.");
                Check(Avalonia.Automation.AutomationProperties.GetName(icons[0]) == installer.DisplayName &&
                    Equals(ToolTip.GetTip(icons[0]), installer.DisplayName), "Desktop icon exposes the full name.");
                PressIconKey(Key.Space, PhysicalKey.Space);
                Check(installer.IsDesktopSelected && windows.Windows.Count == 0, "Space selects without launching.");
                PressIconKey(Key.Down, PhysicalKey.ArrowDown);
                Check(icons[1].IsFocused && !installer.IsDesktopSelected, "Down moves selection to the next icon.");
                PressIconKey(Key.Up, PhysicalKey.ArrowUp);
                Check(icons[0].IsFocused && installer.IsDesktopSelected, "Up returns to App Installer.");
                var grid = icons[0].GetVisualAncestors().OfType<ItemsControl>().First();
                var viewport = grid.GetVisualAncestors().OfType<ScrollViewer>().First();
                viewport.Width = 164;
                grid.Height = 110;
                host.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                bool VisibleIcon(int index) => icons[index].TranslatePoint(default, viewport) is { } position &&
                    position.X >= 0 && position.X + icons[index].Bounds.Width <= viewport.Viewport.Width + 1;
                Check(VisibleIcon(0) && !VisibleIcon(1), "Overflow starts on the first desktop column.");
                var wheel = icons[0].TranslatePoint(new Point(30, 30), host)!.Value;
                void ScrollIcons(double direction)
                {
                    host.MouseWheel(wheel, new Vector(0, direction), RawInputModifiers.None);
                    Dispatcher.UIThread.RunJobs();
                    host.UpdateLayout();
                }
                var firstColumnOffset = viewport.Offset.X;
                ScrollIcons(-0.25);
                Check(viewport.Offset.X == firstColumnOffset && VisibleIcon(0), "Fine wheel input keeps the first column intact.");
                ScrollIcons(-0.75);
                Check(VisibleIcon(1), "The wheel exposes the last desktop column.");
                var edge = icons[1].TranslatePoint(new Point(-5, -5), host)!.Value;
                var center = icons[1].TranslatePoint(new Point(45, 45), host)!.Value;
                host.MouseDown(edge, MouseButton.Left);
                host.MouseMove(center);
                host.MouseUp(center, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                Check(VisibleIcon(1) && icons[1].Classes.Contains("selected") && !installer.IsDesktopSelected,
                    "Marquee selection follows the scrolled desktop.");
                ScrollIcons(1);
                Check(VisibleIcon(0), "The wheel returns to the first column.");
                icons[0].Focus(NavigationMethod.Tab);
                var mirrored = shell is MacosLikeDesktopShell;
                var dragStart = icons[0].TranslatePoint(new Point(44, -5), host)!.Value;
                var dragEdge = viewport.TranslatePoint(new Point(mirrored ? 3 : viewport.Viewport.Width - 3, 0), host)!.Value;
                dragEdge = new Point(dragEdge.X, dragStart.Y + 55);
                host.MouseDown(dragStart, MouseButton.Left);
                host.MouseMove(dragEdge);
                var crossed = SpinWait.SpinUntil(() =>
                {
                    using var tick = new CancellationTokenSource(60);
                    Dispatcher.UIThread.MainLoop(tick.Token);
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    return VisibleIcon(1);
                }, 2000);
                host.MouseUp(dragEdge, MouseButton.Left);
                Check(crossed && installer.IsDesktopSelected && icons[1].Classes.Contains("selected"),
                    "Holding the marquee at the desktop edge selects both columns without moving its anchor.");
                ScrollIcons(1);
                icons[0].Focus(NavigationMethod.Tab);
                if (mirrored)
                {
                    var scrollbar = viewport.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>()
                        .Single(bar => bar.Orientation == Avalonia.Layout.Orientation.Horizontal);
                    Check(scrollbar.TranslatePoint(new Point(0, scrollbar.Bounds.Height), viewport) is { } bottom &&
                        bottom.Y <= viewport.Bounds.Height - 76 && bottom.Y > 0,
                        "Desktop scrollbar stays above the floating Dock.");
                }
                void Across(bool left) => PressIconKey(left ? Key.Left : Key.Right,
                    left ? PhysicalKey.ArrowLeft : PhysicalKey.ArrowRight);
                PressIconKey(Key.Down, PhysicalKey.ArrowDown);
                Check(icons[0].IsFocused, "Down at the column boundary keeps focus on the same desktop icon.");
                PressIconKey(Key.End, PhysicalKey.End);
                Check(icons[1].IsFocused && VisibleIcon(1) && !installer.IsDesktopSelected, "End selects and reveals the last icon.");
                grid.Height = 215;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                grid.Height = 110;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(icons[1].IsFocused && VisibleIcon(1) && !installer.IsDesktopSelected, "Shortening the desktop keeps the focused icon visible and selected.");
                PressIconKey(Key.Home, PhysicalKey.Home);
                Check(icons[0].IsFocused && VisibleIcon(0) && installer.IsDesktopSelected, "Home returns to the first icon.");
                ScrollIcons(-1);
                Check(!VisibleIcon(0) && icons[0].IsFocused, "Wheel scrolling keeps focus on the first desktop icon.");
                PressIconKey(Key.Enter, PhysicalKey.Enter);
                Check(VisibleIcon(0) && icons[0].IsFocused && windows.Windows.Count == 0,
                    "Enter reveals the scrolled-away desktop icon without launching it.");
                PressIconKey(Key.PageDown, PhysicalKey.PageDown, RawInputModifiers.Control);
                Check(icons[1].IsFocused && VisibleIcon(1) && installer.IsDesktopSelected,
                    "Ctrl+PageDown reveals the next column without changing selection.");
                PressIconKey(Key.PageUp, PhysicalKey.PageUp);
                Check(icons[0].IsFocused && VisibleIcon(0) && installer.IsDesktopSelected,
                    "PageUp returns to the first desktop column.");
                Across(mirrored);
                Check(icons[1].IsFocused && VisibleIcon(1), shell.GetType().Name + " follows desktop column order after reflow.");
                Across(!mirrored);
                Check(icons[0].IsFocused && VisibleIcon(0), "The opposite arrow returns to the original column.");
                grid.Height = 215;
                var lastFile = new DesktopFileEntryViewModel(new FileSystemEntryDto(
                    "/desktop/a.txt", "a.txt", 1, FileSystemEntryType.File, null, null, null, false, false, null));
                vm.DesktopItems.Add(lastFile);
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                icons = shell.View.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.Classes.Contains("desktop-shortcut")).ToArray();
                icons[0].Focus(NavigationMethod.Tab);
                PressIconKey(Key.Down, PhysicalKey.ArrowDown);
                Check(icons[1].IsFocused, "Resizing restores two desktop rows.");
                PressIconKey(Key.PageDown, PhysicalKey.PageDown, RawInputModifiers.Shift);
                Check(icons[2].IsFocused && VisibleIcon(2) && lastFile.IsDesktopSelected &&
                    vm.DesktopItems.Count(DesktopShellViewModel.IsDesktopItemSelected) == 2,
                    "Shift+PageDown extends through a partial last column.");
                PressIconKey(Key.PageUp, PhysicalKey.PageUp, RawInputModifiers.Control);
                Check(icons[1].IsFocused && lastFile.IsDesktopSelected &&
                    vm.DesktopItems.Count(DesktopShellViewModel.IsDesktopItemSelected) == 2,
                    "Ctrl+PageUp restores the row without changing the extended selection.");
                PressIconKey(Key.Home, PhysicalKey.Home);
                PressIconKey(Key.Down, PhysicalKey.ArrowDown);
                Across(mirrored);
                Check(icons[2].IsFocused && lastFile.IsDesktopSelected && VisibleIcon(2), "The last short column receives focus at its closest row.");
                Across(mirrored);
                Check(icons[2].IsFocused, "The final column stops horizontal navigation.");
                Across(!mirrored);
                Check(icons[1].IsFocused, "Returning from the short column restores the original row.");
                PressIconKey(Key.Home, PhysicalKey.Home);
                PressIconKey(Key.End, PhysicalKey.End, RawInputModifiers.Shift);
                Check(icons[2].IsFocused && VisibleIcon(2) && vm.DesktopItems.All(DesktopShellViewModel.IsDesktopItemSelected),
                    "Shift+End extends selection through the short column.");
                PressIconKey(mirrored ? Key.Right : Key.Left, mirrored ? PhysicalKey.ArrowRight : PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
                Check(icons[0].IsFocused && installer.IsDesktopSelected && vm.DesktopItems.Count(DesktopShellViewModel.IsDesktopItemSelected) == 1,
                    "Reversing across columns shrinks the range to its anchor.");
                PressIconKey(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
                Check(icons[1].IsFocused && installer.IsDesktopSelected && !lastFile.IsDesktopSelected &&
                    vm.DesktopItems.Count(DesktopShellViewModel.IsDesktopItemSelected) == 2 && windows.Windows.Count == 0,
                    "Shift+Down selects two icons without launching.");
                PressIconKey(Key.Home, PhysicalKey.Home);
                viewport.Width = 400;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                void ClickIcon(int index, RawInputModifiers modifiers)
                {
                    var point = icons[index].TranslatePoint(new Point(40, 40), host)!.Value;
                    host.MouseDown(point, MouseButton.Left, modifiers);
                    host.MouseUp(point, MouseButton.Left, modifiers);
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                }
                ClickIcon(0, RawInputModifiers.None);
                ClickIcon(0, RawInputModifiers.Control);
                Check(windows.Windows.Count == 0, "A quick Ctrl-click on the same icon changes selection without opening it.");
                ClickIcon(1, RawInputModifiers.Shift);
                ClickIcon(1, RawInputModifiers.Shift);
                Check(windows.Windows.Count == 0, "Repeated Shift-clicks do not open desktop entries.");
                ClickIcon(2, RawInputModifiers.None);
                ClickIcon(0, RawInputModifiers.Control);
                ClickIcon(2, RawInputModifiers.Control | RawInputModifiers.Shift);
                Check(vm.DesktopItems.Count(DesktopShellViewModel.IsDesktopItemSelected) == 3, "Ctrl+Shift-click fills the range even when its endpoint is selected.");
                PressIconKey(Key.Home, PhysicalKey.Home, RawInputModifiers.Control | RawInputModifiers.Shift);
                Check(vm.DesktopItems.Where(DesktopShellViewModel.IsDesktopItemSelected).SequenceEqual(new[] { vm.DesktopItems[0], vm.DesktopItems[2] }),
                    "Retracting an additive range restores both originally selected icons and drops the intermediate icon.");
                ClickIcon(0, RawInputModifiers.None);
                ClickIcon(2, RawInputModifiers.Control);
                ClickIcon(1, RawInputModifiers.Control | RawInputModifiers.Shift);
                Check(vm.DesktopItems.Count(DesktopShellViewModel.IsDesktopItemSelected) == 3, "Adding a range keeps selected icons outside it.");
                ClickIcon(2, RawInputModifiers.None);
                ClickIcon(0, RawInputModifiers.Control);
                host.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
                host.KeyPress(Key.LeftShift, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.ShiftLeft, null);
                ClickIcon(2, RawInputModifiers.Control | RawInputModifiers.Shift);
                host.KeyRelease(Key.LeftShift, RawInputModifiers.Control, PhysicalKey.ShiftLeft, null);
                host.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
                PressIconKey(Key.Home, PhysicalKey.Home, RawInputModifiers.Control | RawInputModifiers.Shift);
                Check(vm.DesktopItems.Count(DesktopShellViewModel.IsDesktopItemSelected) == 3, "Releasing the modifiers commits the added icons for the next range.");
                ClickIcon(0, RawInputModifiers.None);
                ClickIcon(2, RawInputModifiers.Control);
                host.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
                ClickIcon(2, RawInputModifiers.Control | RawInputModifiers.Shift);
                host.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
                Check(vm.DesktopItems.Count(DesktopShellViewModel.IsDesktopItemSelected) == 2, "Pressing Ctrl preserves the last clicked anchor rather than the first selected icon.");
                ClickIcon(0, RawInputModifiers.None);
                ClickIcon(2, RawInputModifiers.Control);
                PressIconKey(Key.Home, PhysicalKey.Home, RawInputModifiers.Control | RawInputModifiers.Shift);
                Check(vm.DesktopItems.Count(DesktopShellViewModel.IsDesktopItemSelected) == 3, "Ctrl+Shift+Home adds the range to the current selection.");
                ClickIcon(1, RawInputModifiers.None);
                var additiveStart = icons[0].TranslatePoint(new Point(40, -5), host)!.Value;
                var additiveEnd = additiveStart + new Vector(20, 45);
                host.MouseDown(additiveStart, MouseButton.Left, RawInputModifiers.Control);
                host.MouseMove(additiveEnd);
                Check(vm.DesktopItems.Count(DesktopShellViewModel.IsDesktopItemSelected) == 2 && installer.IsDesktopSelected,
                    "Ctrl marquee adds the first icon to the existing selection.");
                host.MouseMove(additiveStart);
                Check(vm.DesktopItems.Count(DesktopShellViewModel.IsDesktopItemSelected) == 1 && !installer.IsDesktopSelected,
                    "Retracting the marquee restores just the initial selection.");
                host.MouseMove(additiveEnd);
                host.MouseUp(additiveEnd, MouseButton.Left);
                ClickIcon(2, RawInputModifiers.Shift);
                Check(vm.DesktopItems.Count(DesktopShellViewModel.IsDesktopItemSelected) == 3 && installer.IsDesktopSelected,
                    "Shift-click after a marquee starts at the first selected icon.");
                ClickIcon(0, RawInputModifiers.None);
                ClickIcon(2, RawInputModifiers.Shift);
                Check(vm.DesktopItems.All(DesktopShellViewModel.IsDesktopItemSelected),
                    "Shift-click selects the full range across columns.");
                ClickIcon(1, RawInputModifiers.Shift);
                Check(icons[1].IsFocused && installer.IsDesktopSelected && !lastFile.IsDesktopSelected &&
                    vm.DesktopItems.Count(DesktopShellViewModel.IsDesktopItemSelected) == 2,
                    "Shift-click shrinks a range toward its original anchor.");
                PressIconKey(Key.Home, PhysicalKey.Home, RawInputModifiers.Shift);
                Check(installer.IsDesktopSelected && vm.DesktopItems.Count(DesktopShellViewModel.IsDesktopItemSelected) == 1,
                    "Shift+Home continues the pointer range.");
                vm.DesktopItems.Remove(lastFile);
                PressIconKey(Key.Enter, PhysicalKey.Enter);
                Check(windows.Windows.Single().Info.OwnerAppId.Value == installerId, "Enter launches the focused desktop item.");
                windows.ForceClose(windows.Windows.Single());
                host.Close();
                shell.DisposeAsync().GetAwaiter().GetResult();
            }
            vm.LaunchCommand.Execute(new AppId(installerId));
            recovery = windows.Windows.Single();
            Check(recovery.Info.OwnerAppId.Value == installerId,
                "The SSH desktop launcher opens the listed App Installer");
            windows.ForceClose(recovery);
            vm.OpenTerminalCommand.Execute(null);
            Check(windows.Windows.Single().Info.OwnerAppId.Value == installerId,
                "The SSH desktop Terminal shortcut offers package recovery too");
            windows.ForceClose(windows.Windows.Single());
        }
        finally { settings.Apply(previous); Dispatcher.UIThread.RunJobs(); }
    }
    private static void Render(DesktopShellViewModel vm, ShellSettings settings, ShellStateStore state,
        RelaxKonOS.WindowManager.WindowManager windows, ReadinessProvider availability, ApplicationManager applications)
    {
        var directory = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "readiness"); Directory.CreateDirectory(directory);
        foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
        foreach (var dark in new[] { false, true })
        foreach (var kind in new[] { "windows", "macos", "ubuntu" })
        {
            settings.Language = language; settings.Appearance = settings.Appearance with { Mode = dark ? ThemeKind.Dark : ThemeKind.Light };
            Dispatcher.UIThread.RunJobs(); vm.IsStartOpen = true;
            LauncherDesktopShellBase shell = kind switch { "windows" => new WindowsLikeDesktopShell(), "macos" => new MacosLikeDesktopShell(), _ => new UbuntuLikeDesktopShell() };
            var surfaces = new PreviewSurfaceRegistry(windows);
            var overviewCalls = 0;
            var overviewAvailable = true;
            var actions = DispatchProxy.Create<IShellActions, DesktopClipboardProxy>();
            var clockRequests = 0;
            ((DesktopClipboardProxy)(object)actions).Handler = (method, arguments) =>
            {
                if (method.Name == nameof(IShellActions.OpenSettings) && Equals(arguments![0], SettingsRoute.TimeLanguage))
                {
                    clockRequests++;
                    return null;
                }
                if (method.Name != nameof(IShellActions.ShowWindowOverview)) throw new InvalidOperationException(method.Name);
                overviewCalls++;
                return overviewAvailable;
            };
            shell.InitializeAsync(new ShellPresentationContext(state, actions, null!, surfaces, null!), default).GetAwaiter().GetResult();
            var host = new Window { Width = 1000, Height = 720, Content = shell.View };
            host.Show(); Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var expected = vm.AllApplications.Single(app => app.Id.Value == "relaxkonos.proxy-server").AvailabilityText.Resolve();
            Check(shell.View.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == expected),
                kind + " displays the separate localized dependency label in " + language);
            var tiles = shell.View.GetVisualDescendants().OfType<Button>()
                .Where(button => button.Classes.Contains("launcher-app")).ToArray();
            Check(tiles.Length > 1 && tiles.All(tile => ToolTip.GetTip(tile) is string label && label.Length > 0),
                kind + " exposes the full application label on every tile.");
            if (kind != "windows")
            {
                var names = tiles.Select(tile => ((Grid)tile.Content!).Children[1].Bounds.Top).ToArray();
                Check(names.Max() - names.Min() < 1, kind + " keeps names aligned with and without status labels.");
            }
            var field = shell.View.GetVisualDescendants().OfType<TextBox>().Single(box => box.IsEffectivelyVisible);
            if (kind == "macos")
            {
                var surface = shell.View.GetVisualDescendants().OfType<Border>()
                    .Single(border => border.Name == "LaunchpadActionSurface");
                var action = shell.View.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.Name == "ShowLauncherPins");
                Check(!surface.IsHitTestVisible && surface.Background is Avalonia.Media.ISolidColorBrush { Color.A: 255, Opacity: 1 }
                    && action.IsEffectivelyVisible && action.TranslatePoint(default, surface) is { } origin &&
                    new Rect(surface.Bounds.Size).Contains(new Rect(origin, action.Bounds.Size)),
                    $"Launchpad keeps the {language} list switch readable above the wallpaper.");
            }
            CheckPlaceholder(field, $"{kind} {language} {(dark ? "dark" : "light")}");
            using var bitmap = new RenderTargetBitmap(new PixelSize(1000, 720)); bitmap.Render(host);
            bitmap.Save(Path.Combine(directory, kind + "-" + language + (dark ? "-dark.png" : "-light.png")), new PngBitmapEncoderOptions());
            {
                vm.IsStartOpen = false;
                void CheckDateTip(TextBlock label)
                {
                    var savedFull = vm.FullDateText;
                    var savedZone = vm.HostZoneText;
                    vm.FullDateText = "30 September 2026";
                    vm.HostZoneText = "UTC+05:45 · Asia/Kathmandu";
                    var expected = vm.FullDateText + Environment.NewLine + vm.DateText;
                    Check(Equals(ToolTip.GetTip(label), expected + Environment.NewLine + vm.HostZoneText),
                        kind + " exposes the full date, hidden custom format and host zone.");
                    vm.HostZoneText = "";
                    vm.FullDateText = vm.DateText;
                    Check(Equals(ToolTip.GetTip(label), vm.DateText), kind + " removes stale zones and duplicate dates.");
                    vm.FullDateText = savedFull;
                    vm.HostZoneText = savedZone;
                }
                void CheckClock()
                {
                    var button = shell.View.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "HostClockButton");
                    Check(button.Focus() && Avalonia.Automation.AutomationProperties.GetName(button) == $"{vm.Clock} · {vm.DateText}",
                        $"{kind} exposes the full host time and date in {language}.");
                    LauncherShortcut(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
                    var flyout = (Flyout)button.Flyout!;
                    var details = ((StackPanel)flyout.Content!).Children.OfType<ScrollViewer>().Single();
                    var fields = ((StackPanel)details.Content!).Children.OfType<TextBlock>().ToArray();
                    Check(flyout.IsOpen && fields[0].Text == vm.Clock && fields[1].Text == vm.FullDateText,
                        kind + " opens the full date from the compact clock.");
                    // Property bindings are synchronous. Running the live timer here can overwrite the fixture.
                    var savedZone = vm.HostZoneText;
                    vm.HostZoneText = "UTC+05:45 · Asia/Kathmandu";
                    Check(fields[2].IsVisible && fields[2].Text == vm.HostZoneText &&
                        Avalonia.Automation.AutomationProperties.GetHelpText(button) == vm.HostZoneText,
                        kind + " exposes the host time zone visually and to screen readers.");
                    vm.HostZoneText = string.Empty;
                    Check(!fields[2].IsVisible && string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetHelpText(button)),
                        kind + " removes the previous time zone when host time is unavailable.");
                    vm.HostZoneText = savedZone;
                    var savedDate = vm.FullDateText;
                    vm.FullDateText = "Friday, January 2, 2032";
                    Check(fields[1].Text == vm.FullDateText, kind + " updates details independently of the tray date.");
                    vm.FullDateText = "—";
                    Check(fields[1].Text == "—", kind + " drops stale host dates while open.");
                    vm.FullDateText = savedDate;
                    var action = ((StackPanel)flyout.Content!).Children.OfType<Button>().Single();
                    var expectedLabel = language switch { "zh-CN" => "时间和语言", "ja-JP" => "時刻と言語", _ => "Time & language" };
                    var actionLabel = action.GetVisualDescendants().OfType<TextBlock>().Single();
                    Check(actionLabel.Text == expectedLabel && action.IsFocused &&
                        Avalonia.Automation.AutomationProperties.GetName(action) == expectedLabel &&
                        actionLabel.TextLayout.TextLines.All(line => !line.HasCollapsed),
                        $"{kind} focuses the localized time action in {language}.");
                    var clockPanel = (StackPanel)flyout.Content!;
                    var timeBefore = vm.Clock;
                    var popupRoot = TopLevel.GetTopLevel(clockPanel)!;
                    vm.Clock = "Wednesday 11:59:59 PM";
                    popupRoot.UpdateLayout();
                    Check(clockPanel.Bounds.Width <= 232 && fields[0].TextLayout.TextLines.Count > 1 &&
                        fields[0].TextLayout.TextLines.All(line => !line.HasCollapsed),
                        $"{kind} wraps long custom time formats without widening the panel.");
                    vm.HostZoneText = string.Join(" ", Enumerable.Repeat("UTC+05:45 · Asia/Kathmandu", 30));
                    popupRoot.UpdateLayout();
                    Check(details.Extent.Height > details.Viewport.Height && details.Viewport.Height > 0 &&
                        details.Extent.Width <= details.Viewport.Width + 1, kind + " constrains long clock details vertically.");
                    var actionTop = action.TranslatePoint(default, clockPanel);
                    void ClockKey(Key key) => action.RaiseEvent(new KeyEventArgs
                        { RoutedEvent = InputElement.KeyDownEvent, Key = key });
                    ClockKey(Key.End);
                    popupRoot.UpdateLayout();
                    Check(details.Offset.Y > 0 && action.IsFocused && action.TranslatePoint(default, clockPanel) == actionTop &&
                        details.Offset.Y + details.Viewport.Height >= details.Extent.Height - 1,
                        kind + " End reveals the last clock line without moving the settings action.");
                    ClockKey(Key.Home);
                    popupRoot.UpdateLayout();
                    Check(details.Offset.Y == 0 && action.IsFocused, kind + " Home restores the clock heading.");
                    // Do not dispatch the live clock timer between setting the sample and rendering it.
                    var sample = new DateTime(2026, 9, 30, 23, 59, 0);
                    var sampleCulture = System.Globalization.CultureInfo.GetCultureInfo(language);
                    vm.Clock = sample.ToString("t", sampleCulture);
                    vm.FullDateText = sample.ToString("D", sampleCulture);
                    vm.HostZoneText = "UTC+05:45 · Asia/Kathmandu";
                    popupRoot.UpdateLayout();
                    var icons = action.GetVisualDescendants().OfType<Viewbox>().ToArray();
                    Check(icons.Length == 2 && icons.Append<Control>(actionLabel).All(part =>
                        part.TranslatePoint(default, action) is { } point &&
                        new Rect(action.Bounds.Size).Contains(new Rect(point, part.Bounds.Size))),
                        $"{kind} keeps the clock action label and icons inside the target.");
                    var surface = clockPanel.GetVisualAncestors().OfType<Border>().First(border => border.Background != null);
                    using (var clockImage = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(surface.Bounds.Width),
                        (int)Math.Ceiling(surface.Bounds.Height))))
                    {
                        clockImage.Render(surface);
                        clockImage.Save(Path.Combine(directory, $"{kind}-clock-{language}-{dark}.png"), new PngBitmapEncoderOptions());
                    }
                    vm.Clock = timeBefore;
                    vm.FullDateText = savedDate;
                    vm.HostZoneText = savedZone;
                    var beforeClock = clockRequests;
                    LauncherShortcut(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
                    Check(!flyout.IsOpen && button.IsFocused && clockRequests == beforeClock,
                        $"{kind} Escape returns to the clock without opening settings.");
                    foreach (var (key, physical, modifiers) in new[]
                    {
                        (Key.BrowserBack, PhysicalKey.BrowserBack, RawInputModifiers.None),
                        (Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt)
                    })
                    {
                        LauncherShortcut(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
                        Check(flyout.IsOpen && action.IsFocused, $"{kind} clock accepts Back on the settings action.");
                        LauncherShortcut(key, physical, modifiers);
                        Check(!flyout.IsOpen && button.IsFocused && clockRequests == beforeClock,
                            $"{kind} {key} returns to the clock without opening settings.");
                    }
                    LauncherShortcut(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
                    Check(flyout.IsOpen && action.IsFocused, $"{kind} reopens with the time action focused.");
                    var popupHost = TopLevel.GetTopLevel(action)!;
                    popupHost.UpdateLayout();
                    var actionCenter = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popupHost)!.Value;
                    popupHost.MouseDown(actionCenter, MouseButton.XButton1);
                    popupHost.MouseUp(actionCenter, MouseButton.XButton1);
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    Check(!flyout.IsOpen && button.IsFocused && clockRequests == beforeClock,
                        $"{kind} mouse Back over the time action dismisses only the clock.");
                    LauncherShortcut(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
                    LauncherShortcut(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
                    Check(!flyout.IsOpen && clockRequests == beforeClock + 1,
                        $"{kind} closes the clock and opens Time & language once.");
                }
                if (kind == "windows")
                {
                    var previousDate = vm.DateText;
                    var savedCompact = vm.CompactDateText;
                    var previousClock = vm.Clock;
                    vm.DateText = "Wednesday, September 30, 2026";
                    vm.Clock = "11:59 PM";
                    var date = shell.View.GetVisualDescendants().OfType<TextBlock>().Single(b => b.Name == "WindowsTaskbarDate");
                    var strip = shell.View.GetVisualDescendants().OfType<ScrollViewer>().Single(b => b.Name == "WindowsTaskbarApps");
                    var controls = shell.View.GetVisualDescendants().OfType<Button>().Where(b => b.Content is Viewbox).ToArray();
                    foreach (var width in new[] { 1000, 320, 419, 420, 560 })
                    {
                        host.Width = width;
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        var audio = controls.Single(b => Equals(ToolTip.GetTip(b), LocalizedText.Get("shell.tray.audio_unavailable")));
                        if (width == 1000)
                        {
                            Check(audio.Focus(), "Windows audio hint takes focus.");
                            LauncherShortcut(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
                            Check(audio.Flyout!.IsOpen, "Enter opens the Windows remote audio hint.");
                            LauncherShortcut(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
                            Check(!audio.Flyout.IsOpen && audio.IsFocused, "Escape returns to the Windows audio icon.");
                            LauncherShortcut(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
                        }
                        if (width == 320)
                            Check(!audio.Flyout!.IsOpen && controls.Single(b => b.Command == vm.OpenNetworkSettingsCommand).IsFocused,
                                "Windows closes the hidden audio hint and keeps focus in the tray.");
                        if (width == 320) CheckClock();
                        vm.CompactDateText = "9/30";
                        vm.DateText = "Wednesday, September 30, 2026";
                        host.UpdateLayout();
                        Check(date.Text == "9/30" && date.TextLayout.TextLines.All(line => !line.HasCollapsed),
                            $"Windows displays the complete month and day at {width}.");
                        CheckDateTip(date);
                        Check(audio.IsVisible == (width >= 420) && strip.Bounds.Width >= 80 &&
                            date.Bounds.Width <= 140
                            && date.TranslatePoint(new Point(date.Bounds.Width, 0), host)!.Value.X <= width,
                            $"Windows long date keeps taskbar groups accessible at {width} in {language}.");
                        foreach (var key in new[] { "shell.launcher.start", "shell.launcher.task_view", "shell.launcher.show_desktop" })
                        {
                            var action = controls.Single(b => Equals(ToolTip.GetTip(b), LocalizedText.Get(key)));
                            Check(action.IsEffectivelyVisible && action.Bounds.Width >= 32 &&
                                action.TranslatePoint(new Point(action.Bounds.Width, 0), host)!.Value.X <= width &&
                                action.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>()
                                .Any(path => path.Stroke != null) && Avalonia.Automation.AutomationProperties.GetName(action) == LocalizedText.Get(key),
                                "Windows vector action remains labelled and visible: " + key);
                        }
                    }
                    vm.DateText = previousDate;
                    vm.CompactDateText = savedCompact;
                    vm.Clock = previousClock;
                }
                else
                {
                    var bar = shell.View.GetVisualDescendants().OfType<Grid>().Single(g =>
                        g.Name == (kind == "macos" ? "MacosTopBar" : "UbuntuTopBar"));
                    var previousClock = vm.Clock;
                    var previousDate = vm.DateText;
                    var savedCompact = vm.CompactDateText;
                    vm.Clock = "11:59 PM";
                    vm.DateText = "Wednesday, September 30, 2026";
                    foreach (var width in new[] { 1000, 320, 520, 799, 800, 1000 })
                    {
                        host.Width = width;
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        var buttons = bar.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
                        var labels = bar.GetVisualDescendants().OfType<TextBlock>()
                            .Where(b => b.IsEffectivelyVisible && b.Name is "TopBarTime" or "TopBarDate").ToArray();
                        if (width == 320) CheckClock();
                        if (width >= 520)
                        {
                            vm.CompactDateText = "9/30";
                            vm.DateText = "Wednesday, September 30, 2026";
                            host.UpdateLayout();
                            var topDate = labels.Single(label => label.Name == "TopBarDate");
                            CheckDateTip(topDate);
                            Check(topDate.Text == "9/30" &&
                                topDate.TextLayout.TextLines.All(line => !line.HasCollapsed),
                                $"{kind} displays the complete month and day at {width}.");
                        }
                        Check(labels.Length == (width >= 520 ? 2 : 1), kind + " prioritizes time on compact screens.");
                        var face = buttons.Single(b => b.Name == "HostClockButton");
                        Check(labels.All(label => label.TranslatePoint(default, face) is { } origin && origin.X >= -1 &&
                            origin.X + label.Bounds.Width <= face.Bounds.Width + 1 && label.Bounds.Height <= face.Bounds.Height + 1),
                            $"{kind} time and date stay inside the clock button at {width}.");
                        var bounds = buttons.Select(control =>
                        {
                            var left = control.TranslatePoint(default, bar)!.Value.X;
                            return (Left: left, Right: left + control.Bounds.Width);
                        }).OrderBy(r => r.Left).ToArray();
                        Check(bounds[0].Left >= 0 && bounds[^1].Right <= bar.Bounds.Width + 1 &&
                            bounds.Zip(bounds.Skip(1)).All(pair => pair.First.Right <= pair.Second.Left + 1),
                            $"{kind} top bar actions fit at {width} in {language}.");
                        if (width is 320 or 800)
                        {
                            var barButtons = buttons.Where(b => b.IsEffectivelyEnabled && b.Focusable)
                                .OrderBy(b => b.TranslatePoint(default, bar)!.Value.X).ToArray();
                            Check(barButtons.Length >= 4 && barButtons[0].Focus(), kind + " top bar has accessible actions.");
                            foreach (var action in barButtons.Skip(1))
                            {
                                LauncherShortcut(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.None);
                                Check(action.IsFocused, kind + " Right follows visible top bar actions.");
                            }
                            LauncherShortcut(Key.Home, PhysicalKey.Home, RawInputModifiers.None);
                            Check(barButtons.First().IsFocused, kind + " Home reaches the first visible action.");
                            LauncherShortcut(Key.End, PhysicalKey.End, RawInputModifiers.None);
                            LauncherShortcut(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.None);
                            Check(barButtons[^2].IsFocused, kind + " Left returns from the last visible action.");
                        }
                        var icons = buttons.Where(b => b.Content is Viewbox).ToArray();
                        Check(icons.Length >= (kind == "macos" ? 2 : 3) && icons.All(b =>
                            b.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Any(path => path.Stroke != null)
                            && !string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(b))),
                            kind + " uses themed vector status buttons with accessible labels.");
                        if (kind == "macos")
                        {
                            var more = bar.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "MacosMore");
                            Check(more.IsVisible == (width < 800), "macOS restores full menus on widening.");
                            if (width == 320)
                            {
                                var menuPoint = more.TranslatePoint(new Point(10, 10), host)!.Value;
                                host.MouseDown(menuPoint, MouseButton.Left); host.MouseUp(menuPoint, MouseButton.Left);
                                Dispatcher.UIThread.RunJobs();
                                Check(more.ContextMenu!.IsOpen && more.ContextMenu.Items.OfType<MenuItem>().Select(item => item.Command)
                                    .SequenceEqual(new System.Windows.Input.ICommand[] { vm.OpenFileExplorerCommand, vm.ShowDesktopCommand,
                                        vm.OpenSettingsCommand, vm.OpenHelpCenterCommand }), "Compact macOS menu retains all four commands.");
                                more.ContextMenu.Close();
                            }
                        }
                    }
                    if (kind == "macos")
                    {
                        var barActions = bar.GetVisualDescendants().OfType<Button>().ToArray();
                        var more = barActions.Single(b => b.Name == "MacosMore");
                        var help = barActions.Single(b => b.Command == vm.OpenHelpCenterCommand);
                        Check(help.Focus(), "Wide Help receives keyboard focus.");
                        host.Width = 799;
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        Check(more.IsFocused, "Collapsing Help moves keyboard focus to More.");
                        LauncherShortcut(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
                        var choices = more.ContextMenu!.Items.OfType<MenuItem>().ToArray();
                        Check(more.ContextMenu.IsOpen && choices.Last().IsFocused && choices.Last().Command == help.Command,
                            "Opening More resumes the collapsed Help command.");
                        host.Width = 800;
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        Check(!more.ContextMenu.IsOpen && help.IsFocused, "Widening closes More and restores Help focus.");
                        var settingsButtons = barActions.Where(b => b.Command == vm.OpenSettingsCommand).ToArray();
                        Check(settingsButtons.Last().Focus(), "Settings shortcut receives focus.");
                        host.Width = 520;
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        Check(more.IsFocused, "Collapsed Settings shortcut moves focus to More.");
                        LauncherShortcut(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
                        Check(choices.Single(item => item.Command == vm.OpenSettingsCommand).IsFocused,
                            "Opening More resumes the collapsed Settings command.");
                        LauncherShortcut(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
                        Check(!more.ContextMenu.IsOpen && more.IsFocused, "Escape returns to More.");
                        LauncherShortcut(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
                        Check(choices.First().IsFocused, "Down enters More at its first command.");
                        LauncherShortcut(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
                        host.Width = 800;
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        Check(settingsButtons.First().IsFocused, "Widening restores the Settings command.");
                        var launchers = barActions.Where(b => b.Command == vm.ToggleStartCommand).ToArray();
                        Check(launchers.Last().Focus(), "Launchpad shortcut receives focus.");
                        host.Width = 520;
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        Check(launchers.First().IsFocused, "Compact Launchpad retains a visible keyboard target.");
                    }
                    vm.Clock = previousClock;
                    vm.DateText = previousDate;
                    vm.CompactDateText = savedCompact;
                }
                host.Width = 560;
                host.Height = 400;
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                var opener = shell.View.GetVisualDescendants().OfType<Button>()
                    .Last(b => b.IsEffectivelyVisible && ReferenceEquals(b.Command, vm.ToggleStartCommand));
                Check(opener.Focus(), kind + " launcher button is focusable.");
                opener.Command!.Execute(null);
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                var search = shell.View.GetVisualDescendants().OfType<TextBox>().Single(box => box.IsEffectivelyVisible);
                Check(search.IsFocused, kind + " focuses search when reopening the launcher at narrow width.");
                var coveredHost = shell.View.GetVisualDescendants().OfType<Canvas>()
                    .FirstOrDefault(canvas => RelaxKonOS.UI.NativeSurfaceLayer.GetFlyoutOpen(canvas));
                Check(coveredHost != null, kind + " covers native surfaces while browsing applications.");
                void SwitchList(string name)
                {
                    var button = shell.View.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
                    Check(button.IsEffectivelyVisible && search.Bounds.Width > 60, kind + " fits " + name + " beside search.");
                    var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host)!.Value;
                    host.MouseDown(center, MouseButton.Left);
                    host.MouseUp(center, MouseButton.Left);
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                }
                if (kind == "ubuntu")
                {
                    (int Columns, double IconHeight) MeasureLauncher(int width, int height)
                    {
                        host.Width = width;
                        host.Height = height;
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        var tiles = shell.View.GetVisualDescendants().OfType<Button>()
                            .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("launcher-app")).ToArray();
                        var top = tiles[0].TranslatePoint(default, host)!.Value.Y;
                        var columns = tiles.Count(tile => Math.Abs(tile.TranslatePoint(default, host)!.Value.Y - top) < 1);
                        var icon = ((Grid)tiles[0].Content!).Children.OfType<Viewbox>().Single();
                        if (width == 564 && language == "zh-CN")
                        {
                            using var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(width, height));
                            frame.Render(host);
                            frame.Save(Path.Combine(directory, $"ubuntu-transition-{dark}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                        }
                        return (columns, icon.Bounds.Height);
                    }
                    var smallerGrid = MeasureLauncher(556, 328);
                    var largerGrid = MeasureLauncher(564, 336);
                    var wideGrid = MeasureLauncher(720, 440);
                    Check(smallerGrid.Columns >= 3 && largerGrid.Columns >= smallerGrid.Columns && wideGrid.Columns >= largerGrid.Columns &&
                        smallerGrid.IconHeight >= 48 && largerGrid.IconHeight >= smallerGrid.IconHeight && wideGrid.IconHeight >= largerGrid.IconHeight,
                        $"Ubuntu preserves columns and artwork as the launcher grows: {smallerGrid}, {largerGrid}, {wideGrid}.");
                }
                if (kind == "windows")
                {
                    var railButtons = shell.View.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
                    var filesLink = railButtons.Single(b => b.Command == vm.OpenFileExplorerCommand);
                    var terminalLink = railButtons.Single(b => b.Command == vm.OpenTerminalCommand);
                    Check(Avalonia.Automation.AutomationProperties.GetName(filesLink) == LocalizedText.Get("shell.launcher.files") &&
                        Avalonia.Automation.AutomationProperties.GetName(terminalLink) == LocalizedText.Get("shell.launcher.terminal") &&
                        terminalLink.Focus(), "Windows Start exposes named Files and Terminal shortcuts.");
                    host.Height = 180;
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    Check(!filesLink.IsVisible && !terminalLink.IsVisible && search.IsFocused &&
                        railButtons.Single(b => b.Command == vm.ShutdownCommand).IsEffectivelyVisible,
                        "Short Start keeps power and returns keyboard focus to search.");
                    host.Height = 400;
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    Check(filesLink.IsEffectivelyVisible && terminalLink.IsEffectivelyVisible && search.IsFocused,
                        "Growing Start restores shortcuts without taking focus.");
                }
                foreach (var height in new[] { 600, 320 })
                {
                    host.Width = 320;
                    host.Height = height;
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    var gridTiles = shell.View.GetVisualDescendants().OfType<Button>()
                        .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("launcher-app")).ToArray();
                    var viewport = gridTiles[0].GetVisualAncestors().OfType<ScrollViewer>().First();
                    var left = gridTiles[0].TranslatePoint(default, viewport)!.Value;
                    var right = gridTiles[1].TranslatePoint(default, viewport)!.Value;
                    if (kind == "windows")
                    {
                        var power = shell.View.GetVisualDescendants().OfType<Button>()
                            .Single(b => b.IsEffectivelyVisible && b.Command == vm.ShutdownCommand);
                        var rail = (Grid)power.Parent!;
                        var preferences = rail.Children.OfType<Button>().Single(b => b.Command == vm.OpenSettingsCommand);
                        Check(rail.Bounds.Width == opener.Bounds.Width && power.Bounds.Width == rail.Bounds.Width &&
                            preferences.Bounds.Width == rail.Bounds.Width &&
                            Math.Abs(power.TranslatePoint(default, host)!.Value.X - opener.TranslatePoint(default, host)!.Value.X) <= 1,
                            $"Windows settings and power fill the rail and align with Start, rail {rail.Bounds}, power {power.Bounds}, start {opener.Bounds}.");
                        var list = gridTiles[0].GetVisualAncestors().OfType<ItemsControl>().First();
                        Check(left.X == right.X && right.Y >= left.Y + gridTiles[0].Bounds.Height &&
                            gridTiles.All(tile => Math.Abs(tile.Bounds.Width - list.Bounds.Width) <= 1) &&
                            left.X + list.Bounds.Width <= viewport.Viewport.Width && search.Bounds.Width > 60,
                            $"Windows rows fill the viewport at 320 × {height}, viewport {viewport.Viewport}, first {gridTiles[0].Bounds}, second {gridTiles[1].Bounds}.");
                    }
                    else
                        Check(left.Y == right.Y && left.X >= 0 && right.X >= left.X + gridTiles[0].Bounds.Width &&
                            right.X + gridTiles[1].Bounds.Width <= viewport.Viewport.Width + 1 && search.Bounds.Width > 60,
                            $"{kind} fits two columns and search at 320 × {height}, viewport {viewport.Viewport}, positions {left}, {right}.");
                    var proxyTile = gridTiles.Single(tile => tile.DataContext is AppEntryViewModel app &&
                        app.Id.Value == "relaxkonos.proxy-server");
                    var proxyEntry = (AppEntryViewModel)proxyTile.DataContext!;
                    var symbol = proxyTile.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("launcher-symbol"));
                    Check(symbol.IsEffectivelyVisible && symbol.Bounds.Width == symbol.Bounds.Height &&
                        symbol.Background != null && symbol.Bounds.Width > 0 && symbol.CornerRadius.TopLeft > 0 &&
                        gridTiles.Any(tile => tile.DataContext is AppEntryViewModel { IconImage: not null } &&
                            !tile.GetVisualDescendants().OfType<Border>().Any(b => b.Classes.Contains("launcher-symbol"))),
                        $"{kind} reserves rounded symbols for applications without artwork.");
                    var labels = proxyTile.GetVisualDescendants().OfType<TextBlock>().ToArray();
                    var titleLine = labels.Single(label => label.Text == proxyEntry.DisplayName);
                    var statusLine = labels.Single(label => label.Text == proxyEntry.AvailabilityLabel);
                    Check(titleLine.TextLayout.TextLines.All(line => !line.HasCollapsed) && statusLine.IsEffectivelyVisible &&
                        titleLine.TranslatePoint(default, statusLine)!.Value.Y + titleLine.Bounds.Height <= 0 &&
                        statusLine.TranslatePoint(default, proxyTile)!.Value.Y + statusLine.Bounds.Height <= proxyTile.Bounds.Height,
                        $"{kind} keeps the complete proxy name above its status at 320 × {height} in {language}.");
                    if (kind is "macos" or "ubuntu")
                    {
                        var badges = gridTiles.Where(tile => tile.DataContext is AppEntryViewModel { HasAvailabilityBadge: true })
                            .Select(tile => tile.GetVisualDescendants().OfType<TextBlock>().Single(label =>
                                label.Text == ((AppEntryViewModel)tile.DataContext!).AvailabilityLabel)).ToArray();
                        Check(badges.Length > 0 && badges.All(label => label.IsEffectivelyVisible &&
                            label.TextLayout.TextLines.All(line => !line.HasCollapsed)),
                            $"{kind} shows complete component status at 320 × {height} in {language} (dark={dark}).");
                        if (kind == "macos")
                        {
                            var dockDivider = shell.View.GetVisualDescendants().OfType<Border>()
                                .Single(b => b.Name == "DockLaunchpadDivider");
                            var artwork = ((Grid)proxyTile.Content!).Children.OfType<Viewbox>().Single();
                            Check(dockDivider.IsEffectivelyVisible == (height == 600) && artwork.Bounds.Height >= 36,
                                $"Launchpad reserves readable icons at 320 × {height}: {artwork.Bounds}, Dock {dockDivider.IsEffectivelyVisible}.");
                        }
                        var secondRow = gridTiles[3].TranslatePoint(default, viewport)!.Value;
                        Check(secondRow.Y > left.Y && secondRow.Y + gridTiles[3].Bounds.Height <= viewport.Viewport.Height + 1
                            && (height == 320 || gridTiles[0].Bounds.Height >= 118),
                            $"{kind} fits two full rows at 320 × {height}, viewport {viewport.Viewport}, second row {secondRow}.");
                    }
                    using var capture = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(320, height));
                    capture.Render(host);
                    capture.Save(Path.Combine(directory, $"{kind}-catalog-{height}-{language}-{dark}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                    Move(Key.Down, PhysicalKey.ArrowDown);
                    Move(Key.Down, PhysicalKey.ArrowDown);
                    Check(gridTiles[kind == "windows" ? 1 : 2].IsFocused, $"{kind} Down follows the next row at height {height}.");
                    Move(Key.Home, PhysicalKey.Home);
                    Move(Key.Up, PhysicalKey.ArrowUp);
                    Check(search.IsFocused, $"{kind} returns to the search field above the first row.");
                    var clipped = gridTiles.FirstOrDefault(tile => tile.GetVisualDescendants().OfType<TextBlock>()
                        .Any(label => label.IsEffectivelyVisible && label.TextLayout.TextLines.Any(line => line.HasCollapsed)));
                    if (kind != "windows") Check(clipped != null, $"{kind} includes a clipped application label.");
                    if (clipped != null)
                    {
                        clipped.Focus(NavigationMethod.Directional);
                        clipped.BringIntoView();
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        Check(ToolTip.GetIsOpen(clipped) && ToolTip.GetPlacement(clipped) == PlacementMode.Bottom,
                            $"{kind} keyboard focus reveals a clipped name at its tile.");
                        if (kind == "windows")
                        {
                            host.Width = 640;
                            Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
                            Check(clipped.IsFocused && !ToolTip.GetIsOpen(clipped),
                                "Widening the Start list removes a redundant tip without losing focus.");
                            host.Width = 320;
                            Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
                            Check(clipped.IsFocused && ToolTip.GetIsOpen(clipped),
                                "Narrowing the Start list restores the clipped title tip.");
                        }
                        if (height == 320)
                        {
                            var center = clipped.TranslatePoint(new Point(clipped.Bounds.Width / 2, clipped.Bounds.Height / 2), host)!.Value;
                            host.MouseWheel(center, new Vector(0, 1));
                            Dispatcher.UIThread.RunJobs();
                            Check(!ToolTip.GetIsOpen(clipped) && clipped.IsFocused,
                                $"{kind} wheel input dismisses the tip without moving keyboard focus.");
                        }
                        search.Focus(NavigationMethod.Directional);
                        Dispatcher.UIThread.RunJobs();
                        Check(!ToolTip.GetIsOpen(clipped), $"{kind} returning to search dismisses the keyboard tip.");
                        // The long-name fixture can be on the last row. Start the next layout at the top
                        // so Down tests row geometry, not re-entry into a previously scrolled viewport.
                        viewport.Offset = default;
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    }
                }
                if (kind == "macos")
                {
                    var divider = shell.View.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "DockLaunchpadDivider");
                    vm.ToggleStartCommand.Execute(null);
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    Check(!vm.IsStartOpen && divider.IsEffectivelyVisible, "Closing compact Launchpad restores the Dock.");
                    vm.ToggleStartCommand.Execute(null);
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    Check(!divider.IsEffectivelyVisible && search.IsFocused, "Reopening compact Launchpad restores search focus.");
                }
                var savedPins = settings.PinnedAppIds;
                if (kind is "macos" or "ubuntu")
                {
                    settings.PinnedAppIds = [.. vm.StartApps.Take(3).Select(app => app.Id.Value)];
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    SwitchList("ShowLauncherPins");
                    var pins = shell.View.GetVisualDescendants().OfType<Button>()
                        .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("launcher-app")).ToArray();
                    Move(Key.Down, PhysicalKey.ArrowDown);
                    Move(Key.Right, PhysicalKey.ArrowRight);
                    Check(pins.Length == 3 && pins[1].IsFocused, kind + " enters the second pinned column.");
                    Move(Key.Down, PhysicalKey.ArrowDown);
                    Check(pins[2].IsFocused, kind + " reaches the single pin in the final row.");
                    Move(Key.Up, PhysicalKey.ArrowUp);
                    Check(pins[1].IsFocused, kind + " restores the second column above the single pin.");
                    SwitchList("ShowAllLauncherApps");
                    settings.PinnedAppIds = savedPins;
                }
                host.Width = 560;
                host.Height = 400;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                var menuTarget = shell.View.GetVisualDescendants().OfType<Button>()
                    .First(b => b.IsEffectivelyVisible && b.Classes.Contains("launcher-app"));
                var targetId = ((AppEntryViewModel)menuTarget.DataContext!).Id;
                foreach (var pinned in new[] { false, true })
                {
                    settings.PinnedAppIds = pinned ? [targetId.Value] : [];
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    var pinPoint = menuTarget.TranslatePoint(new Point(menuTarget.Bounds.Width / 2, menuTarget.Bounds.Height / 2), host)!.Value;
                    host.MouseDown(pinPoint, MouseButton.Right);
                    host.MouseUp(pinPoint, MouseButton.Right);
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    var menu = menuTarget.ContextMenu;
                    var action = menu?.Items.OfType<MenuItem>().SingleOrDefault();
                    Check(vm.IsStartOpen && menu is { IsOpen: true } && action != null &&
                        action.Command == vm.ToggleTaskbarPinCommand && Equals(action.CommandParameter, targetId) &&
                        Equals(action.Header, LocalizedText.Get(pinned ? "shell.taskbar.unpin" : "shell.taskbar.pin")),
                        $"{kind} right-click offers the current taskbar action for {targetId} (pinned={pinned}).");
                    menu!.Close();
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                }
                settings.PinnedAppIds = savedPins;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                foreach (var pinned in new[] { false, true })
                {
                    if (pinned) SwitchList("ShowLauncherPins");
                    var switchName = pinned ? "ShowAllLauncherApps" : "ShowLauncherPins";
                    var listSwitch = shell.View.GetVisualDescendants().OfType<Button>().Single(b => b.Name == switchName);
                    Check(listSwitch.Focus(), kind + " focuses " + switchName);
                    settings.PinnedAppIds = [];
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    Check(!listSwitch.IsVisible && search.IsFocused && vm.IsStartOpen &&
                        vm.StartSearchResults.SequenceEqual(vm.StartApps),
                        kind + " returns to search when the last pin removes " + switchName);
                    settings.PinnedAppIds = savedPins;
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                }
                SwitchList("ShowLauncherPins");
                Check(vm.StartSearchResults.Single().Id.Value == "relaxkonos.proxy-server" && search.IsFocused,
                    kind + " shows only the pinned app and retains keyboard search.");
                var other = vm.StartApps.First(app => app.Id != vm.StartSearchResults[0].Id);
                LauncherShortcut(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
                var originalPin = host.FocusManager?.GetFocusedElement() as Button;
                var originalId = vm.StartSearchResults[0].Id;
                LauncherShortcut(Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
                Check(originalPin?.ContextMenu is { IsOpen: true } pinMenu &&
                    pinMenu.Items.OfType<MenuItem>().Single() is { IsFocused: true } unpin &&
                    Equals(unpin.CommandParameter, originalId) && Equals(unpin.Header, LocalizedText.Get("shell.taskbar.unpin")),
                    kind + " Shift+F10 focuses Unpin on the selected tile.");
                LauncherShortcut(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
                Check(vm.IsStartOpen && originalPin is { IsFocused: true, ContextMenu.IsOpen: false },
                    kind + " Escape returns from the pin menu to the application.");
                LauncherShortcut(Key.Apps, PhysicalKey.ContextMenu, RawInputModifiers.None);
                Check(originalPin?.ContextMenu is { IsOpen: true } reopened &&
                    reopened.Items.OfType<MenuItem>().Single() is { IsFocused: true } current &&
                    Equals(current.CommandParameter, originalId) && Equals(current.Header, LocalizedText.Get("shell.taskbar.unpin")),
                    kind + " The menu key focuses the current pin action after key release.");
                LauncherShortcut(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
                Check(vm.IsStartOpen && originalPin is { IsFocused: true, ContextMenu.IsOpen: false },
                    kind + " Dismissing the menu key popup restores the tile without closing the launcher.");
                settings.PinnedAppIds = [other.Id.Value, originalId.Value];
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(vm.StartSearchResults.Count == 2 && originalPin is { IsFocused: true } &&
                    originalPin.DataContext is AppEntryViewModel pinnedApp && pinnedApp.Id == originalId,
                    kind + " keeps the focused pin when another pin is inserted ahead of it.");
                settings.PinnedAppIds = [originalId.Value, other.Id.Value];
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(host.FocusManager?.GetFocusedElement() is Button { DataContext: AppEntryViewModel movedApp } &&
                    movedApp.Id == originalId, kind + " follows the focused application through pin reordering.");
                settings.PinnedAppIds = [other.Id.Value];
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(search.IsFocused && vm.StartSearchResults.Single().Id == other.Id,
                    kind + " restores search focus when only the focused application is unpinned.");
                settings.PinnedAppIds = savedPins;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                var wideId = new string(other.Id.Value.Select(c => c is >= '!' and <= '~' ? (char)(c + 0xFEE0) : c).ToArray());
                search.Text = wideId;
                Dispatcher.UIThread.RunJobs();
                Check(vm.StartSearchResults.First().Id == other.Id && vm.StartSearchQuery == wideId,
                    kind + " matches full-width IDs without rewriting the search field.");
                search.Text = other.Id.Value;
                Dispatcher.UIThread.RunJobs();
                Check(vm.StartSearchResults.First().Id == other.Id, kind + " searches beyond pinned applications.");
                void LauncherShortcut(Key key, PhysicalKey code, RawInputModifiers modifiers)
                {
                    host.KeyPress(key, modifiers, code, null);
                    host.KeyRelease(key, modifiers, code, null);
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                }
                foreach (var modifier in new[] { RawInputModifiers.Control, RawInputModifiers.Meta })
                {
                    host.UpdateLayout();
                    LauncherShortcut(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
                    Check(!search.IsFocused, kind + " moves into a filtered result.");
                    LauncherShortcut(Key.F, PhysicalKey.F, modifier);
                    Check(search.IsFocused && search.SelectedText == other.Id.Value,
                        kind + " returns to the existing query with " + modifier + "+F.");
                    LauncherShortcut(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
                    Check(!search.IsFocused, kind + " focuses the result before selecting the query.");
                    LauncherShortcut(Key.A, PhysicalKey.A, modifier);
                    Check(search.IsFocused && search.SelectedText == other.Id.Value && vm.IsStartOpen,
                        kind + " selects the entire launcher query with " + modifier + "+A.");
                }
                LauncherShortcut(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
                LauncherShortcut(Key.F3, PhysicalKey.F3, RawInputModifiers.None);
                Check(search.IsFocused && search.SelectedText == other.Id.Value, kind + " selects the query with F3.");
                LauncherShortcut(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
                LauncherShortcut(Key.Back, PhysicalKey.Backspace, RawInputModifiers.Control);
                Check(search.IsFocused && vm.StartSearchQuery.Length < other.Id.Value.Length - 1 && vm.IsStartOpen,
                    kind + " deletes a word from a focused result and resumes editing.");
                LauncherShortcut(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
                Check(!search.IsFocused, kind + " starts undo on the matching application.");
                LauncherShortcut(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
                Check(search.IsFocused && vm.IsStartOpen && search.Text == other.Id.Value,
                    kind + " can undo word deletion from a launcher result.");
                LauncherShortcut(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
                LauncherShortcut(Key.Back, PhysicalKey.Backspace, RawInputModifiers.None);
                Check(search.IsFocused && vm.StartSearchQuery == other.Id.Value[..^1] && vm.IsStartOpen,
                    kind + " edits the query from a result without activating it.");
                LauncherShortcut(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
                LauncherShortcut(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
                Check(vm.StartSearchResults.Count == 1 && vm.CanShowAllApps && search.IsFocused,
                    kind + " restores pins after clearing search with Alt+Left.");
                var clearDraft = shell.View.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ClearLauncherSearch");
                void CheckSeparateActions(string name)
                {
                    var toggle = shell.View.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
                    var label = Avalonia.Automation.AutomationProperties.GetName(toggle);
                    Check(toggle.Bounds.Width == 38 && !string.IsNullOrWhiteSpace(label) &&
                        Equals(ToolTip.GetTip(toggle), label) && toggle.Content is StackPanel content &&
                        !content.Children.OfType<TextBlock>().Single().IsVisible &&
                        content.Children.OfType<Viewbox>().Single().IsEffectivelyVisible,
                        kind + " exposes a named icon for " + name + " in a narrow launcher.");
                    var clearEdge = clearDraft.TranslatePoint(new Point(clearDraft.Bounds.Width, 0), host)!.Value;
                    var toggleEdge = toggle.TranslatePoint(default, host)!.Value;
                    Check(toggle.IsEffectivelyVisible && clearDraft.Bounds.Width >= 32 && search.Bounds.Width > 60 &&
                        clearEdge.X <= toggleEdge.X && toggleEdge.X + toggle.Bounds.Width <= host.Bounds.Width,
                        kind + " keeps clear and " + name + " separate in narrow search.");
                }
                host.Width = 320;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                var emptyWidth = search.Bounds.Width;
                var searchGlyph = shell.View.GetVisualDescendants().OfType<Viewbox>().Single(v => v.Name == "LauncherSearchGlyph");
                var matchCount = shell.View.GetVisualDescendants().OfType<Viewbox>().Single(v => v.Name == "LauncherMatchCount");
                Check(!matchCount.IsVisible && !searchGlyph.IsHitTestVisible && searchGlyph.IsEffectivelyVisible &&
                    searchGlyph.TranslatePoint(new Point(searchGlyph.Bounds.Width, 0), search)!.Value.X <= search.Padding.Left,
                    kind + " keeps the search icon outside the editable text.");
                search.Text = "   ";
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                CheckSeparateActions("ShowAllLauncherApps");
                Check(search.Bounds.Width == emptyWidth &&
                    clearDraft.TranslatePoint(default, search)!.Value.X >= search.Bounds.Width - search.Padding.Right &&
                    clearDraft.TranslatePoint(new Point(clearDraft.Bounds.Width, 0), search)!.Value.X <= search.Bounds.Width &&
                    search.Bounds.Width - search.Padding.Left - search.Padding.Right >= 48,
                    kind + " keeps a stable input width and a separate inline clear target.");
                Check(clearDraft.IsEffectivelyVisible && vm.CanShowAllApps && vm.StartSearchResults.Count == 1,
                    kind + " keeps the All apps action and pinned list available for a whitespace draft.");
                LauncherShortcut(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
                Check(!clearDraft.IsVisible && search.IsFocused && vm.CanShowAllApps && vm.StartSearchQuery.Length == 0,
                    kind + " clears whitespace before leaving pins.");
                LauncherShortcut(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
                Check(vm.IsStartOpen && vm.CanShowPinnedApps && search.IsFocused,
                    kind + " returns from pins to the full launcher with Alt+Left.");
                SwitchList("ShowLauncherPins");
                search.Text = other.Id.Value;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(matchCount.IsEffectivelyVisible && !searchGlyph.IsVisible && !matchCount.IsHitTestVisible &&
                    matchCount.Child is Border { Child: TextBlock number } && number.Text == vm.StartSearchResults.Count.ToString() &&
                    Avalonia.Automation.AutomationProperties.GetName(number) ==
                        LocalizedText.Format("shell.launcher.match_count", vm.StartSearchResults.Count) &&
                    matchCount.TranslatePoint(new Point(matchCount.Bounds.Width, 0), search)!.Value.X <= search.Padding.Left,
                    kind + " shows the localized result count inside the search glyph slot.");
                Check(matchCount.Child is Border { Child: TextBlock { Foreground: Avalonia.Media.ISolidColorBrush ink },
                        Background: Avalonia.Media.ISolidColorBrush counterSurface } &&
                    Contrast(ink.Color, counterSurface.Color) >= 4.5 && search.Bounds.Width - search.Padding.Left - search.Padding.Right >= 48,
                    $"{kind} {language} result count has readable contrast and leaves room for typing at 320 DIP.");
                using (var snapshot = new RenderTargetBitmap(new PixelSize(320, (int)host.Height)))
                {
                    snapshot.Render(host);
                    snapshot.Save(Path.Combine(directory, $"{kind}-matches-{language}-{dark}.png"), new PngBitmapEncoderOptions());
                }
                LauncherShortcut(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
                LauncherShortcut(Key.BrowserBack, PhysicalKey.BrowserBack, RawInputModifiers.Control);
                Check(!search.IsFocused && vm.StartSearchQuery == other.Id.Value,
                    kind + " leaves modified Back to the focused result.");
                host.KeyPress(Key.BrowserBack, RawInputModifiers.None, PhysicalKey.BrowserBack, null);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                LauncherShortcut(Key.BrowserBack, PhysicalKey.BrowserBack, RawInputModifiers.None);
                Check(vm.CanShowAllApps && vm.StartSearchQuery.Length == 0 && search.IsFocused,
                    kind + " holding Browser Back clears only the query and restores focus.");
                void SideButton(MouseButton button)
                {
                    var point = search.TranslatePoint(new Point(12, 12), host)!.Value;
                    host.MouseDown(point, button);
                    host.MouseUp(point, button);
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                }
                SideButton(MouseButton.XButton2);
                Check(vm.CanShowAllApps, kind + " keeps pins on mouse Forward.");
                SideButton(MouseButton.XButton1);
                Check(vm.IsStartOpen && vm.CanShowPinnedApps && search.IsFocused,
                    kind + " returns from pins to the full launcher with mouse Back.");
                search.Text = " ";
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                CheckSeparateActions("ShowLauncherPins");
                Check(clearDraft.IsEffectivelyVisible && vm.CanShowPinnedApps && vm.StartSearchResults.SequenceEqual(vm.StartApps),
                    kind + " keeps the pinned apps action and full list available for a whitespace draft.");
                LauncherShortcut(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
                search.Text = "　";
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                SwitchList("ClearLauncherSearch");
                host.Width = 560;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                var expandedToggle = shell.View.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ShowLauncherPins");
                Check(expandedToggle.Content is StackPanel expanded &&
                    expanded.Children.OfType<TextBlock>().Single() is { IsEffectivelyVisible: true } listCaption &&
                    listCaption.Text == Avalonia.Automation.AutomationProperties.GetName(expandedToggle),
                    kind + " restores the localized list label when the search row grows.");
                Check(search.IsFocused && vm.StartSearchQuery.Length == 0 && vm.CanShowPinnedApps,
                    kind + " clicking clear removes full-width whitespace without switching lists.");
                SwitchList("ShowLauncherPins");
                SwitchList("ShowAllLauncherApps");
                Check(vm.StartSearchResults.SequenceEqual(vm.StartApps), kind + " restores full catalog order.");
                var savedCatalog = vm.StartApps.ToArray();
                vm.StartApps.Clear();
                vm.ShowLauncherPins(false);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                var noApps = shell.View.GetVisualDescendants().OfType<TextBlock>()
                    .Single(text => text.Text == LocalizedText.Get("shell.launcher.empty_catalog") && text.IsEffectivelyVisible);
                Check(!vm.HasNoSearchMatches && !vm.HasFilteredMatches && search.IsFocused,
                    kind + " distinguishes an empty catalog from a failed search.");
                foreach (var entry in savedCatalog) vm.StartApps.Add(entry);
                vm.ShowLauncherPins(false);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(!noApps.IsEffectivelyVisible && vm.StartSearchResults.SequenceEqual(savedCatalog),
                    kind + " removes the empty notice when the catalog returns.");
                search.Text = "no-matching-application-in-this-catalog";
                Dispatcher.UIThread.RunJobs();
                var empty = shell.View.GetVisualDescendants().OfType<TextBlock>()
                    .Single(text => text.Text == LocalizedText.Get("shell.launcher.no_matching_apps") && text.IsEffectivelyVisible);
                void CheckNotice(Control content, string state)
                {
                    if (kind != "macos") return;
                    var surface = content.GetVisualAncestors().OfType<Border>()
                        .Single(border => border.Name == "LauncherNotice" + state);
                    Check(surface.IsEffectivelyVisible &&
                        surface.Background is Avalonia.Media.ISolidColorBrush { Color.A: 255, Opacity: 1 } &&
                        content.TranslatePoint(default, surface) is { } origin &&
                        new Rect(surface.Bounds.Size).Contains(new Rect(origin, content.Bounds.Size)),
                        $"Launchpad gives {state} an opaque surface in {language}.");
                    using var snapshot = new RenderTargetBitmap(new PixelSize((int)host.Bounds.Width, (int)host.Bounds.Height));
                    snapshot.Render(host);
                    snapshot.Save(Path.Combine(directory, $"launchpad-{state}-{language}-{dark}.png"), new PngBitmapEncoderOptions());
                }
                CheckNotice(empty, nameof(vm.HasNoSearchMatches));
                var point = empty.TranslatePoint(default, host);
                Check(point is { } position && position.X >= 0 && position.X + empty.Bounds.Width <= host.ClientSize.Width,
                    kind + " keeps localized empty results inside the narrow window.");
                var clear = shell.View.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ClearLauncherSearch");
                var launcher = search.GetVisualAncestors().OfType<Control>().First(control =>
                    KeyboardNavigation.GetTabNavigation(control) == KeyboardNavigationMode.Cycle);
                void CheckCycle(Button[] targets)
                {
                    foreach (var reverse in new[] { false, true })
                    {
                        var modifiers = reverse ? RawInputModifiers.Shift : RawInputModifiers.None;
                        var visited = false;
                        for (var step = 0; step < targets.Length + 24; step++)
                        {
                            host.KeyPress(Key.Tab, modifiers, PhysicalKey.Tab, null);
                            host.KeyRelease(Key.Tab, modifiers, PhysicalKey.Tab, null);
                            Dispatcher.UIThread.RunJobs();
                            if (!launcher.IsKeyboardFocusWithin)
                                throw new Exception(kind + " Tab escaped to the desktop.");
                            if (search.IsFocused) break;
                            if (targets.Any(b => b.IsFocused)) visited = true;
                        }
                        Check(search.IsFocused && visited, kind + " Tab cycles through visible launcher actions.");
                    }
                }
                CheckCycle([clear]);
                var before = ((Avalonia.Media.ISolidColorBrush)empty.Foreground!).Color;
                var alternate = language == "ja-JP" ? "en-US" : "ja-JP";
                settings.Language = alternate;
                settings.Appearance = settings.Appearance with { Mode = dark ? ThemeKind.Light : ThemeKind.Dark };
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(vm.IsStartOpen && search.IsFocused && search.Text == "no-matching-application-in-this-catalog",
                    kind + " keeps the search and keyboard focus through live language and theme changes.");
                Check(search.PlaceholderText == LocalizedText.Get("shell.launcher.search_applications")
                    && Avalonia.Automation.AutomationProperties.GetName(search) == search.PlaceholderText
                    && Equals(ToolTip.GetTip(clear), LocalizedText.Get("shell.launcher.clear_search"))
                    && empty.Text == LocalizedText.Get("shell.launcher.no_matching_apps"),
                    kind + " updates search labels and empty state without reopening.");
                Check(empty.Foreground is Avalonia.Media.ISolidColorBrush after && before != after.Color,
                    kind + " changes foreground on an open launcher.");
                var labelKey = kind switch
                {
                    "ubuntu" => "shell.launcher.show_applications",
                    "macos" => "shell.launcher.launchpad",
                    _ => "shell.launcher.start"
                };
                Check(shell.View.GetVisualDescendants().OfType<Button>().Any(button =>
                    Equals(ToolTip.GetTip(button), LocalizedText.Get(labelKey)) &&
                    Avalonia.Automation.AutomationProperties.GetName(button) == LocalizedText.Get(labelKey)),
                    kind + " updates the launcher button tooltip and accessible name.");
                if (kind == "macos")
                {
                    var windowMenu = shell.View.GetVisualDescendants().OfType<Button>()
                        .Single(button => Equals(button.Content, LocalizedText.Get("shell.macos.menu.window")));
                    var commands = windowMenu.ContextMenu!.Items.OfType<MenuItem>().ToArray();
                    Check(windowMenu.Focus(), "The Window menu is keyboard accessible.");
                    LauncherShortcut(Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.None);
                    Check(commands.Last().IsFocused, "Up enters Window at its last command.");
                    LauncherShortcut(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
                    Check(windowMenu.IsFocused && !windowMenu.ContextMenu.IsOpen, "Escape returns to Window.");
                    Check(Equals(commands[0].Header, LocalizedText.Get("shell.overview.title")) &&
                        commands[1].Header is TextBlock fullScreen && fullScreen.Text == vm.HostFullScreenMenuText,
                        "The macOS Window menu follows language changes without toggling full screen.");
                }
                settings.Language = language;
                settings.Appearance = settings.Appearance with { Mode = dark ? ThemeKind.Dark : ThemeKind.Light };
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                var beforeClearEdit = search.Text;
                Check(clear.Focus(), "Clear search is reachable from the keyboard.");
                host.KeyTextInput("界");
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(search.IsFocused && search.Text == beforeClearEdit + "界", "Typing on Clear resumes the query.");
                Check(clear.Focus(), "Clear is still reachable after editing.");
                LauncherShortcut(Key.Back, PhysicalKey.Backspace, RawInputModifiers.None);
                Check(search.IsFocused && search.Text == beforeClearEdit, "Backspace on Clear edits without discarding the query.");
                var click = clear.TranslatePoint(new Point(clear.Bounds.Width / 2, clear.Bounds.Height / 2), host)!.Value;
                host.MouseDown(click, MouseButton.Left);
                host.MouseUp(click, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Check(vm.IsStartOpen && search.IsFocused && !clear.IsVisible && vm.StartSearchResults.Count > 0,
                    kind + " clears search and returns focus without dismissing the launcher.");
                host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                host.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                Check(host.FocusManager?.GetFocusedElement() is Button, kind + " moves from search into results.");
                host.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
                host.KeyRelease(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
                Check(search.IsFocused, kind + " returns from the first result to search.");
                search.Text = "SERVER";
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                search.SelectAll();
                Move(Key.Down, PhysicalKey.ArrowDown);
                Check(!search.IsFocused, kind + " moves to a result before typing.");
                host.KeyTextInput("　proxy");
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(search.IsFocused && search.Text == "SERVER　proxy" && search.CaretIndex == search.Text.Length,
                    kind + " appends committed text from a tile without replacing a previously selected query.");
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(vm.StartSearchResults.Any(app => app.Id.Value == "relaxkonos.proxy-server"),
                    kind + " matches reordered keywords in application IDs.");
                search.Text = "RELAXKONOS.PROXY-SERVER";
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(vm.StartSearchResults.First().Id.Value == "relaxkonos.proxy-server",
                    kind + " matches a full app ID independently of display language.");
                Move(Key.Down, PhysicalKey.ArrowDown);
                var focusedResult = host.FocusManager?.GetFocusedElement() as Button;
                vm.PopulateDesktop();
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(focusedResult is { IsFocused: true } && focusedResult.Classes.Contains("launcher-app"),
                    kind + " keeps the focused result when the catalog refresh leaves matches unchanged.");
                DesktopShellSwitchChecks.CheckLauncherFeedback(host, focusedResult!);
                var proxy = vm.StartSearchResults.First();
                var desktopIcon = shell.View.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.Classes.Contains("desktop-shortcut") && ReferenceEquals(button.DataContext, proxy));
                foreach (var readiness in new[] { ComponentAvailabilityKind.Installed, ComponentAvailabilityKind.NotRequired, ComponentAvailabilityKind.Missing })
                {
                    availability.Set(readiness);
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    var badge = readiness != ComponentAvailabilityKind.NotRequired;
                    var caption = badge ? $"{proxy.DisplayName} · {proxy.AvailabilityText.Resolve()}" : proxy.DisplayName;
                    Check(focusedResult!.IsFocused && Equals(ToolTip.GetTip(focusedResult), caption) &&
                        Avalonia.Automation.AutomationProperties.GetName(focusedResult) == caption &&
                        focusedResult.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                            block.IsEffectivelyVisible && block.Text == proxy.AvailabilityText.Resolve()) == badge,
                        $"{kind} updates the focused result and its accessible label for {readiness}.");
                    Check(focusedResult.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                        block.Text == proxy.DisplayName && block.MaxLines == 2),
                        $"{kind} preserves two title lines across status changes to {readiness}.");
                    var marker = desktopIcon.GetVisualDescendants().OfType<DesktopAvailabilityBadge>()
                        .SingleOrDefault(item => item.IsVisible);
                    Check(Equals(ToolTip.GetTip(desktopIcon), caption) &&
                        Avalonia.Automation.AutomationProperties.GetName(desktopIcon) == caption &&
                        (marker != null) == badge &&
                        (marker == null || (marker.CanOpen == proxy.IsReady && marker.Bounds.Size == new Size(16, 16))),
                        $"{kind} updates the desktop badge and tooltip for {readiness}.");
                }
                vm.StartSearchQuery = "no-matching-application-in-this-catalog";
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(search.IsFocused && search.Text == vm.StartSearchQuery && vm.HasNoSearchMatches,
                    kind + " returns focus to the search field when the focused result disappears.");
                search.Text = "";
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                // Both grids now fit all six apps at 560 px. Keep a third row off screen
                // for paging and scroll restoration checks.
                if (kind is "macos" or "ubuntu")
                {
                    host.Width = 320;
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                }
                var results = shell.View.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.Classes.Contains("launcher-app") && b.IsEffectivelyVisible).ToArray();
                void Move(Key key, PhysicalKey code)
                {
                    host.KeyPress(key, RawInputModifiers.None, code, null);
                    host.KeyRelease(key, RawInputModifiers.None, code, null);
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                }
                Move(Key.Down, PhysicalKey.ArrowDown);
                Move(Key.End, PhysicalKey.End);
                Check(results[^1].IsFocused, kind + " End focuses the last result.");
                Move(Key.Home, PhysicalKey.Home);
                Check(results[0].IsFocused, kind + " Home returns to the first result.");
                Move(Key.PageUp, PhysicalKey.PageUp);
                Check(results[0].IsFocused, kind + " Page Up stays in the first row.");
                Move(Key.PageDown, PhysicalKey.PageDown);
                Check(results.Skip(1).Any(button => button.IsFocused), kind + " Page Down advances through the catalog.");
                Move(Key.PageUp, PhysicalKey.PageUp);
                Check(results[0].IsFocused, kind + " Page Up returns to the first result.");
                if (kind == "windows")
                {
                    Move(Key.Down, PhysicalKey.ArrowDown);
                    Check(results[1].IsFocused, "Windows Down moves one list entry.");
                    Move(Key.Up, PhysicalKey.ArrowUp);
                }
                else
                {
                    Move(Key.Right, PhysicalKey.ArrowRight);
                    Check(results[1].IsFocused, kind + " Right moves within a grid row.");
                }
                Move(Key.Up, PhysicalKey.ArrowUp);
                Check(search.IsFocused, kind + " Up from the top row returns to search.");
                CheckCycle(results);
                var listScroll = results[^1].GetVisualAncestors().OfType<ScrollViewer>().First();
                Move(Key.Down, PhysicalKey.ArrowDown);
                Move(Key.End, PhysicalKey.End);
                Check(results[^1].IsFocused && listScroll.Offset.Y > 0,
                    $"{kind} End scrolls the catalog ({results.Length} apps, extent {listScroll.Extent}, viewport {listScroll.Viewport}).");
                listScroll.Offset = default;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                // Simulate an older catalog order. Refresh must reconcile the first two tiles only.
                var firstApp = vm.StartSearchResults[0];
                vm.StartSearchResults.Move(0, 1);
                vm.PopulateDesktop();
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(vm.StartSearchResults[0] == firstApp && results[^1].IsFocused && listScroll.Offset.Y < 1,
                    kind + " preserves manual scrolling while other launcher entries reorder.");
                Move(Key.End, PhysicalKey.End);
                Check(results[^1].IsFocused && listScroll.Offset.Y > 0,
                    kind + " End reveals the retained launcher focus after a catalog refresh.");
                LauncherShortcut(Key.F, PhysicalKey.F, RawInputModifiers.Control);
                var catalogPosition = listScroll.Offset.Y;
                Check(catalogPosition > 0 && search.IsFocused, kind + " starts a search from a scrolled catalog.");
                Move(Key.PageDown, PhysicalKey.PageDown);
                Check(results[^1].IsFocused && Math.Abs(listScroll.Offset.Y - catalogPosition) < 1,
                    kind + " Page Down from search enters the last visible result.");
                LauncherShortcut(Key.F, PhysicalKey.F, RawInputModifiers.Control);
                var firstComplete = results.First(button => button.TranslatePoint(default, listScroll) is { } origin &&
                    origin.Y >= -0.5 && origin.Y + button.Bounds.Height <= listScroll.Viewport.Height + 0.5);
                Move(Key.PageUp, PhysicalKey.PageUp);
                Check(firstComplete.IsFocused && Math.Abs(listScroll.Offset.Y - catalogPosition) < 1,
                    kind + " Page Up from search enters the first complete result on this page.");
                LauncherShortcut(Key.F, PhysicalKey.F, RawInputModifiers.Control);
                search.Text = "no-match-in-catalog";
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(vm.HasNoSearchMatches && listScroll.Offset.Y == 0, kind + " resets the filtered viewport.");
                search.Text = vm.StartApps.SelectMany(app => app.Id.ToString().ToCharArray().Distinct())
                    .GroupBy(character => character).MaxBy(group => group.Count())!.Key.ToString();
                search.ClearSelection();
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                var retainedQuery = search.Text;
                Move(Key.Up, PhysicalKey.ArrowUp);
                Check(listScroll.GetVisualDescendants().OfType<Button>()
                    .Last(b => b.Classes.Contains("launcher-app") && b.IsEffectivelyVisible && b.IsEffectivelyEnabled).IsFocused
                    && listScroll.Offset.Y > 0 && search.Text == retainedQuery,
                    kind + " Up from search reveals the last match and preserves the query.");
                Move(Key.Down, PhysicalKey.ArrowDown);
                Check(search.IsFocused && search.SelectedText == retainedQuery,
                    kind + " Down from the final row selects the query for editing.");
                LauncherShortcut(Key.F, PhysicalKey.F, RawInputModifiers.Control);
                search.ClearSelection();
                listScroll.ScrollToEnd();
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                var filteredPosition = listScroll.Offset.Y;
                Move(Key.Down, PhysicalKey.ArrowDown);
                Check(filteredPosition > 0 && listScroll.IsKeyboardFocusWithin && Math.Abs(listScroll.Offset.Y - filteredPosition) < 1,
                    kind + $" Down enters the visible search results after scrolling ({filteredPosition} -> {listScroll.Offset.Y}).");
                LauncherShortcut(Key.F, PhysicalKey.F, RawInputModifiers.Control);
                search.Text = "relaxkonos.proxy-server";
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                LauncherShortcut(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
                Check(search.IsFocused && search.Text == "" && Math.Abs(listScroll.Offset.Y - catalogPosition) < 1,
                    kind + " restores the catalog position after refining and clearing search.");
                search.Text = "relaxkonos.proxy-server";
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                var clearQueryPoint = clear.TranslatePoint(new Point(clear.Bounds.Width / 2, clear.Bounds.Height / 2), host)!.Value;
                host.MouseDown(clearQueryPoint, MouseButton.Left);
                host.MouseUp(clearQueryPoint, MouseButton.Left);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(search.IsFocused && !clear.IsVisible && Math.Abs(listScroll.Offset.Y - catalogPosition) < 1,
                    kind + " clearing by pointer restores the same catalog position.");
                Move(Key.Down, PhysicalKey.ArrowDown);
                Check(listScroll.IsKeyboardFocusWithin && Math.Abs(listScroll.Offset.Y - catalogPosition) < 1,
                    kind + " Down enters the visible catalog without discarding the restored position.");
                LauncherShortcut(Key.F, PhysicalKey.F, RawInputModifiers.Control);
                search.Text = "relaxkonos.proxy-server";
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Move(Key.Escape, PhysicalKey.Escape);
                Check(!RelaxKonOS.UI.NativeSurfaceLayer.GetFlyoutOpen(coveredHost!),
                    kind + " releases native surfaces when Escape dismisses the launcher.");
                opener.Command!.Execute(null);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(search.IsFocused && string.IsNullOrEmpty(search.Text) && listScroll.Offset.Y == 0,
                    kind + " reopening after dismissing search starts at the top.");
                Move(Key.Down, PhysicalKey.ArrowDown);
                Move(Key.End, PhysicalKey.End);
                Check(listScroll.Offset.Y > 0, kind + " the reopened catalog can scroll again.");
                Move(Key.Escape, PhysicalKey.Escape);
                Check(opener.Focus(), kind + " focuses the launcher button before opening filter settings.");
                Move(Key.Enter, PhysicalKey.Enter);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(search.IsFocused && listScroll.Offset.Y == 0,
                    kind + " reopening an unfiltered launcher starts at the top.");
                search.Text = "relaxkonos.proxy-server";
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Move(Key.Down, PhysicalKey.ArrowDown);
                Check(host.FocusManager?.GetFocusedElement() is Button { DataContext: AppEntryViewModel selected }
                    && selected.Id == proxy.Id, kind + " focuses the application before filtering.");
                settings.OnlyReadyApplications = true;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(search.IsFocused && search.SelectedText == "relaxkonos.proxy-server",
                    kind + " selects the query when the readiness filter removes the focused application.");
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                var configure = shell.View.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ConfigureLauncherFilter");
                CheckNotice(configure, nameof(vm.HasFilteredMatches));
                Check(configure.IsEffectivelyVisible && configure.Classes.Contains("primary") && !vm.HasNoSearchMatches && vm.StartSearchResults.Count == 0,
                    kind + " distinguishes filtered applications from unmatched searches.");
                windows.Attach(surfaces.Surfaces!.WindowHost);
                var overlays = new DesktopShellOverlayService();
                overlays.ConfigureDisplay(vm, applications);
                var openSettings = vm.RequestOpenDesktopDisplaySettingsAsync!;
                var requests = 0;
                vm.RequestOpenDesktopDisplaySettingsAsync = focusReadyApps =>
                {
                    Check(focusReadyApps, kind + " targets the readiness filter.");
                    requests++;
                    return openSettings(focusReadyApps);
                };
                Check(Equals(configure.Content, LocalizedText.Get("shell.launcher.adjust_filter")),
                    kind + " names the filter action.");
                Check(Avalonia.Automation.AutomationProperties.GetHelpText(configure) == LocalizedText.Get("shell.launcher.filtered_apps"),
                    "Filter settings expose the reason for hidden matches.");
                Move(Key.Up, PhysicalKey.ArrowUp);
                Check(configure.IsFocused && requests == 0, "Up reaches the only available filter action.");
                Move(Key.Down, PhysicalKey.ArrowDown);
                Check(search.IsFocused && requests == 0, "Down returns to search without changing filters.");
                Move(Key.Down, PhysicalKey.ArrowDown);
                Check(configure.IsFocused && requests == 0, kind + " Down reaches filter settings without opening them.");
                Move(Key.Back, PhysicalKey.Backspace);
                Check(search.IsFocused && search.Text == "relaxkonos.proxy-serve" && requests == 0,
                    kind + " Backspace edits a filtered query without opening settings.");
                Move(Key.Down, PhysicalKey.ArrowDown);
                Check(configure.IsFocused, kind + " keeps the filter action reachable for a partial match.");
                void PasteSuffix(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
                {
                    e.Handled = true;
                    search.SelectedText = "r";
                }
                search.PastingFromClipboard += PasteSuffix;
                host.KeyPress(Key.Insert, RawInputModifiers.Shift, PhysicalKey.Insert, null);
                host.KeyRelease(Key.Insert, RawInputModifiers.Shift, PhysicalKey.Insert, null);
                search.PastingFromClipboard -= PasteSuffix;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(search.IsFocused && search.Text == "relaxkonos.proxy-server" && requests == 0,
                    kind + " Shift+Insert on the filter action pastes into search.");
                Move(Key.Down, PhysicalKey.ArrowDown);
                Move(Key.Back, PhysicalKey.Backspace);
                Move(Key.Down, PhysicalKey.ArrowDown);
                host.KeyTextInput("r");
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(search.IsFocused && search.Text == "relaxkonos.proxy-server" && requests == 0,
                    kind + " typing on the filter action appends to the query.");
                Move(Key.Down, PhysicalKey.ArrowDown);
                Move(Key.Up, PhysicalKey.ArrowUp);
                Check(search.IsFocused && search.Text == "relaxkonos.proxy-server" && requests == 0,
                    kind + " Up returns from filter settings with the query intact.");
                Move(Key.Down, PhysicalKey.ArrowDown);
                availability.Set(ComponentAvailabilityKind.Installed);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(!configure.IsEffectivelyVisible && search.IsFocused && search.SelectedText == "relaxkonos.proxy-server" &&
                    vm.StartSearchResults.Any(app => app.Id == proxy.Id) && requests == 0,
                    kind + " restores search focus when the application becomes ready.");
                availability.Set(ComponentAvailabilityKind.Missing);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Move(Key.Down, PhysicalKey.ArrowDown);
                Move(Key.Enter, PhysicalKey.Enter);
                Check(requests == 1 && !vm.IsStartOpen && settings.OnlyReadyApplications,
                    kind + " opens display settings without changing the readiness filter.");
                var display = host.GetVisualDescendants().OfType<DesktopDisplayDialogs>().Single();
                Check(display.FindControl<CheckBox>("ReadyAppsToggle") is { IsFocused: true, IsChecked: true },
                    kind + " focuses the active readiness toggle in the host dialog.");
                Move(Key.Escape, PhysicalKey.Escape);
                var closeDeadline = DateTime.UtcNow.AddSeconds(3);
                while (display.IsAttachedToVisualTree() && DateTime.UtcNow < closeDeadline)
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(1);
                }
                Check(!display.IsAttachedToVisualTree() && opener.IsFocused && settings.OnlyReadyApplications,
                    $"{kind} closing filter settings restores the opener (focused={host.FocusManager?.GetFocusedElement()}, attached={display.IsAttachedToVisualTree()}, ready={settings.OnlyReadyApplications}).");
                vm.RequestOpenDesktopDisplaySettingsAsync = null;
                settings.OnlyReadyApplications = false;
                opener.Command!.Execute(null);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                search.Text = "missing";
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(!matchCount.IsVisible && searchGlyph.IsEffectivelyVisible && vm.StartSearchResults.Count == 0,
                    kind + " restores the search glyph when no applications match.");
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Check(vm.IsStartOpen && search.IsFocused && search.SelectedText == "missing",
                    kind + " Enter selects the unmatched launcher query without launching.");
                host.KeyTextInput("proxy");
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(vm.IsStartOpen && search.IsFocused && search.Text == "proxy" && vm.StartSearchResults.Count > 0,
                    kind + " typing replaces an unmatched query and restores matches.");
                Move(Key.Escape, PhysicalKey.Escape);
                Check(!vm.IsStartOpen && opener.IsFocused, kind + " Escape returns focus to the original launcher button.");
                foreach (var mouseBack in new[] { false, true })
                {
                    opener.Command!.Execute(null);
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    Check(vm.IsStartOpen && search.IsFocused, kind + " opens at the launcher root.");
                    if (mouseBack) SideButton(MouseButton.XButton1);
                    else LauncherShortcut(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
                    Check(!vm.IsStartOpen && opener.IsFocused, kind + " Back at root returns to the opener.");
                }
                Console.WriteLine($"PASS: narrow launcher {kind} {language} dark={dark}");
                Check(string.IsNullOrEmpty(vm.StartSearchQuery), kind + " clears the query on dismissal.");
                if (kind == "windows")
                {
                    var taskView = shell.View.GetVisualDescendants().OfType<Button>()
                        .Single(b => Equals(ToolTip.GetTip(b), LocalizedText.Get("shell.launcher.task_view")));
                    opener.Focus();
                    Move(Key.Enter, PhysicalKey.Enter);
                    search.Text = "notes";
                    overviewAvailable = false;
                    taskView.Focus();
                    Move(Key.Enter, PhysicalKey.Enter);
                    Check(overviewCalls == 1 && vm.IsStartOpen && search.Text == "notes",
                        "Unavailable Task View preserves Start search.");
                    var hint = Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout(taskView) as Flyout;
                    Check(hint is { IsOpen: true, Content: TextBlock message } &&
                        message.Text == LocalizedText.Get("shell.overview.empty"),
                        "Task View explains an empty window list in " + language);
                    Move(Key.Escape, PhysicalKey.Escape);
                    Check(!hint!.IsOpen && taskView.IsFocused && vm.IsStartOpen && search.Text == "notes",
                        "Escape closes only the empty Task View hint and returns to its button.");
                    search.Focus();
                    var taskPoint = taskView.TranslatePoint(new Point(taskView.Bounds.Width / 2, taskView.Bounds.Height / 2), host)!.Value;
                    host.MouseDown(taskPoint, MouseButton.Left);
                    host.MouseUp(taskPoint, MouseButton.Left);
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    Check(overviewCalls == 2 && hint.IsOpen && vm.IsStartOpen && search.Text == "notes",
                        "Clicking empty Task View does not dismiss Start on pointer press.");
                    Move(Key.BrowserBack, PhysicalKey.BrowserBack);
                    Check(!hint.IsOpen && taskView.IsFocused && vm.IsStartOpen && search.Text == "notes",
                        "Back returns from the hint without clearing the search.");
                    overviewAvailable = true;
                    taskView.Focus();
                    Move(Key.Enter, PhysicalKey.Enter);
                    Check(overviewCalls == 3 && !hint.IsOpen && !vm.IsStartOpen && string.IsNullOrEmpty(vm.StartSearchQuery),
                        "Task View dismisses Start once overview opens.");
                }
                if (kind == "macos")
                {
                    var topBar = shell.View.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "MacosTopBar");
                    var launchers = topBar.GetVisualDescendants().OfType<Button>()
                        .Where(button => button.Command == vm.ToggleStartCommand).ToArray();
                    foreach (var width in new[] { 800, 799 })
                    {
                        host.Width = 1000;
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        Check(launchers.Last().Focus(), "The wide Launchpad shortcut receives focus before opening.");
                        Move(Key.Enter, PhysicalKey.Enter);
                        Check(vm.IsStartOpen && search.IsFocused, "The top bar shortcut opens Launchpad from the keyboard.");
                        search.Text = "missing";
                        host.Width = width;
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        Check(search.IsFocused && search.Text == "missing", "Resizing keeps Launchpad search active.");
                        Move(Key.Escape, PhysicalKey.Escape);
                        var expectedOpener = width >= 800 ? launchers.Last() : launchers.First();
                        Check(!vm.IsStartOpen && expectedOpener.IsFocused && expectedOpener.IsEffectivelyVisible,
                            $"Escape returns to the visible Launchpad button at width {width}.");
                    }
                    launchers.First().Focus();
                    Move(Key.Enter, PhysicalKey.Enter);
                    search.Text = "notes";
                    var windowButton = topBar.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "MacosWindowMenu");
                    void OpenOverview()
                    {
                        windowButton.Focus();
                        Move(Key.Down, PhysicalKey.ArrowDown);
                        Move(Key.Enter, PhysicalKey.Enter);
                    }
                    overviewAvailable = false;
                    OpenOverview();
                    var emptyHint = Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout(windowButton) as Flyout;
                    Check(overviewCalls == 1 && vm.IsStartOpen && search.Text == "notes" &&
                        !windowButton.ContextMenu!.IsOpen && emptyHint is { IsOpen: true, Content: TextBlock message } &&
                        message.Text == LocalizedText.Get("shell.overview.empty"),
                        "Window overview explains an empty list without clearing Launchpad.");
                    Move(Key.Escape, PhysicalKey.Escape);
                    Check(!emptyHint!.IsOpen && windowButton.IsFocused && vm.IsStartOpen && search.Text == "notes",
                        "Escape closes only the empty overview hint and preserves Launchpad.");
                    overviewAvailable = true;
                    OpenOverview();
                    Check(overviewCalls == 2 && !vm.IsStartOpen && !emptyHint.IsOpen,
                        "A successful overview retry dismisses Launchpad.");
                }
                if (kind == "ubuntu")
                {
                    var activities = shell.View.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, LocalizedText.Get("shell.launcher.activities")));
                    activities.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Check(overviewCalls == 1 && !vm.IsStartOpen, "Ubuntu Activities opens the window overview.");
                    overviewAvailable = false;
                    activities.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Check(overviewCalls == 2 && vm.IsStartOpen, "Ubuntu Activities opens applications when the overview is unavailable.");
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    search.Text = "notes";
                    Check(activities.Focus(), "Activities can be reached while searching applications.");
                    Move(Key.Enter, PhysicalKey.Enter);
                    Check(overviewCalls == 3 && vm.IsStartOpen && search.IsFocused && search.SelectedText == "notes",
                        "With no windows, Activities keeps the current query ready for replacement.");
                    Move(Key.Escape, PhysicalKey.Escape);
                    Check(!vm.IsStartOpen && activities.IsFocused, "Escape restores the Activities button.");
                    opener.Focus();
                    Move(Key.Enter, PhysicalKey.Enter);
                    search.Text = "files";
                    overviewAvailable = true;
                    activities.Focus();
                    Move(Key.Enter, PhysicalKey.Enter);
                    Check(overviewCalls == 4 && !vm.IsStartOpen && string.IsNullOrEmpty(vm.StartSearchQuery),
                        "Once a window is available, Activities switches from applications to overview.");
                }
                // Launchpad hides the desktop while open. Measure badges on the visible desktop.
                vm.IsStartOpen = false;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                var visibleShortcut = shell.View.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.Classes.Contains("desktop-shortcut") && ReferenceEquals(button.DataContext, proxy));
                CheckShortcutArtwork(visibleShortcut, visibleShortcut.GetVisualDescendants().OfType<DesktopAvailabilityBadge>()
                    .SingleOrDefault(item => item.IsVisible));
            }
            host.Close(); shell.DisposeAsync().GetAwaiter().GetResult(); Dispatcher.UIThread.RunJobs();
        }
        Console.WriteLine("Readiness shell previews: " + directory);
    }
    internal static void CheckPlaceholder(TextBox field, string scenario)
    {
        var hint = field.GetVisualDescendants().OfType<TextBlock>()
            .Single(block => block.Name == "PART_Placeholder");
        if (hint.Foreground is not Avalonia.Media.ISolidColorBrush foreground ||
            field.Background is not Avalonia.Media.ISolidColorBrush background)
            throw new Exception($"{scenario}: cannot measure launcher placeholder contrast.");

        var contrast = Contrast(foreground.Color, background.Color);
        Check(hint.IsEffectivelyVisible && hint.Text == field.PlaceholderText && hint.Opacity == 1 &&
            foreground.Opacity == 1 && foreground.Color.A == 255 && contrast >= 4.5,
            $"{scenario} launcher placeholder uses opaque text with {contrast:F2}:1 contrast on the field surface.");
    }

    internal static double Contrast(Avalonia.Media.Color foreground, Avalonia.Media.Color background)
    {
        static double Linear(byte component)
        {
            var value = component / 255d;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Avalonia.Media.Color color) =>
            0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);

        var text = Luminance(foreground);
        var surface = Luminance(background);
        return (Math.Max(text, surface) + 0.05) / (Math.Min(text, surface) + 0.05);
    }

    internal static void CheckShortcutArtwork(Button button, DesktopAvailabilityBadge? status)
    {
        var surfaces = button.GetVisualDescendants().OfType<Border>().ToArray();
        var symbol = surfaces.Single(item => item.Classes.Contains("launcher-symbol"));
        var arrow = surfaces.Single(item => item.Classes.Contains("shortcut-mark"));
        var origin = arrow.TranslatePoint(default, symbol);
        Check(symbol.IsEffectivelyVisible && symbol.Bounds.Size == new Size(48, 48) && symbol.Background != null &&
            arrow.IsEffectivelyVisible && !arrow.IsHitTestVisible && arrow.Bounds.Size == new Size(16, 16) &&
            arrow.Child is Avalonia.Controls.Shapes.Path { Data: not null, Stroke: not null } &&
            origin is { X: 0, Y: 32 } &&
            (status == null || status.TranslatePoint(default, symbol) is { X: 32, Y: 0 }),
            "Desktop symbol keeps the shortcut mark and readiness badge in opposite corners.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: Readiness shell: " + message);
    }
    private sealed class ReadinessProvider : IApplicationAvailabilityProvider
    {
        private ApplicationAvailability? _value;
        public event EventHandler? Changed;
        public bool RequiresCheck(ApplicationManifest manifest) => manifest.Id.Value is "relaxkonos.proxy-server" or "test.package-with-dependency";
        public ApplicationAvailability? GetCached(AppId app) => app.Value switch
        {
            "relaxkonos.proxy-server" => _value,
            "test.package-with-dependency" when _value is { } value => value with
            {
                ApplicationId = app, ComponentId = "test-module", PackageKind = RelaxKonOS.Deployment.DeploymentPackageKind.ServerModule,
            },
            _ => null,
        };
        public Task<ApplicationAvailability?> RefreshAsync(ApplicationManifest manifest) => Task.FromResult(_value);
        public void Set(ComponentAvailabilityKind? state)
        {
            _value = state is { } value ? new(new("relaxkonos.proxy-server"), "server-a", "sing-box", value, "host-a", Guid.NewGuid()) : null;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
    private sealed class ReadinessApplication(string id) : IRemoteApplication
    {
        public ApplicationManifest Manifest { get; } = new(new(id),
            id == "test.package-with-dependency" ? "test.package-with-dependency extended workspace diagnostics" : id,
            IconGlyph: "A");
        public void Activate(RelaxKonOS.AppSDK.AppContext context) => context.ShowWindow(id, new Border());
    }
    private sealed class NoShellCatalog : IShellCatalog
    {
        public IReadOnlyList<ShellDescriptor> Available => [];
        public event EventHandler? Changed { add { } remove { } }
        public bool TryGet(string id, out ShellDescriptor descriptor) { descriptor = null!; return false; }
    }
}

public class ConnectionPreviewSession : UnusedPreviewServices
{
    private event EventHandler<AuthSessionStateChangedEventArgs>? Changed;
    public string? Address { get; private set; }

    public void ChangeAddress(string? address)
    {
        Address = address;
        Changed?.Invoke(this, new AuthSessionStateChangedEventArgs(AuthSessionState.Unauthenticated));
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method?.Name)
        {
            case "get_EffectiveBaseUrl": return Address;
            case "add_StateChanged": Changed += (EventHandler<AuthSessionStateChangedEventArgs>)args![0]!; return null;
            case "remove_StateChanged": Changed -= (EventHandler<AuthSessionStateChangedEventArgs>)args![0]!; return null;
            default: return base.Invoke(method, args);
        }
    }
}

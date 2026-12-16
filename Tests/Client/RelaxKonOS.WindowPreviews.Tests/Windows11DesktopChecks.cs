using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Example.Windows11DesktopShell.Services;
using RelaxKonOS.Example.Windows11DesktopShell.ViewModels;
using RelaxKonOS.Example.Windows11DesktopShell.Views;
using RelaxKonOS.Shell;

internal static class Windows11DesktopChecks
{
    public static Task RunAsync()
    {
        void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS: Windows 11: " + message); }
        var lookup = new WindowTitleSearch { IsPersistent = true };
        string[] titles = ["Notes 12", "１２ Notes", "Other"];
        Check(lookup.Find("１2", titles, x => x) == 1 && lookup.Query == "１2",
            "Mixed-width input prefers a title prefix and preserves the search text.");
        Check(lookup.FindNext(titles, x => x, 1, false) == 0 && lookup.FindNext(titles, x => x, 0, true) == 1,
            "Title cycling matches full-width and ASCII digits in both directions.");
        var state = new ShellStateStore();
        var entries = new[]
        {
            new ShellDesktopEntry("app", "App shortcut", ShellDesktopEntryKind.Application, "A", Availability: new("Missing", "Needs components", false)),
            new ShellDesktopEntry("file", "Document.txt", ShellDesktopEntryKind.File, "F"),
        };
        state.PublishDesktop(new ShellDesktopState([], entries, true, IsWorkspaceDesktop: true, Wallpaper: Avalonia.Media.Brushes.Black));
        var actions = DispatchProxy.Create<IShellActions, DesktopClipboardProxy>();
        var overviewCalls = 0;
        var overviewAvailable = true;
        var activatedStyles = new List<string>();
        var launchedIds = new List<string>();
        var openedDesktopIds = new List<string>();
        var folderCreates = 0;
        var pasteCalls = 0;
        var propertiesRequests = new List<string>();
        var renamed = new List<string>();
        var fileActions = new List<DesktopEntryAction>();
        var folderPastes = new List<string>();
        ((DesktopClipboardProxy)(object)actions).Handler = (method, args) =>
        {
            if (method.Name == nameof(IShellActions.GetTaskbarWindows)) return Array.Empty<ShellTaskbarWindow>();
            if (method.Name == nameof(IShellActions.ActivateDesktopStyleAsync)) activatedStyles.Add((string)args![0]!);
            if (method.Name == nameof(IShellActions.LaunchAsync)) launchedIds.Add(((RelaxKonOS.Core.Applications.AppId)args![0]!).Value);
            if (method.Name == nameof(IShellActions.OpenDesktopEntryAsync)) openedDesktopIds.Add((string)args![0]!);
            if (method.Name == nameof(IShellActions.CreateDesktopFolderAsync)) folderCreates++;
            if (method.Name == nameof(IShellActions.PasteDesktopAsync)) pasteCalls++;
            if (method.Name == nameof(IShellActions.ExecuteDesktopEntryActionAsync) && args![1] is DesktopEntryAction.Paste)
                folderPastes.Add((string)args[0]!);
            if (method.Name == nameof(IShellActions.ExecuteDesktopEntryActionAsync) && args![1] is DesktopEntryAction.Properties)
                propertiesRequests.Add((string)args[0]!);
            if (method.Name == nameof(IShellActions.ExecuteDesktopEntryActionAsync) &&
                args![1] is DesktopEntryAction action && action is DesktopEntryAction.Copy or DesktopEntryAction.Cut or DesktopEntryAction.Delete)
                fileActions.Add(action);
            if (method.Name == nameof(IShellActions.ExecuteDesktopEntryActionAsync) && args![1] is DesktopEntryAction.Rename)
                renamed.Add((string)args[0]!);
            if (method.Name == nameof(IShellActions.ShowWindowOverview))
            {
                overviewCalls++;
                return overviewAvailable;
            }
            if (method.Name == nameof(IShellActions.SetDesktopSelection))
            {
                var selected = (IReadOnlyList<string>)args![0]!;
                state.PublishDesktop(state.Desktop! with { DesktopEntries = state.Desktop.DesktopEntries.Select(entry => entry with { IsSelected = selected.Contains(entry.Id) }).ToArray() });
            }
            if (method.Name == nameof(IShellActions.ClearDesktopSelection))
                state.PublishDesktop(state.Desktop! with { DesktopEntries = state.Desktop.DesktopEntries.Select(entry => entry with { IsSelected = false }).ToArray() });
            return method.ReturnType == typeof(Task) ? Task.CompletedTask : null;
        };
        Windows11ShellViewModel? activeModel = null;
        var overlayCalls = 0;
        var overlays = DispatchProxy.Create<IShellOverlayService, DesktopClipboardProxy>();
        var displayTargets = new List<bool>();
        ((DesktopClipboardProxy)(object)overlays).Handler = (method, arguments) =>
        {
            if (method.Name == nameof(IShellOverlayService.ShowDesktopDisplaySettingsAsync))
                displayTargets.Add((bool)arguments![0]!);
            Check(activeModel is { IsStartOpen: false, IsQuickSettingsOpen: false }, "flyouts close before opening a desktop dialog.");
            overlayCalls++;
            return Task.CompletedTask;
        };
        var previousHandler = ((DesktopClipboardProxy)(object)actions).Handler;
        var actionCalls = 0;
        var desktopRefreshes = 0;
        var timeLanguageRequests = 0;
        var filtered = false;
        ((DesktopClipboardProxy)(object)actions).Handler = (method, values) =>
        {
            if (method.Name is nameof(IShellActions.OpenSettings) or nameof(IShellActions.ShowDesktop) or nameof(IShellActions.RefreshDesktopAsync) or nameof(IShellActions.LaunchAsync))
            {
                Check(activeModel is { IsStartOpen: false, IsQuickSettingsOpen: false }, "flyouts close before forwarding " + method.Name + ".");
                if (method.Name == nameof(IShellActions.OpenSettings) && Equals(values![0], SettingsRoute.TimeLanguage))
                    timeLanguageRequests++;
                if (method.Name == nameof(IShellActions.RefreshDesktopAsync)) desktopRefreshes++;
                actionCalls++;
            }
            if (method.Name == nameof(IShellActions.HasReadinessFilteredMatches)) return filtered && Equals(values![0], "hidden");
            return previousHandler(method, values);
        };
        var language = DispatchProxy.Create<ILocalizationSnapshot, DesktopClipboardProxy>();
        EventHandler<ShellLanguageChangedEventArgs>? languageChanged = null;
        var culture = "en-US";
        ((DesktopClipboardProxy)(object)language).Handler = (method, args) =>
        {
            if (method.Name == "get_Language") return culture;
            if (method.Name == "Get") return args![1];
            if (method.Name == "add_LanguageChanged") languageChanged += (EventHandler<ShellLanguageChangedEventArgs>)args![0]!;
            if (method.Name == "remove_LanguageChanged") languageChanged -= (EventHandler<ShellLanguageChangedEventArgs>)args![0]!;
            return null;
        };
        using var localizer = new ShellLocalizer(language);
        using var vm = new Windows11ShellViewModel(new ShellPresentationContext(state, actions, overlays, new SelectionSurfaces(), language), localizer);
        activeModel = vm;
        var view = new Windows11ShellView { DataContext = vm };
        var host = new Window { Width = 1000, Height = 700, Content = view };
        host.Show(); host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        void CheckWallpaperText(Avalonia.Media.Color expected)
        {
            Dispatcher.UIThread.RunJobs();
            var labels = view.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.Classes.Contains("desktop-label") && text.IsEffectivelyVisible).ToArray();
            Check(labels.Length == 3 && labels.Count(label => label.Classes.Contains("desktop-caption")) == 2 &&
                labels.Any(label => label.Text == "F") &&
                labels.All(label => label.Foreground is Avalonia.Media.ISolidColorBrush brush && brush.Color == expected),
                "Desktop captions and the file glyph follow the wallpaper foreground.");
            var symbol = view.GetVisualDescendants().OfType<Border>().Single(b =>
                b.Classes.Contains("launcher-symbol") && b.IsEffectivelyVisible && b.DataContext is ShellDesktopEntry);
            var glyph = symbol.GetVisualDescendants().OfType<TextBlock>().Single();
            Check(glyph.Text == "A" && Equals(symbol.Background, symbol.FindResource("AccentBrush")) &&
                Equals(glyph.Foreground, glyph.FindResource("TextOnAccentBrush")),
                "The shortcut glyph follows its own surface when the wallpaper foreground changes.");
        }
        CheckWallpaperText(Avalonia.Media.Colors.White);
        state.PublishDesktop(state.Desktop! with { DesktopItemLabelForeground = Avalonia.Media.Brushes.Gold });
        CheckWallpaperText(Avalonia.Media.Colors.Gold);
        state.PublishDesktop(state.Desktop! with { DesktopItemLabelForeground = null });
        CheckWallpaperText(Avalonia.Media.Colors.White);
        var taskView = view.GetVisualDescendants().OfType<Button>().Single(button => Equals(ToolTip.GetTip(button), vm.TaskView));
        var taskViewPoint = taskView.TranslatePoint(new Point(taskView.Bounds.Width / 2, taskView.Bounds.Height / 2), host)!.Value;
        host.MouseDown(taskViewPoint, MouseButton.Left); host.MouseUp(taskViewPoint, MouseButton.Left);
        Check(overviewCalls == 1 && actionCalls == 0, "Task View opens the host window overview.");
        foreach (var (openerName, focusName) in new[] { ("StartButton", "LauncherSearch"), ("SearchButton", "LauncherSearch"), ("QuickSettingsButton", "QuickDisplaySettings") })
        {
            var opener = view.FindControl<Button>(openerName)!;
            opener.Focus(NavigationMethod.Tab);
            host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            host.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            host.UpdateLayout();
            Check(view.FindControl<Control>(focusName)!.Classes.Contains(":focus-visible"),
                openerName + " shows keyboard focus on its first action.");
            host.KeyPress(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);
            host.KeyRelease(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);
            Check(view.FindControl<Control>(focusName)!.IsFocused, "F6 stays inside " + openerName + ".");
            host.KeyPress(Key.Escape, RawInputModifiers.Control, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.Control, PhysicalKey.Escape, null);
            Check(view.FindControl<Control>(focusName)!.IsFocused, openerName + " leaves Ctrl+Escape to the system.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Check(opener.Classes.Contains(":focus-visible") && !vm.IsStartOpen && !vm.IsQuickSettingsOpen, "Escape restores focus to " + openerName + ".");
            opener.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            host.UpdateLayout();
            var quick = openerName == "QuickSettingsButton";
            host.KeyPress(Key.BrowserBack, RawInputModifiers.None, PhysicalKey.BrowserBack, null);
            host.KeyRelease(Key.BrowserBack, RawInputModifiers.None, PhysicalKey.BrowserBack, null);
            Dispatcher.UIThread.RunJobs();
            Check(!vm.IsStartOpen && !vm.IsQuickSettingsOpen && opener.IsFocused, "Browser Back restores " + openerName);
            opener.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            host.UpdateLayout();
            if (quick)
            {
                host.KeyPress(Key.Left, RawInputModifiers.Alt, PhysicalKey.ArrowLeft, null);
                host.KeyRelease(Key.Left, RawInputModifiers.Alt, PhysicalKey.ArrowLeft, null);
                Dispatcher.UIThread.RunJobs();
                Check(!vm.IsQuickSettingsOpen && opener.IsFocused, "Alt+Left returns to the tray.");
                opener.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                host.UpdateLayout();
                var point = view.FindControl<Button>(focusName)!.TranslatePoint(new Point(12, 12), host)!.Value;
                host.MouseDown(point, MouseButton.XButton1);
                host.MouseUp(point, MouseButton.XButton1);
                Dispatcher.UIThread.RunJobs();
                Check(!vm.IsQuickSettingsOpen && opener.IsFocused, "Mouse Back returns to the tray.");
                opener.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                host.UpdateLayout();
            }
            var dismiss = view.FindControl<Button>(quick ? "CloseQuickSettingsButton" : "CloseStartButton")!;
            var peer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(dismiss)!;
            Check(dismiss.IsEffectivelyVisible && !dismiss.Focusable &&
                peer.GetName() == (quick ? "Close quick settings" : "Close Start menu"), "Named dismissal for " + openerName);
            ((Avalonia.Automation.Provider.IInvokeProvider)peer).Invoke();
            Dispatcher.UIThread.RunJobs();
            Check(opener.IsFocused && !vm.IsStartOpen && !vm.IsQuickSettingsOpen, "Automation restores focus to " + openerName);
        }
        var quickButton = view.FindControl<Button>("QuickSettingsButton")!;
        void PressTaskbar(Button button)
        {
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host)!.Value;
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
        }
        var startOpener = view.FindControl<Button>("StartButton")!;
        PressTaskbar(startOpener);
        Check(vm.IsStartOpen, "Pointer opens Start.");
        PressTaskbar(quickButton);
        Check(vm.IsQuickSettingsOpen && !vm.IsStartOpen && view.FindControl<Button>("QuickDisplaySettings")!.IsFocused,
            "One click switches from Start to quick settings.");
        PressTaskbar(startOpener);
        Check(vm.IsStartOpen && !vm.IsQuickSettingsOpen, "One click switches back to Start.");
        var queryField = view.FindControl<TextBox>("LauncherSearch")!;
        var searchOpener = view.FindControl<Button>("SearchButton")!;
        var hits = 0;
        void CountSearch(object? sender, RoutedEventArgs e) => hits++;
        searchOpener.Click += CountSearch;
        var initialDesktop = state.Desktop!;
        var searchEntry = new ShellApplicationEntry(new RelaxKonOS.Core.Applications.AppId("test.files"), "Files", "F", null);
        foreach (var query in new[] { "files", "终端" })
        {
            if (query == "终端")
            {
                PressTaskbar(quickButton);
                PressTaskbar(searchOpener);
                Check(vm.IsStartOpen && !vm.IsQuickSettingsOpen && queryField.IsFocused && string.IsNullOrEmpty(queryField.Text),
                    "Switching from quick settings to Search focuses a fresh query.");
            }
            var previousHits = hits;
            queryField.Text = query;
            PressTaskbar(searchOpener);
            Check(vm.IsStartOpen && hits == previousHits + 1 && queryField.IsFocused && queryField.SelectedText == query,
                $"Taskbar Search selects the current query (clicks={hits - previousHits}, open={vm.IsStartOpen}, focus={host.FocusManager?.GetFocusedElement()}, text={queryField.Text}, selected={queryField.SelectedText}).");
            state.PublishDesktop(initialDesktop with { Applications = [searchEntry with { DisplayName = query }] });
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(queryField.IsFocused && queryField.SelectedText == query && vm.FilteredApplications.Count == 1,
                "A matching catalog update preserves the selection before typing.");
            host.KeyTextInput("new");
            Check(queryField.Text == "new" && vm.SearchQuery == "new" && launchedIds.Count == 0,
                "Committed input replaces the query without opening the newly available result.");
        }
        searchOpener.Click -= CountSearch;
        state.PublishDesktop(initialDesktop);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        PressTaskbar(startOpener);
        Check(!vm.IsStartOpen && startOpener.IsFocused, "Clicking Start again dismisses it and keeps focus.");
        host.Width = 320;
        host.Height = 210;
        quickButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        void Tab(bool reverse)
        {
            var modifiers = reverse ? RawInputModifiers.Shift : RawInputModifiers.None;
            host.KeyPress(Key.Tab, modifiers, PhysicalKey.Tab, null);
            host.KeyRelease(Key.Tab, modifiers, PhysicalKey.Tab, null);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        }
        Tab(true);
        Check(view.FindControl<Button>("QuickOpenSettings")!.IsFocused, "Shift+Tab wraps to the last quick setting.");
        Tab(false);
        Check(view.FindControl<Button>("QuickDisplaySettings")!.IsFocused, "Tab stays in the quick settings panel.");
        DesktopShellSwitchChecks.CheckLauncherFeedback(host, view.FindControl<Button>("QuickDisplaySettings")!);
        var quickScroll = view.FindControl<ScrollViewer>("QuickScroll")!;
        var personalization = view.FindControl<Button>("QuickPersonalization")!;
        var openSettings = view.FindControl<Button>("QuickOpenSettings")!;
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(personalization.IsFocused, "Down moves to personalization.");
        Move(Key.PageDown, PhysicalKey.PageDown);
        Check(openSettings.IsFocused && quickScroll.Offset.Y > 0 && vm.IsQuickSettingsOpen,
            "PageDown reaches the last quick action without invoking it.");
        quickScroll.Offset = default;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Move(Key.PageDown, PhysicalKey.PageDown);
        Check(openSettings.IsFocused && openSettings.TranslatePoint(default, quickScroll) is { } quickPagePoint &&
            quickPagePoint.Y >= 0 && quickPagePoint.Y + openSettings.Bounds.Height <= quickScroll.Viewport.Height + 1,
            "PageDown reveals the focused action again after manual scrolling.");
        foreach (var (activationKey, physicalKey) in new[] { (Key.Enter, PhysicalKey.Enter), (Key.Space, PhysicalKey.Space) })
        {
            quickScroll.Offset = default;
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(openSettings.IsFocused && openSettings.TranslatePoint(default, quickScroll) is { } hiddenAction &&
                hiddenAction.Y + openSettings.Bounds.Height > quickScroll.Viewport.Height + 1,
                "Manual scrolling hides the focused settings action.");
            host.KeyPress(activationKey, default, physicalKey, null);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Move(activationKey, physicalKey);
            Check(vm.IsQuickSettingsOpen && openSettings.IsFocused &&
                openSettings.TranslatePoint(default, quickScroll) is { } revealedAction &&
                revealedAction.Y >= -1 && revealedAction.Y + openSettings.Bounds.Height <= quickScroll.Viewport.Height + 1,
                $"Holding {activationKey} reveals the hidden settings action without invoking it.");
        }
        Move(Key.PageUp, PhysicalKey.PageUp);
        Check(view.FindControl<Button>("QuickDisplaySettings")!.IsFocused && quickScroll.Offset.Y == 0,
            "PageUp restores the first quick action and heading.");
        Move(Key.End, PhysicalKey.End);
        Check(openSettings.IsFocused && quickScroll.Offset.Y > 0 &&
            openSettings.TranslatePoint(default, quickScroll) is { } lastPoint &&
            lastPoint.Y >= 0 && lastPoint.Y + openSettings.Bounds.Height <= quickScroll.Viewport.Height + 1,
            "End reveals the complete final quick setting in a short window.");
        host.Height = 700;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(quickScroll.Offset.Y == 0 && openSettings.IsFocused, "Expanding quick settings preserves keyboard focus.");
        host.Height = 210;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(openSettings.IsFocused && openSettings.TranslatePoint(default, quickScroll) is { } resizedPoint &&
            resizedPoint.Y >= 0 && resizedPoint.Y + openSettings.Bounds.Height <= quickScroll.Viewport.Height + 1,
            "Shrinking quick settings keeps the focused action fully visible.");
        quickScroll.Offset = default;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(quickScroll.Offset.Y == 0, "A manual scroll can move away from the focused quick setting.");
        Move(Key.Up, PhysicalKey.ArrowUp);
        var timeLanguage = view.FindControl<Button>("QuickTimeLanguage")!;
        Check(timeLanguage.IsFocused && timeLanguage.TranslatePoint(default, quickScroll) is { } timeActionPoint &&
            timeActionPoint.Y >= -1 && timeActionPoint.Y + timeLanguage.Bounds.Height <= quickScroll.Viewport.Height + 1,
            "Up reveals Time & language in a short tray.");
        Move(Key.Up, PhysicalKey.ArrowUp);
        Check(personalization.IsFocused, "Up moves to the previous quick setting.");
        Move(Key.Home, PhysicalKey.Home);
        Check(view.FindControl<Button>("QuickDisplaySettings")!.IsFocused && quickScroll.Offset.Y == 0,
            "Home restores the heading and first quick setting.");
        foreach (var (workspaceAction, quickFallback) in new[]
        {
            (view.FindControl<Button>("QuickDisplaySettings")!, personalization),
            (timeLanguage, openSettings)
        })
        {
            Check(workspaceAction.Focus(), "Workspace action accepts focus before switching.");
            state.PublishDesktop(state.Desktop! with { IsWorkspaceDesktop = false });
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(!workspaceAction.IsEffectivelyVisible && quickFallback.IsFocused && vm.IsQuickSettingsOpen &&
                quickFallback.TranslatePoint(default, quickScroll) is { } point && point.Y >= -1 &&
                point.Y + quickFallback.Bounds.Height <= quickScroll.Viewport.Height + 1,
                $"SSH quick settings keep {quickFallback.Name} focused and visible after hiding {workspaceAction.Name}.");
            state.PublishDesktop(state.Desktop! with { IsWorkspaceDesktop = true });
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(workspaceAction.IsEffectivelyVisible && quickFallback.IsFocused,
                "Restoring workspace actions does not steal quick settings focus.");
        }
        Move(Key.Home, PhysicalKey.Home);
        using var quickFrame = host.CaptureRenderedFrame();
        var outside = new Point(4, 4);
        host.MouseDown(outside, MouseButton.Left); host.MouseUp(outside, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Check(!vm.IsQuickSettingsOpen && quickButton.IsFocused, "Outside dismissal restores the quick settings opener.");
        host.Width = 1000;
        host.Height = 700;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var terminal = new ShellApplicationEntry(new RelaxKonOS.Core.Applications.AppId("test.terminal"), "终端", "T", null, Availability: new("Missing", "Needs components", false));
        state.PublishDesktop(state.Desktop! with { Applications = [terminal, new ShellApplicationEntry(new RelaxKonOS.Core.Applications.AppId("test.editor"), "Editor", "E", null)] });
        vm.ToggleStartCommand.Execute(null);
        host.UpdateLayout();
        var search = view.GetVisualDescendants().OfType<TextBox>().First(text => text.IsEffectivelyVisible);
        var remote = terminal with { DisplayName = "Remote Console", Description = "管理主机", Availability = null };
        var fallback = new ShellApplicationEntry(new RelaxKonOS.Core.Applications.AppId("test.other"), "Other", "O", "console remote");
        state.PublishDesktop(state.Desktop! with { Applications = [fallback, remote] });
        search.Focus();
        search.Text = "主机　TERMINAL   remote";
        Check(vm.FilteredApplications.SequenceEqual([remote]), "Start combines description, ID and name across whitespace.");
        search.Text = "主机 remote absent";
        Check(vm.IsSearchEmpty, "A missing keyword excludes a partial match.");
        search.Text = "console  REMOTE";
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(vm.FilteredApplications.SequenceEqual([remote, fallback]), "Reordered title terms outrank a description match.");
        var incidental = fallback with { DisplayName = "Internet Administrator" };
        var byId = fallback with { Id = new("test.net"), DisplayName = "Admin" };
        var byDescription = fallback with { Id = new("test.detail"), DisplayName = "Admin", Description = "Network" };
        var byWords = remote with { Id = new("test.network"), DisplayName = "Network Administration" };
        var laterWord = remote with { Id = new("test.later"), DisplayName = "Internet-Network Admin" };
        state.PublishDesktop(state.Desktop! with { Applications = [byDescription, byId, incidental, byWords, laterWord] });
        search.Text = "ＡＤＭ　net";
        Check(vm.FilteredApplications.SequenceEqual([byWords, laterWord, incidental, byId, byDescription]),
            "Reordered prefixes at word boundaries precede incidental title, ID and description hits.");
        search.Text = "net adm";
        Check(vm.FilteredApplications.First() == byWords, "The best abbreviated title remains first in either query order.");
        var embedded = fallback with { DisplayName = "Intermediate" };
        var word = remote with { DisplayName = "Remote Terminal" };
        var suffix = remote with { Id = new("test.suffix"), DisplayName = "Intermediate-Terminal" };
        var prefix = remote with { Id = new("test.prefix"), DisplayName = "Terminal Tools" };
        state.PublishDesktop(state.Desktop! with { Applications = [embedded, word, suffix, prefix] });
        search.Text = "Ｔｅｒｍ";
        Check(vm.FilteredApplications.SequenceEqual([prefix, word, suffix, embedded]),
            "Title prefixes precede word starts, including later hyphenated matches, then embedded text.");
        state.PublishDesktop(state.Desktop! with { Applications = [] });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        search.Focus();
        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Check(search.SelectedText == "Ｔｅｒｍ", "The original Enter sees no results.");
        state.PublishDesktop(state.Desktop! with { Applications = [embedded, word, suffix] });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(vm.IsStartOpen && search.IsFocused && launchedIds.Count == 0,
            "Holding Enter cannot launch an application that appeared during catalog refresh.");
        Move(Key.Enter, PhysicalKey.Enter);
        Check(launchedIds.SequenceEqual(["test.terminal"]) && !vm.IsStartOpen, "Enter launches only the first ranked match.");
        vm.ToggleStartCommand.Execute(null);
        host.UpdateLayout();
        var catalog = Enumerable.Range(0, 25).Select(index => new ShellApplicationEntry(
            new RelaxKonOS.Core.Applications.AppId("test.tool" + index),
            "Tool " + index + (index == 24 ? " " + new string('W', 64) : ""), "T", null)).ToArray();
        catalog[0] = catalog[0] with { DisplayName = "Tool 0 Network Inspector" };
        catalog[1] = catalog[1] with { DisplayName = "Tool 1 Network Inspector", Availability = new("Missing", "Needs components", false) };
        var exact = new ShellApplicationEntry(new RelaxKonOS.Core.Applications.AppId("test.exact"), "Tool", "T", null);
        state.PublishDesktop(state.Desktop! with { Applications = [.. catalog, exact] });
        host.UpdateLayout();
        var switchList = view.GetVisualDescendants().OfType<Button>().Single(b => b.Command == vm.ToggleAllAppsCommand);
        var catalogScroll = view.FindControl<ScrollViewer>("AppResults")!;
        void SwitchList()
        {
            switchList.Focus();
            Move(Key.Enter, PhysicalKey.Enter);
        }
        var listLabel = view.FindControl<TextBlock>("LauncherListLabel")!;
        var initialSize = host.ClientSize;
        host.Width = 320;
        host.Height = 320;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(!listLabel.IsVisible && switchList.Bounds.Width == 38 && search.Bounds.Width >= 210 &&
            Avalonia.Automation.AutomationProperties.GetName(switchList) == vm.AllApps &&
            Equals(ToolTip.GetTip(switchList), vm.AllApps), "Compact Start reserves query space and names the app grid.");
        SwitchList();
        Check(vm.IsAllAppsOpen && search.IsFocused && Avalonia.Automation.AutomationProperties.GetName(switchList) == vm.BackToPinned &&
            Equals(ToolTip.GetTip(switchList), vm.BackToPinned), "The compact switch becomes a labelled Back button.");
        SwitchList();
        host.Width = initialSize.Width;
        host.Height = initialSize.Height;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(listLabel.IsEffectivelyVisible && listLabel.Text == vm.AllApps && switchList.Bounds.Width > 38 && search.IsFocused,
            "Growing Start restores the text label without dropping search focus.");
        SwitchList();
        Check(vm.IsAllAppsOpen && search.IsFocused, "All apps accepts typing and Down immediately.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Move(Key.End, PhysicalKey.End);
        Check(catalogScroll.Offset.Y > 0, "End scrolls the unfiltered application catalog.");
        Move(Key.Back, PhysicalKey.Backspace);
        Check(catalogScroll.IsKeyboardFocusWithin && vm.IsAllAppsOpen, "Backspace leaves an empty search alone.");
        var previousOffset = catalogScroll.Offset.Y;
        search.Focus();
        search.Text = "missing";
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var heading = view.FindControl<TextBlock>("SectionHeading")!;
        Check(!heading.IsEffectivelyVisible, "Empty search shows only the recovery message.");
        Check(vm.IsSearchEmpty && catalogScroll.Offset.Y == 0, "A new search begins at the top.");
        search.Text = "Ｔｏｏｌ";
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(heading.Text == "Results (26)" && vm.SearchQuery == "Ｔｏｏｌ",
            "Full-width input finds the same tools without rewriting the query.");
        search.Text = "tool";
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(heading.IsEffectivelyVisible && heading.Text == "Results (26)", "Search reports the visible catalog count.");
        Check(vm.IsSearching && catalogScroll.Offset.Y == 0, "Editing a search starts from the first result.");
        catalogScroll.ScrollToEnd();
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var filteredOffset = catalogScroll.Offset.Y;
        var visibleMatch = FirstVisibleTile();
        search.SelectAll();
        Move(Key.PageUp, PhysicalKey.PageUp);
        Check(visibleMatch.IsFocused && Math.Abs(catalogScroll.Offset.Y - filteredOffset) < 1,
            "Page Up from a selected search enters the first complete visible tile.");
        search.Focus();
        Move(Key.PageDown, PhysicalKey.PageDown);
        Check(catalogScroll.GetVisualDescendants().OfType<Button>().Last(b => b.Classes.Contains("start-tile")).IsFocused &&
            vm.SearchQuery == "tool" && Math.Abs(catalogScroll.Offset.Y - filteredOffset) < 1,
            "Page Down enters the last visible match without changing the query or scrolling.");
        var focusedResult = catalogScroll.GetVisualDescendants().OfType<Button>().Single(b => b.IsFocused);
        catalogScroll.Offset = default;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(focusedResult.TranslatePoint(default, catalogScroll)!.Value.Y >= catalogScroll.Viewport.Height,
            "Manual scrolling hides the focused result.");
        catalog[0] = catalog[0] with { Description = "Updated" };
        state.PublishDesktop(state.Desktop! with { Applications = [.. catalog, exact] });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(catalogScroll.Offset.Y < 1 && focusedResult.IsFocused && vm.SearchQuery == "tool",
            "Refreshing another app preserves the manually scrolled results and keyboard focus.");
        catalogScroll.ScrollToEnd();
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        search.Focus();
        search.ClearSelection();
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(filteredOffset > 0 && visibleMatch.IsFocused && Math.Abs(catalogScroll.Offset.Y - filteredOffset) < 1,
            "Down enters the visible filtered page without jumping back to the first match.");
        search.Focus();
        search.Text = "";
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(vm.IsAllAppsOpen && Math.Abs(catalogScroll.Offset.Y - previousOffset) < 1,
            "Clearing search restores the All apps reading position.");
        var visibleTile = FirstVisibleTile();
        Button FirstVisibleTile() => catalogScroll.GetVisualDescendants().OfType<Button>().First(button =>
            button.Classes.Contains("start-tile") && button.TranslatePoint(default, catalogScroll) is { } point
            && point.Y >= 0 && point.Y + button.Bounds.Height <= catalogScroll.Viewport.Height);
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(visibleTile.IsFocused && Math.Abs(catalogScroll.Offset.Y - previousOffset) < 1,
            "Down from the empty search field enters the visible All apps page.");
        SwitchList();
        Check(vm.IsPinnedOpen && search.IsFocused, "Back returns focus to Start search.");
        SwitchList();
        Check(vm.IsAllAppsOpen && catalogScroll.Offset.Y == 0, "Opening All apps starts at the first row.");
        void StartShortcut(Key key, PhysicalKey physical, RawInputModifiers modifiers)
        {
            host.KeyPress(key, modifiers, physical, null);
            host.KeyRelease(key, modifiers, physical, null);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        }
        search.Text = "tool";
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Move(Key.Down, PhysicalKey.ArrowDown);
        Move(Key.End, PhysicalKey.End);
        Check(!search.IsFocused, "Start shortcut test needs focus in search results.");
        StartShortcut(Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
        Check(!search.IsFocused, "Modified F3 leaves the focused result alone.");
        StartShortcut(Key.F3, PhysicalKey.F3, RawInputModifiers.None);
        Check(search.IsFocused && search.SelectedText == "tool", "F3 selects the existing Start query.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        StartShortcut(Key.F, PhysicalKey.F, RawInputModifiers.Control);
        Check(search.IsFocused && search.SelectedText == "tool", "Ctrl+F selects the existing Start query from results.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(catalogScroll.GetVisualDescendants().OfType<Button>().Any(button =>
                button.IsFocused && Equals(button.DataContext, exact)),
            "Down returns to the exact match even after scrolling and selecting the entire Start query.");
        StartShortcut(Key.F, PhysicalKey.F, RawInputModifiers.Meta);
        Check(search.IsFocused && search.SelectedText == "tool", "Command+F selects the existing Start query from results.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        StartShortcut(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        Check(vm.IsAllAppsOpen && !vm.IsSearching && search.IsFocused && catalogScroll.Offset.Y == 0,
            "Alt+Left clears the query and returns to All apps.");
        var emptyWidth = search.Bounds.Width;
        search.Text = "   ";
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var clearDraft = view.FindControl<Button>("ClearLauncherSearch")!;
        var glyph = view.FindControl<Avalonia.Controls.Shapes.Path>("SearchGlyph")!;
        Check(search.Bounds.Width == emptyWidth && !glyph.IsHitTestVisible &&
            glyph.TranslatePoint(default, search)!.Value.X + glyph.Bounds.Width <= search.Padding.Left &&
            clearDraft.TranslatePoint(default, search)!.Value.X >= emptyWidth - search.Padding.Right &&
            clearDraft.TranslatePoint(default, search)!.Value.X + clearDraft.Bounds.Width <= emptyWidth,
            "The search field keeps its width and reserves separate space for the glyph, input and clear button.");
        Check(clearDraft.IsEffectivelyVisible && !vm.IsSearching && vm.IsAllAppsOpen,
            "Whitespace can be cleared without entering search results.");
        StartShortcut(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        Check(search.Text == string.Empty && search.IsFocused && !clearDraft.IsVisible && vm.IsAllAppsOpen,
            "Alt+Left removes whitespace before navigating away from All apps.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(catalogScroll.IsKeyboardFocusWithin, "Down enters All apps after clearing the query.");
        host.KeyPress(Key.Left, RawInputModifiers.Alt, PhysicalKey.ArrowLeft, null);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        host.KeyPress(Key.Left, RawInputModifiers.Alt, PhysicalKey.ArrowLeft, null);
        host.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
        host.KeyRelease(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(vm.IsStartOpen && vm.IsPinnedOpen && search.IsFocused, "Alt+Left returns from All apps to pins.");
        vm.ToggleAllAppsCommand.Execute(null);
        search.Text = "tool";
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Move(Key.Down, PhysicalKey.ArrowDown);
        Move(Key.BrowserBack, PhysicalKey.BrowserBack, RawInputModifiers.Control);
        Check(vm.IsSearching && catalogScroll.IsKeyboardFocusWithin, "Modified Back preserves the focused result.");
        Move(Key.BrowserBack, PhysicalKey.BrowserBack);
        Check(vm.IsAllAppsOpen && !vm.HasSearchText && search.IsFocused, "Back clears results before leaving All apps.");
        var backPoint = search.TranslatePoint(new Point(12, 12), host)!.Value;
        host.MouseDown(backPoint, MouseButton.XButton1);
        host.MouseUp(backPoint, MouseButton.XButton1);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(vm.IsStartOpen && vm.IsPinnedOpen && search.IsFocused, "Mouse Back restores pinned apps and search focus.");
        search.Text = "tool";
        host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Check(vm.FilteredApplications.First() == exact, "Exact app name precedes partial matches.");
        void Move(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            host.KeyPress(key, modifiers, physical, null);
            host.KeyRelease(key, modifiers, physical, null);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        }
        Button[] ResultTiles() => view.FindControl<ItemsControl>("AppTiles")!.GetVisualDescendants().OfType<Button>()
            .Where(button => button.Classes.Contains("start-tile")).ToArray();
        var tiles = ResultTiles();
        Move(Key.Up, PhysicalKey.ArrowUp);
        Check(tiles[^1].IsFocused && catalogScroll.Offset.Y > 0 && search.Text == "tool",
            "Up from search reveals the final match without editing the query.");
        host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        host.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(search.IsFocused && search.SelectedText == "tool",
            "Holding Down from the last match stops at the selected search query.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(tiles[0].IsFocused, "A fresh Down after release enters the best match.");
        StartShortcut(Key.F, PhysicalKey.F, RawInputModifiers.Control);
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(tiles[0].IsFocused, "Down from search focuses the best match.");
        Check(!ToolTip.GetIsOpen(tiles[0]), "A complete short title needs no keyboard tooltip.");
        var longTile = tiles.Single(tile => Equals(tile.DataContext, catalog[24]));
        longTile.Focus(NavigationMethod.Directional);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(ToolTip.GetIsOpen(longTile) && ToolTip.GetTip(longTile)?.ToString()?.Contains(catalog[24].DisplayName) == true,
            "The Start keyboard tip exposes the complete clipped title.");
        Move(Key.Home, PhysicalKey.Home);
        Check(!ToolTip.GetIsOpen(longTile) && tiles[0].IsFocused, "Moving to another tile dismisses the keyboard tip.");
        var compactCount = view.FindControl<Viewbox>("CompactResultCount")!;
        var resultNumber = view.FindControl<TextBlock>("CompactResultNumber")!;
        var previewDirectory = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "readiness");
        Directory.CreateDirectory(previewDirectory);
        var wideWidth = host.Width;
        foreach (var height in new[] { 700, 360 })
        {
            host.Width = 320;
            host.Height = height;
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(compactCount.IsEffectivelyVisible == (height == 360) && glyph.IsEffectivelyVisible == (height == 700) &&
                heading.IsEffectivelyVisible == (height == 700), $"Start shows the result count exactly once at {height} DIP.");
            if (height == 360)
            {
                Check(resultNumber.Text == "26" && Avalonia.Automation.AutomationProperties.GetName(resultNumber) == "Results (26)" &&
                    !compactCount.IsHitTestVisible && compactCount.TranslatePoint(new Point(26, 0), search)!.Value.X <= search.Padding.Left,
                    "The compact count is named and stays outside the editable query.");
                using var preview = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(320, height));
                preview.Render(host);
                preview.Save(Path.Combine(previewDirectory, "windows11-matches.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
            var startPanel = search.GetVisualAncestors().OfType<Border>().First(b => b.MaxWidth == 590);
            var inset = search.TranslatePoint(default, startPanel)!.Value.X;
            Check(Math.Abs(startPanel.Bounds.Width - search.Bounds.Width - 2 * inset) <= 1,
                "Search reclaims the hidden switch button margin.");
            var left = tiles[0].TranslatePoint(default, catalogScroll)!.Value;
            var right = tiles[1].TranslatePoint(default, catalogScroll)!.Value;
            Check(tiles[0].IsFocused && left.Y == right.Y && left.X + tiles[0].Bounds.Width <= right.X &&
                right.X + tiles[1].Bounds.Width <= catalogScroll.Viewport.Width + 1,
                $"Application results fit two columns at 320 × {height}.");
            TextBlock AppName(int index) => tiles.Single(tile => Equals(tile.DataContext, catalog[index]))
                .GetVisualDescendants().OfType<TextBlock>().Single(label => label.Classes.Contains("app-title"));
            var symbols = tiles.Select(tile => tile.GetVisualDescendants().OfType<Border>()
                .Single(b => b.Classes.Contains("launcher-symbol"))).ToArray();
            Check(symbols.All(symbol => symbol.IsEffectivelyVisible && symbol.Background != null &&
                    symbol.Bounds.Width == symbol.Bounds.Height && symbol.CornerRadius.TopLeft > 0) &&
                symbols.Any(symbol => symbol.Bounds.Width == 28) && symbols.Any(symbol => symbol.Bounds.Width == 38),
                "Missing artwork uses a themed square symbol that leaves space for availability.");
            var wrapped = AppName(0);
            var constrained = AppName(1);
            var statusLabel = constrained.GetVisualParent()!.GetVisualDescendants().OfType<TextBlock>()
                .Single(label => label.Text == "Needs components");
            Check(wrapped.TextLayout.TextLines.Count == 2 && wrapped.TextLayout.TextLines.All(line => !line.HasCollapsed) &&
                constrained.TextLayout.TextLines.Count == 2 && constrained.TextLayout.TextLines.All(line => !line.HasCollapsed) &&
                statusLabel.IsEffectivelyVisible &&
                constrained.TranslatePoint(default, statusLabel)!.Value.Y + constrained.Bounds.Height <= 0 &&
                statusLabel.TranslatePoint(default, tiles[2])!.Value.Y + statusLabel.Bounds.Height <= tiles[2].Bounds.Height,
                $"Long app names use a second line while availability stays separate at 320 × {height} " +
                $"(lines {wrapped.TextLayout.TextLines.Count}/{constrained.TextLayout.TextLines.Count}, status {statusLabel.TranslatePoint(default, tiles[2])} height {statusLabel.Bounds.Height}).");
            Move(Key.Down, PhysicalKey.ArrowDown);
            Check(tiles[2].IsFocused, "Down follows the narrow two-column layout.");
            Move(Key.Home, PhysicalKey.Home);
            var folder = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "readiness");
            Directory.CreateDirectory(folder);
            using var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(320, height));
            frame.Render(view);
            frame.Save(Path.Combine(folder, $"windows11-catalog-{height}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        host.Width = wideWidth;
        host.Height = 700;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        DesktopShellSwitchChecks.CheckLauncherFeedback(host, tiles[0]);
        Move(Key.Right, PhysicalKey.ArrowRight);
        Check(tiles[1].IsFocused, "Right moves to the next tile.");
        Move(Key.PageDown, PhysicalKey.PageDown);
        var pageIndex = Array.FindIndex(tiles, tile => tile.IsFocused);
        Check(pageIndex > 4 && pageIndex % 3 == 1 && catalogScroll.Offset.Y > 0,
            "Page Down scrolls multiple rows while preserving the column.");
        Move(Key.PageUp, PhysicalKey.PageUp);
        Check(tiles[1].IsFocused && vm.SearchQuery == "tool", "Page Up returns to the original column and query.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(tiles[4].IsFocused, "Down keeps the same column in the next row.");
        Move(Key.End, PhysicalKey.End);
        Check(tiles[^1].IsFocused && view.FindControl<ScrollViewer>("AppResults")!.Offset.Y > 0,
            "End scrolls the last result into view.");
        catalogScroll.Offset = default;
        Dispatcher.UIThread.RunJobs();
        host.UpdateLayout();
        Check(tiles[^1].IsFocused && catalogScroll.Offset.Y == 0, "Manual scrolling leaves keyboard focus on the last result.");
        Move(Key.PageDown, PhysicalKey.PageDown);
        Check(tiles[^1].IsFocused && tiles[^1].TranslatePoint(default, catalogScroll) is { } revealedResult &&
            revealedResult.Y >= -1 && revealedResult.Y + tiles[^1].Bounds.Height <= catalogScroll.Viewport.Height + 1 &&
            vm.SearchQuery == "tool", "Paging at the boundary reveals the focused result after manual scrolling.");
        var launchesBeforeScroll = launchedIds.Count;
        foreach (var (key, physical) in new[] { (Key.Enter, PhysicalKey.Enter), (Key.Space, PhysicalKey.Space) })
        {
            catalogScroll.Offset = default;
            host.UpdateLayout();
            host.KeyPress(key, default, physical, null);
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            Move(key, physical);
            Check(tiles[^1].IsFocused && catalogScroll.Offset.Y > 0 && vm.IsStartOpen &&
                vm.SearchQuery == "tool" && launchedIds.Count == launchesBeforeScroll,
                $"Holding {key} reveals a hidden application without launching it.");
        }
        Move(Key.Up, PhysicalKey.ArrowUp);
        Check(tiles[22].IsFocused, "End uses the last tile's actual column.");
        Move(Key.Right, PhysicalKey.ArrowRight);
        Check(tiles[23].IsFocused, "The final full row has a third column.");
        foreach (var (down, downCode, up, upCode) in new[]
        {
            (Key.Down, PhysicalKey.ArrowDown, Key.Up, PhysicalKey.ArrowUp),
            (Key.PageDown, PhysicalKey.PageDown, Key.PageUp, PhysicalKey.PageUp)
        })
        {
            Move(down, downCode);
            Check(tiles[^1].IsFocused, $"{down} reaches the closest tile in the short row.");
            Move(up, upCode);
            Check(Array.FindIndex(tiles, tile => tile.IsFocused) % 3 == 2, $"{up} restores the third column.");
            tiles[23].Focus();
        }
        Move(Key.Down, PhysicalKey.ArrowDown);
        Move(Key.End, PhysicalKey.End);
        Move(Key.Up, PhysicalKey.ArrowUp);
        Check(tiles[22].IsFocused, "Explicit End resets the preferred column even on the last tile.");
        Move(Key.Home, PhysicalKey.Home);
        Move(Key.Up, PhysicalKey.ArrowUp);
        Check(search.IsFocused && vm.SearchQuery == "tool", "Up from the first row preserves the query and restores search focus.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        var userLabel = view.FindControl<TextBlock>("ConnectionUserLabel")!;
        Check(!userLabel.IsVisible, "No placeholder account appears without a connection user.");
        var longUser = new string('W', 100);
        state.PublishDesktop(state.Desktop! with { ConnectionUser = longUser });
        host.Width = 460;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Move(Key.Down, PhysicalKey.ArrowDown);
        var footerAction = view.FindControl<Button>("FooterShowDesktop")!;
        Check(userLabel.IsEffectivelyVisible && userLabel.Text == longUser && Equals(ToolTip.GetTip(userLabel), longUser)
            && userLabel.Bounds.Right <= footerAction.Bounds.Left && footerAction.Bounds.Width == 40,
            "A long connection username leaves room for Show desktop and exposes its full text.");
        var connectedStartHeight = host.Height;
        foreach (var height in new[] { 470, 500, 560 })
        {
            host.Height = height;
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(heading.IsEffectivelyVisible && userLabel.IsEffectivelyVisible && footerAction.IsEffectivelyVisible &&
                catalogScroll.Viewport.Height >= 192 && catalogScroll.IsKeyboardFocusWithin,
                $"Connected Start at {height} keeps two full 96 DIP rows and keyboard focus ({catalogScroll.Viewport}).");
            if (height == 470)
            {
                using var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(460, height));
                frame.Render(host);
                frame.Save(Path.Combine(previewDirectory, "windows11-connected-470.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
        }
        host.Height = connectedStartHeight;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        state.PublishDesktop(state.Desktop! with { ConnectionUser = null });
        Check(!userLabel.IsVisible && !footerAction.IsEffectivelyVisible,
            "Disconnecting clears the username and removes the redundant footer.");
        Check(tiles[2].IsFocused && vm.SearchQuery == "tool", "Resizing to two columns retains focus and changes the row stride.");
        host.Width = 1000;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Move(Key.Up, PhysicalKey.ArrowUp);
        Check(search.IsFocused, "Widening the grid restores three-column navigation.");
        Tab(true);
        Check(tiles[^1].IsFocused, "Reverse Tab skips the absent footer and reaches the last matching application.");
        Move(Key.Home, PhysicalKey.Home);
        Move(Key.Up, PhysicalKey.ArrowUp);
        Check(search.IsFocused, "Return from the first tile to the search field before reconnecting.");
        state.PublishDesktop(state.Desktop! with { ConnectionUser = longUser });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Tab(true);
        Check(footerAction.IsFocused, "Reverse navigation reaches the connected footer.");
        state.PublishDesktop(state.Desktop! with { ConnectionUser = null });
        Check(search.IsFocused && vm.SearchQuery == "tool", "Disconnecting a focused footer returns to the existing query.");
        state.PublishDesktop(state.Desktop! with { ConnectionUser = longUser });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Tab(true);
        Check(footerAction.IsFocused, "Reverse navigation reaches Show desktop before compacting Start.");
        host.Height = 360;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(!footerAction.IsEffectivelyVisible && search.IsFocused && vm.SearchQuery == "tool",
            "Hiding the focused Start footer returns focus to search without losing the query.");
        foreach (var draft in new[] { "　", "no-matching-tool-in-the-catalog" })
        {
            search.Text = draft;
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(!compactCount.IsEffectivelyVisible && glyph.IsEffectivelyVisible && search.IsFocused,
                "Compact Start restores its glyph for whitespace and unmatched queries.");
        }
        search.Text = "tool";
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        tiles = ResultTiles();
        Check(compactCount.IsEffectivelyVisible && resultNumber.Text == "26" && tiles.Length == 26,
            "Compact Start restores the match count after editing.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(tiles[0].IsFocused, "Compact search still reaches the first result.");
        host.Height = 700;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(tiles[0].IsFocused && footerAction.IsEffectivelyVisible, "Restoring the footer does not steal result focus.");
        state.PublishDesktop(state.Desktop! with { ConnectionUser = null });
        host.KeyTextInput(" ");
        Check(tiles[0].IsFocused && vm.SearchQuery == "tool", "Space does not redirect tile activation to search.");
        host.KeyTextInput("终端");
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(search.IsFocused && vm.SearchQuery == "tool终端" && search.CaretIndex == 6,
            "Typing committed Chinese text from a tile resumes search at the end of the query.");
        state.PublishDesktop(state.Desktop! with { Applications = [exact with { DisplayName = "Tool👩‍💻" }] });
        search.Text = "Tool👩‍💻";
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(catalogScroll.IsKeyboardFocusWithin, "The composite character query reaches its result.");
        Move(Key.Back, PhysicalKey.Backspace);
        Check(search.IsFocused && vm.SearchQuery == "Tool" && search.CaretIndex == 4,
            "Backspace returns to search and removes a whole grapheme.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(catalogScroll.IsKeyboardFocusWithin, "Undo of a single deletion starts from a tile.");
        Move(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        Check(search.IsFocused && vm.SearchQuery == "Tool👩‍💻" && search.CaretIndex == "Tool👩‍💻".Length,
            "Undo restores the entire composite character and puts the caret after it.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Move(Key.Y, PhysicalKey.Y, RawInputModifiers.Control);
        Check(search.IsFocused && vm.SearchQuery == "Tool" && search.CaretIndex == 4,
            "Redo removes only the restored composite character.");
        state.PublishDesktop(state.Desktop! with { Applications = [exact with { DisplayName = "Tool Kit" }] });
        search.Text = "Tool Kit";
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(catalogScroll.IsKeyboardFocusWithin, "A multi-word query reaches its result.");
        var hotkeys = Application.Current!.PlatformSettings!.HotkeyConfiguration;
        var previousWordModifier = hotkeys.WholeWordTextActionModifiers;
        try
        {
            hotkeys.WholeWordTextActionModifiers = KeyModifiers.Alt;
            Move(Key.Back, PhysicalKey.Backspace, RawInputModifiers.Control);
            Check(catalogScroll.IsKeyboardFocusWithin && search.Text == "Tool Kit",
                "An unconfigured word shortcut leaves the focused result alone.");
            Move(Key.Back, PhysicalKey.Backspace, RawInputModifiers.Alt);
        }
        finally
        {
            hotkeys.WholeWordTextActionModifiers = previousWordModifier;
        }
        Check(search.IsFocused && search.Text == "Tool " && search.CaretIndex == 5,
            "Configured Alt+Backspace removes the last word from a result.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(catalogScroll.IsKeyboardFocusWithin, "Undo starts on a result.");
        Move(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        Check(search.IsFocused && vm.SearchQuery == "Tool Kit" && vm.IsStartOpen,
            "Undo from a result restores the full query without launching.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(catalogScroll.IsKeyboardFocusWithin, "Redo starts on a result.");
        Move(Key.Y, PhysicalKey.Y, RawInputModifiers.Control);
        Check(search.IsFocused && vm.SearchQuery == "Tool " && vm.IsStartOpen,
            "Redo from a result restores the shortened query without launching.");
        foreach (var modifier in new[] { RawInputModifiers.Control, RawInputModifiers.Meta })
        {
            Move(Key.Down, PhysicalKey.ArrowDown);
            Check(catalogScroll.IsKeyboardFocusWithin, "Select all starts on the search result.");
            var selectedIcons = state.Desktop!.DesktopEntries.Where(entry => entry.IsSelected).Select(entry => entry.Id).ToArray();
            Move(Key.A, PhysicalKey.A, modifier);
            Check(search.IsFocused && search.SelectedText == "Tool ",
                modifier + "+A selects the launcher query including trailing spaces.");
            Check(selectedIcons.SequenceEqual(state.Desktop!.DesktopEntries.Where(entry => entry.IsSelected).Select(entry => entry.Id)),
                modifier + "+A in search results preserves the desktop selection.");
        }
        var desktopPastes = pasteCalls;
        void PasteQuery(object? sender, RoutedEventArgs e)
        {
            e.Handled = true;
            search.SelectedText = "Kit";
        }
        search.PastingFromClipboard += PasteQuery;
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(catalogScroll.IsKeyboardFocusWithin, "Paste starts from an application tile.");
        Move(Key.V, PhysicalKey.V, RawInputModifiers.Control);
        search.PastingFromClipboard -= PasteQuery;
        Check(search.IsFocused && vm.SearchQuery == "Tool Kit" && pasteCalls == desktopPastes,
            "Paste extends the query instead of pasting files on the desktop.");
        state.PublishDesktop(state.Desktop! with { Applications = [terminal, new ShellApplicationEntry(new RelaxKonOS.Core.Applications.AppId("test.editor"), "Editor", "E", null)] });
        search.Text = "终端";
        Check(vm.SearchQuery == "终端" && vm.IsApplicationListOpen && !vm.IsPinnedOpen && vm.FilteredApplications.SequenceEqual(new[] { terminal }), "typing in Start searches localized application names.");
        host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Check(view.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Needs components" && text.IsEffectivelyVisible),
            "application tiles render the host-provided readiness label separately from the name.");
        using (var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(1000, 700)))
        {
            frame.Render(host);
            frame.Save(Path.Combine(previewDirectory, "external-windows11.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        search.Text = "TERMINAL";
        Check(vm.FilteredApplications.SequenceEqual(new[] { terminal }), "search matches application IDs without case sensitivity.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(view.FindControl<ItemsControl>("AppTiles")!.IsKeyboardFocusWithin, "The matching result receives focus.");
        var searchCatalog = state.Desktop!.Applications;
        var matchingTile = view.FindControl<ItemsControl>("AppTiles")!.GetVisualDescendants()
            .OfType<Button>().Single(button => button.IsFocused);
        Check(Equals(ToolTip.GetTip(matchingTile), "终端 · Needs components") &&
            Avalonia.Automation.AutomationProperties.GetName(matchingTile) == "终端 · Needs components",
            "The result exposes its full name and availability together.");
        var anotherTerminal = terminal with { Id = new RelaxKonOS.Core.Applications.AppId("test.terminal2"), DisplayName = "Terminal 2" };
        state.PublishDesktop(state.Desktop! with { Applications = [anotherTerminal, .. searchCatalog] });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(heading.Text == "Results (2)", "The result count updates when the catalog changes without typing.");
        Check(matchingTile.IsFocused && vm.FilteredApplications.Count == 2 && search.Text == "TERMINAL",
            "Adding a matching application keeps focus on the current search result.");
        var readyTerminal = terminal with { Availability = null };
        state.PublishDesktop(state.Desktop! with { Applications = [anotherTerminal, readyTerminal] });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(view.FindControl<ItemsControl>("AppTiles")!.GetVisualDescendants().OfType<Button>()
            .Any(button => button.IsFocused && Equals(button.DataContext, readyTerminal) &&
                Equals(ToolTip.GetTip(button), readyTerminal.DisplayName) &&
                Avalonia.Automation.AutomationProperties.GetName(button) == readyTerminal.DisplayName),
            "A readiness change updates the focused result without moving focus to search.");
        state.PublishDesktop(state.Desktop! with { Applications = [] });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(search.IsFocused && search.SelectedText == "TERMINAL" && vm.IsSearchEmpty,
            "Removing a focused search result keeps the query ready for editing.");
        search.Text = "";
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var noApps = view.FindControl<TextBlock>("EmptyCatalogNotice")!;
        Check(vm.IsPinnedOpen && !noApps.IsEffectivelyVisible, "An empty catalog never overlaps Start quick actions.");
        SwitchList();
        Check(noApps.IsEffectivelyVisible && noApps.Text == vm.EmptyCatalog && !vm.IsSearchEmpty && search.IsFocused,
            "All apps distinguishes an empty catalog from a failed search.");
        state.PublishDesktop(state.Desktop! with { Applications = [terminal] });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(!noApps.IsEffectivelyVisible && vm.FilteredApplications.Count == 1, "Catalog refresh removes the empty notice.");
        SwitchList();
        state.PublishDesktop(state.Desktop! with { Applications = searchCatalog });
        search.Text = "missing";
        host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Check(view.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == vm.NoMatchingApps && text.IsEffectivelyVisible),
            "empty search displays a localized message in the launcher.");
        Check(vm.FilteredApplications.Count == 0 && !vm.IsPinnedOpen, "unmatched search does not show unrelated pinned actions.");
        search.Focus();
        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();
        Check(vm.IsStartOpen && search.IsFocused && search.SelectedText == "missing",
            "Enter selects the unmatched launcher query without launching.");
        host.KeyTextInput(terminal.DisplayName);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(search.Text == terminal.DisplayName && vm.FilteredApplications.Count > 0,
            "Typing replaces an unmatched query and restores matches.");
        search.Text = "missing";
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        state.PublishDesktop(state.Desktop! with { Applications = [terminal] });
        Check(vm.FilteredApplications.Count == 0, "catalog refresh preserves the active search filter.");
        var clear = view.FindControl<Button>("ClearLauncherSearch")!;
        host.UpdateLayout();
        var beforeClearEdit = search.Text;
        Check(clear.Focus(), "Clear search is reachable from the keyboard.");
        host.KeyTextInput("界");
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(search.IsFocused && search.Text == beforeClearEdit + "界", "Typing on Clear resumes the query.");
        Check(clear.Focus(), "Clear is still reachable after editing.");
        Move(Key.Back, PhysicalKey.Backspace);
        Check(search.IsFocused && search.Text == beforeClearEdit, "Backspace on Clear edits without discarding the query.");
        var clearPoint = clear.TranslatePoint(new Point(clear.Bounds.Width / 2, clear.Bounds.Height / 2), host)!.Value;
        host.MouseDown(clearPoint, MouseButton.Left); host.MouseUp(clearPoint, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Check(vm.IsStartOpen && vm.IsPinnedOpen && search.IsFocused && !clear.IsVisible,
            "Clearing a search restores quick actions and keeps typing focus.");
        var pin = new ShellTaskbarEntry(terminal.Id, terminal.DisplayName, "T", null, true, 0, false, false);
        var hiddenPin = pin with { Id = new RelaxKonOS.Core.Applications.AppId("test.hidden") };
        state.PublishDesktop(state.Desktop! with { TaskbarEntries = [hiddenPin, pin] });
        Dispatcher.UIThread.RunJobs();
        host.UpdateLayout();
        var pins = view.FindControl<ItemsControl>("PinnedTiles")!;
        var pinTile = pins.GetVisualDescendants().OfType<Button>().Single();
        Check(Equals(pinTile.DataContext, terminal) && pinTile.IsEffectivelyVisible &&
            Equals(ToolTip.GetTip(pinTile), "终端 · Needs components") &&
            Avalonia.Automation.AutomationProperties.GetName(pinTile) == "终端 · Needs components" &&
            pinTile.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "Needs components"),
            "Start shows only catalog pins with their current availability.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        state.PublishDesktop(state.Desktop! with { TaskbarEntries = [pin] });
        Dispatcher.UIThread.RunJobs();
        Check(pinTile.IsFocused, "Unrelated taskbar changes preserve keyboard focus on a pin.");
        Move(Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        var pinAction = pinTile.ContextMenu?.Items.OfType<MenuItem>().SingleOrDefault();
        Check(pinTile.ContextMenu is { IsOpen: true } && pinAction is { IsFocused: true } &&
            Equals(pinAction.Header, vm.UnpinFromTaskbar) && Equals(pinAction.CommandParameter, terminal),
            $"Shift+F10 focuses Unpin for the selected Start tile (open={pinTile.ContextMenu?.IsOpen}, focused={pinAction?.IsFocused}).");
        Move(Key.Escape, PhysicalKey.Escape);
        Check(vm.IsStartOpen && pinTile.IsFocused && !pinTile.ContextMenu!.IsOpen,
            "Escape leaves the pin menu and restores the Start tile.");
        var otherPin = pin with { Id = anotherTerminal.Id, DisplayName = anotherTerminal.DisplayName };
        state.PublishDesktop(state.Desktop! with { Applications = [terminal, anotherTerminal], TaskbarEntries = [otherPin, pin] });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(pinTile.IsFocused && vm.PinnedApplications.Count == 2,
            "Pinning another application ahead of the current tile preserves focus.");
        var originalSize = (host.Width, host.Height);
        host.Width = 320;
        host.Height = 600;
        foreach (var locale in new[] { "ja-JP", "zh-CN", "en-US" })
        {
            var previous = culture;
            culture = locale;
            languageChanged?.Invoke(language, new ShellLanguageChangedEventArgs(previous, locale));
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var expectedHint = locale switch
            {
                "ja-JP" => "開いているウィンドウはありません。",
                "zh-CN" => "当前没有打开的窗口。",
                _ => "No windows are open."
            };
            Check(vm.EmptyTaskView == expectedHint, $"{locale}: Task View uses the package language.");
            var pinnedButtons = pins.GetVisualDescendants().OfType<Button>().ToArray();
            Check(localizer.Culture == locale && pinTile.IsFocused && pinnedButtons.Length == 2 &&
                pinnedButtons[0].TranslatePoint(default, pins) is { } firstAt &&
                pinnedButtons[1].TranslatePoint(default, pins) is { } nextAt && firstAt.Y == nextAt.Y &&
                nextAt.X + pinnedButtons[1].Bounds.Width <= pins.Bounds.Width + 1 &&
                heading.TextLayout.TextLines.Count == 1 && heading.TextLayout.Width <= heading.Bounds.Width + 1,
                $"{locale}: Both pins and the complete section heading fit the narrow launcher.");
            using var narrowFrame = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(320, 600));
            narrowFrame.Render(view);
            narrowFrame.Save(Path.Combine(previewDirectory, $"windows11-pins-{locale}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        (host.Width, host.Height) = originalSize;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        state.PublishDesktop(state.Desktop! with { TaskbarEntries = [pin], Applications = [terminal] });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(pinTile.IsFocused && vm.PinnedApplications.Count == 1,
            "Unpinning a neighboring application keeps the remaining tile focused.");
        var pinActions = (DesktopClipboardProxy)(object)actions;
        var beforeUnpin = pinActions.Handler;
        var unpinCalls = 0;
        pinActions.Handler = (method, values) =>
        {
            if (method.Name != nameof(IShellActions.SetTaskbarPinnedAsync)) return beforeUnpin(method, values);
            Check(Equals(values![0], pin.Id) && Equals(values[1], false), "Start requests unpinning the focused application.");
            unpinCalls++;
            state.PublishDesktop(state.Desktop! with { TaskbarEntries = [pin with { IsPinned = false }] });
            return Task.CompletedTask;
        };
        Move(Key.Apps, PhysicalKey.ContextMenu);
        Check(pinTile.ContextMenu is { IsOpen: true } keyboardMenu &&
            keyboardMenu.Items.OfType<MenuItem>().Single().IsFocused,
            "The menu key keeps the Start pin command focused after release.");
        Move(Key.Enter, PhysicalKey.Enter);
        Check(unpinCalls == 1 && vm.IsStartOpen && !pinTile.ContextMenu!.IsOpen,
            "Enter unpins once and closes only the pin menu.");
        Check(search.IsFocused && !pins.IsVisible && vm.StartSectionTitle == vm.QuickActions,
            $"Removing the focused last pin restores search focus and quick actions (focus={host.FocusManager?.GetFocusedElement()}, pins={pins.IsVisible}, title={vm.StartSectionTitle}).");
        state.PublishDesktop(state.Desktop! with { TaskbarEntries = [pin] });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var pointerPin = pins.GetVisualDescendants().OfType<Button>().Single();
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(pointerPin.IsFocused, "The restored pin has focus before right-click.");
        var pinPoint = pointerPin.TranslatePoint(new Point(24, 24), host)!.Value;
        host.MouseDown(pinPoint, MouseButton.Right);
        host.MouseUp(pinPoint, MouseButton.Right);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(pointerPin.ContextMenu is { IsOpen: true }, "Right-click opens the Start pin menu.");
        var pointerAction = pointerPin.ContextMenu!.Items.OfType<MenuItem>().Single();
        Check(pointerAction.Focus(), "The pointer menu accepts keyboard input.");
        Move(Key.Enter, PhysicalKey.Enter);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        pinActions.Handler = beforeUnpin;
        Check(unpinCalls == 2 && !pointerPin.ContextMenu.IsOpen && !pins.IsVisible && vm.IsStartOpen,
            "The pointer menu removes the last pin once and keeps Start open.");
        Check(search.IsFocused, "Unpinning from the pointer menu restores search focus.");
        state.PublishDesktop(state.Desktop! with { TaskbarEntries = [] });
        var pinnedOverview = view.FindControl<Button>("StartTaskView")!;
        host.Width = 320;
        host.Height = 420;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var actionGrid = view.FindControl<Control>("StartActions")!;
        var quickTiles = actionGrid.GetVisualDescendants().OfType<Button>().ToArray();
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(quickTiles[0].IsFocused, "Down enters quick actions when there are no pins.");
        DesktopShellSwitchChecks.CheckLauncherFeedback(host, quickTiles[0]);
        Move(Key.Down, PhysicalKey.ArrowDown);
        using (var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(320,420)))
        {
            frame.Render(view);
            frame.Save(Path.Combine(previewDirectory, "windows11-quick.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        Check(quickTiles[2].IsFocused, "Narrow quick actions use two columns.");
        host.Height = 340;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Move(Key.End, PhysicalKey.End);
        Check(pinnedOverview.IsFocused && view.FindControl<ScrollViewer>("QuickActionsScroll")!.Offset.Y > 0,
            "End reveals the final quick action.");
        var quickActions = view.FindControl<ScrollViewer>("QuickActionsScroll")!;
        StartShortcut(Key.F, PhysicalKey.F, RawInputModifiers.Control);
        var quickPosition = quickActions.Offset.Y;
        Check(quickPosition > 0, "Entering the search field preserves the scrolled quick actions.");
        search.Text = "missing";
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        StartShortcut(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        Check(search.IsFocused && vm.IsPinnedOpen && Math.Abs(quickActions.Offset.Y - quickPosition) < 1,
            "Returning from search keeps the pinned page at its previous position.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Move(Key.Home, PhysicalKey.Home);
        Move(Key.Up, PhysicalKey.ArrowUp);
        Check(search.IsFocused, "Up returns to search.");
        host.Width = 1000;
        host.Height = 700;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Move(Key.Down, PhysicalKey.ArrowDown);
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(quickTiles[3].IsFocused, "Wide quick actions use three columns.");
        Move(Key.End, PhysicalKey.End);
        host.Width = 320;
        host.Height = 340;
        var homeScroll = view.FindControl<ScrollViewer>("QuickActionsScroll")!;
        void CheckOverviewVisible(string reason)
        {
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var top = pinnedOverview.TranslatePoint(default, homeScroll)!.Value.Y;
            Check(pinnedOverview.IsFocused && top >= 0 && top + pinnedOverview.Bounds.Height <= homeScroll.Viewport.Height + 1,
                reason);
        }
        CheckOverviewVisible("Resizing keeps the focused quick action in view.");
        state.PublishDesktop(state.Desktop! with { TaskbarEntries = [pin] });
        CheckOverviewVisible("Adding a pin keeps the focused quick action in view.");
        Move(Key.Escape, PhysicalKey.Escape);
        view.FindControl<Button>("StartButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(search.IsFocused && homeScroll.Offset.Y == 0, "Reopening Start reveals the pins above quick actions.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Move(Key.End, PhysicalKey.End);
        homeScroll.Offset = default;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(homeScroll.Offset.Y == 0 && pinnedOverview.IsFocused,
            "Scrolling without resizing does not snap back to keyboard focus.");
        Move(Key.Home, PhysicalKey.Home);
        Check(pins.IsKeyboardFocusWithin, "Home moves from quick actions to the first pin.");
        DesktopShellSwitchChecks.CheckLauncherFeedback(host, pins.GetVisualDescendants().OfType<Button>().Single(b => b.IsFocused));
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(quickTiles[0].IsFocused, "Down moves from the last pin row into quick actions.");
        state.PublishDesktop(state.Desktop! with { TaskbarEntries = [] });
        host.Width = 1000;
        host.Height = 700;
        Dispatcher.UIThread.RunJobs();
        host.UpdateLayout();
        var overviewPoint = pinnedOverview.TranslatePoint(new Point(pinnedOverview.Bounds.Width / 2, pinnedOverview.Bounds.Height / 2), host)!.Value;
        host.MouseDown(overviewPoint, MouseButton.Left); host.MouseUp(overviewPoint, MouseButton.Left);
        Check(overviewCalls == 2 && !vm.IsStartOpen, "Start dismisses when Task View opens.");
        overviewAvailable = false;
        PressTaskbar(startOpener);
        pinnedOverview.Focus();
        Move(Key.Enter, PhysicalKey.Enter);
        void CheckEmptyOverview(Button source)
        {
            var hint = Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout(source) as Flyout;
            Check(vm.IsStartOpen && hint is { IsOpen: true, Content: TextBlock text } &&
                text.Text == vm.EmptyTaskView, "Empty Task View keeps Start open and explains why at " + source.Name);
            var originalQuery = vm.SearchQuery;
            var message = (TextBlock)hint!.Content!;
            var previousCulture = culture;
            foreach (var locale in new[] { "zh-CN", "ja-JP", previousCulture })
            {
                var previous = culture;
                culture = locale;
                languageChanged?.Invoke(language, new ShellLanguageChangedEventArgs(previous, locale));
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(hint.IsOpen && message.IsFocused && message.Text == vm.EmptyTaskView &&
                    message.TextLayout.TextLines.All(line => !line.HasCollapsed),
                    $"{source.Name} keeps the open Task View hint focused and readable in {locale}.");
            }
            Move(Key.Escape, PhysicalKey.Escape);
            Check(!hint.IsOpen && source.IsFocused && vm.IsStartOpen && vm.SearchQuery == originalQuery,
                $"Escape dismisses only the Task View hint and returns to {source.Name}.");
            foreach (var (key, physical, modifiers) in new[]
            {
                (Key.BrowserBack, PhysicalKey.BrowserBack, RawInputModifiers.None),
                (Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt)
            })
            {
                Move(Key.Enter, PhysicalKey.Enter);
                var nextHint = (Flyout)Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout(source)!;
                Check(nextHint.IsOpen, $"Reopen Task View from {source.Name}.");
                Move(key, physical, modifiers);
                Check(!nextHint.IsOpen && source.IsFocused && vm.IsStartOpen && vm.SearchQuery == originalQuery,
                    $"{key} dismisses only the Task View hint and returns to {source.Name}.");
            }
        }
        CheckEmptyOverview(pinnedOverview);
        queryField.Text = "files";
        PressTaskbar(taskView);
        CheckEmptyOverview(taskView);
        Check(overviewCalls == 8 && vm.SearchQuery == "files", "Taskbar Task View preserves the search draft.");
        overviewAvailable = true;
        PressTaskbar(taskView);
        Check(overviewCalls == 9 && !vm.IsStartOpen && vm.SearchQuery.Length == 0,
            "Retry closes Start and clears its draft once overview opens.");
        vm.ToggleStartCommand.Execute(null);
        vm.ToggleAllAppsCommand.Execute(null);
        vm.SearchQuery = "missing";
        Check(RelaxKonOS.UI.NativeSurfaceLayer.GetFlyoutOpen(view.WindowHostSurface), "Start covers native video.");
        vm.ToggleQuickSettingsCommand.Execute(null);
        Check(RelaxKonOS.UI.NativeSurfaceLayer.GetFlyoutOpen(view.WindowHostSurface), "Quick settings covers native video.");
        Check(vm.IsQuickSettingsOpen && !vm.IsStartOpen && !vm.IsAllAppsOpen && vm.SearchQuery.Length == 0,
            "Quick settings closes Start without retaining a stale search.");
        vm.CloseFlyoutsCommand.Execute(null);
        Check(!RelaxKonOS.UI.NativeSurfaceLayer.GetFlyoutOpen(view.WindowHostSurface), "Dismissing flyouts releases native video.");
        Check(vm.SearchQuery.Length == 0 && vm.IsPinnedOpen, "closing Start resets its search.");
        var styleEntries = Enumerable.Range(1, 8).Select(i =>
            new ShellDesktopStyleEntry($"style-{i}", $"桌面 {i} · Long desktop style name for accessibility", "1.0")).ToArray();
        var currentStyle = new ShellDesktopStyleEntry("com.example.windows11-desktop", "Windows 11", "1.7.19");
        state.PublishDesktop(state.Desktop! with { DesktopStyles = [currentStyle] });
        Check(!vm.HasDesktopStyles && vm.DesktopStyleEntries.Count == 0, "The current shell alone needs no switcher.");
        host.Width = 320;
        host.Height = 210;
        state.PublishDesktop(state.Desktop! with { DesktopStyles = [currentStyle, .. styleEntries] });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var styles = view.FindControl<ItemsControl>("StyleChoices")!;
        var styleScroll = view.FindControl<ScrollViewer>("StyleScroller")!;
        var choices = styles.GetVisualDescendants().OfType<Button>().ToArray();
        bool VisibleChoice(Button choice) => choice.TranslatePoint(default, styleScroll) is { } pt &&
            pt.Y >= -1 && pt.Y + choice.Bounds.Height <= styleScroll.Viewport.Height + 1 &&
            pt.X >= 0 && pt.X + choice.Bounds.Width <= styleScroll.Viewport.Width + 1;
        Check(choices.Length == 8 && VisibleChoice(choices[0]) && choices[0].Focus(NavigationMethod.Tab),
            "The first desktop style fits a compact desktop.");
        Move(Key.End, PhysicalKey.End);
        Check(choices[^1].IsFocused && VisibleChoice(choices[^1]) &&
            Avalonia.Automation.AutomationProperties.GetName(choices[^1]) == styleEntries[^1].DisplayName &&
            Equals(ToolTip.GetTip(choices[^1]), styleEntries[^1].DisplayName), "End reveals the last style with its full name.");
        using (var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(320, 210)))
        {
            frame.Render(view);
            frame.Save(Path.Combine(previewDirectory, "windows11-styles.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        Move(Key.Home, PhysicalKey.Home);
        Check(choices[0].IsFocused && VisibleChoice(choices[0]), "Home scrolls to the first style.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(choices[1].IsFocused && activatedStyles.Count == 0, "Moving focus does not switch desktop style.");
        var compactWidth = styleScroll.Viewport.Width;
        host.Width = 1100;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(styleScroll.Viewport.Width >= compactWidth + 90 && VisibleChoice(choices[1]) && choices[1].IsFocused,
            "Wide desktop styles gain label space without losing the focused choice.");
        host.Width = 320;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(styleScroll.Viewport.Width == compactWidth && choices[1].IsFocused && VisibleChoice(choices[1]),
            "Shrinking the style picker preserves desktop space and focus.");
        state.PublishDesktop(state.Desktop! with { DesktopStyles = styleEntries[1..^1] });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(choices[1].IsFocused, "Removing a different style preserves keyboard focus.");
        vm.OpenDesktopStyleCommand.Execute(styleEntries[^1]);
        vm.OpenDesktopStyleCommand.Execute(currentStyle);
        Check(activatedStyles.Count == 0, "Removed and current styles cannot trigger a switch.");
        Move(Key.Enter, PhysicalKey.Enter);
        Check(activatedStyles.SequenceEqual(["style-2"]), "Enter activates only the focused style.");
        state.PublishDesktop(state.Desktop! with { DesktopStyles = [] });
        host.Width = 1000;
        host.Height = 700;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(!styles.IsEffectivelyVisible, "The empty style list releases its desktop column.");
        state.PublishDesktop(state.Desktop! with { DesktopEntries = state.Desktop!.DesktopEntries.Select(entry => entry.Id == "app"
            ? entry with { Availability = new("Stopped", "Stopped", true) } : entry).ToArray() });
        Check(vm.DesktopEntries.Single(entry => entry.Id == "app").Availability is { State: "Stopped", IsReady: true },
            "desktop dependency badges update when host availability changes.");
        host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Button[] Icons() => view.GetVisualDescendants().OfType<Button>().Where(button => button.DataContext is ShellDesktopEntry).ToArray();
        var buttons = Icons();
        Check(buttons.Length == 2, "application shortcut and file render together.");
        var stoppedSnapshot = state.Desktop!;
        buttons[0].Focus();
        foreach (var status in new ShellApplicationAvailability?[] { null, new("Missing", "Needs components", false), new("Stopped", "Stopped", true) })
        {
            state.PublishDesktop(stoppedSnapshot with
            {
                DesktopEntries = stoppedSnapshot.DesktopEntries.Select(entry =>
                    entry.Id == "app" ? entry with { Availability = status } : entry).ToArray()
            });
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            buttons = Icons();
            var fullName = status is null ? "App shortcut" : $"App shortcut · {status.Label}";
            var marker = buttons[0].GetVisualDescendants().OfType<DesktopAvailabilityBadge>()
                .SingleOrDefault(item => item.IsVisible);
            ApplicationReadinessShellChecks.CheckShortcutArtwork(buttons[0], marker);
            Check(!buttons[1].GetVisualDescendants().OfType<Border>().Any(b => b.IsEffectivelyVisible &&
                (b.Classes.Contains("shortcut-mark") || b.Classes.Contains("launcher-symbol"))),
                "A desktop file keeps its own artwork without a shortcut mark.");
            Check(buttons[0].IsFocused && Equals(ToolTip.GetTip(buttons[0]), fullName) &&
                Avalonia.Automation.AutomationProperties.GetName(buttons[0]) == fullName &&
                (marker != null) == (status != null) &&
                (marker == null || (marker.CanOpen == status?.IsReady && marker.Bounds.Size == new Size(16, 16))),
                $"Desktop readiness updates focus, badge and full label for {fullName}.");
        }
        var desktopBeforeRetarget = state.Desktop!;
        var longCaption = new string('W', 80) + ".txt";
        state.PublishDesktop(desktopBeforeRetarget with
        {
            DesktopEntries = desktopBeforeRetarget.DesktopEntries.Select(item =>
                item.Id == "app" ? item : item with { DisplayName = longCaption }).ToArray()
        });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        buttons = Icons();
        buttons[1].Focus(NavigationMethod.Directional);
        Dispatcher.UIThread.RunJobs();
        Check(ToolTip.GetIsOpen(buttons[1]) && Equals(ToolTip.GetTip(buttons[1]), longCaption),
            "Keyboard focus reveals the complete clipped desktop file name.");
        Move(Key.Escape, PhysicalKey.Escape);
        Check(!ToolTip.GetIsOpen(buttons[1]) && buttons[1].IsFocused && !vm.DesktopEntries.Any(item => item.IsSelected),
            "Escape closes the desktop tip and still clears selection without moving focus.");
        buttons[0].Focus(NavigationMethod.Tab);
        buttons[1].Focus(NavigationMethod.Directional);
        Dispatcher.UIThread.RunJobs();
        Check(ToolTip.GetIsOpen(buttons[1]), "Revisiting the clipped name restores its tip.");
        buttons[0].Focus(NavigationMethod.Tab);
        Dispatcher.UIThread.RunJobs();
        Check(!ToolTip.GetIsOpen(buttons[1]) && !ToolTip.GetIsOpen(buttons[0]),
            "Moving to a short caption closes the old tip without opening another.");
        state.PublishDesktop(desktopBeforeRetarget);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        buttons = Icons();
        var unchangedFileButton = buttons[1];
        var changedAppId = new RelaxKonOS.Core.Applications.AppId("test.retarget");
        state.PublishDesktop(desktopBeforeRetarget with
        {
            DesktopEntries = desktopBeforeRetarget.DesktopEntries.Select(item =>
                item.Id == "app" ? item with { ApplicationId = changedAppId } : item).ToArray()
        });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(Icons()[0].DataContext is ShellDesktopEntry updated && updated.ApplicationId == changedAppId &&
            ReferenceEquals(Icons()[1], unchangedFileButton),
            "An application target change updates the shortcut without recreating adjacent files.");
        state.PublishDesktop(desktopBeforeRetarget);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        buttons = Icons();
        Check(buttons[0].Focus(NavigationMethod.Tab), "desktop shortcut receives keyboard focus.");
        Move(Key.Enter, PhysicalKey.Enter);
        Check(openedDesktopIds.SequenceEqual(["app"]), "Enter opens the focused desktop shortcut exactly once.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(buttons[1].IsFocused && vm.DesktopEntries[1].IsSelected, "Down selects and focuses the next desktop file.");
        Move(Key.Up, PhysicalKey.ArrowUp);
        Check(buttons[0].IsFocused && vm.DesktopEntries[0].IsSelected, "Up returns to the shortcut.");
        var iconSurface = view.GetVisualDescendants().OfType<DesktopShortcutsView>().Single();
        var desktopScroll = view.FindControl<ScrollViewer>("DesktopScroller")!;
        desktopScroll.Width = 164;
        iconSurface.Height = 110;
        host.UpdateLayout();
        bool InDesktop(int index) => buttons[index].TranslatePoint(default, desktopScroll) is { } p &&
            p.X >= 0 && p.X + buttons[index].Bounds.Width <= desktopScroll.Viewport.Width + 1;
        Check(InDesktop(0) && !InDesktop(1), "Desktop initially shows the first column.");
        var desktopPoint = buttons[0].TranslatePoint(new Point(45, 45), host)!.Value;
        void WheelDesktop(double direction)
        {
            host.MouseWheel(desktopPoint, new Vector(0, direction), RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        }
        var firstColumnOffset = desktopScroll.Offset.X;
        WheelDesktop(-0.25);
        Check(desktopScroll.Offset.X == firstColumnOffset && InDesktop(0), "Fine wheel input keeps the first column intact.");
        WheelDesktop(-0.75);
        Check(InDesktop(1), "Wheel exposes the last desktop column.");
        var edge = buttons[1].TranslatePoint(new Point(-5, -5), host)!.Value;
        host.MouseDown(edge, MouseButton.Left); host.MouseMove(desktopPoint); host.MouseUp(desktopPoint, MouseButton.Left);
        Check(vm.DesktopEntries[1].IsSelected && !vm.DesktopEntries[0].IsSelected, "Marquee targets the visible file after scrolling.");
        WheelDesktop(1);
        Check(InDesktop(0), "Wheel returns to the first desktop column.");
        buttons[0].Focus(NavigationMethod.Tab);
        Move(Key.Right, PhysicalKey.ArrowRight);
        Check(InDesktop(1) && buttons[1].IsFocused && vm.DesktopEntries[1].IsSelected, "Right follows the new column after reflow.");
        Move(Key.Left, PhysicalKey.ArrowLeft);
        Check(buttons[0].IsFocused && vm.DesktopEntries[0].IsSelected, "Left returns across desktop columns.");
        Check(InDesktop(0), "Keyboard navigation scrolls back to the first icon.");
        var originalDesktop = state.Desktop!;
        state.PublishDesktop(originalDesktop with
        {
            DesktopEntries = Enumerable.Range(0, 8).Select(i => entries[1] with { Id = $"file-{i}", DisplayName = $"报告{i}.txt" }).ToArray()
        });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        buttons = Icons();
        buttons[0].Focus(NavigationMethod.Tab);
        Move(Key.End, PhysicalKey.End);
        Check(buttons[7].IsFocused && InDesktop(7) && vm.DesktopEntries[7].IsSelected, "End selects and reveals the eighth column.");
        view.FindControl<Grid>("DesktopArea")!.Focus();
        host.KeyTextInput("报告");
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(buttons[0].IsFocused && InDesktop(0), "Committed Chinese text finds the first desktop prefix from the wallpaper.");
        DesktopClipboardChecks.CheckIconFocus(buttons[0], false);
        Move(Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
        Check(buttons[7].IsFocused && InDesktop(7), "Shift+F3 wraps to the last matching desktop icon.");
        Move(Key.F3, PhysicalKey.F3);
        Check(buttons[0].IsFocused && InDesktop(0), "F3 wraps back to the first matching desktop icon.");
        host.KeyTextInput("e\u0301?");
        Move(Key.Back, PhysicalKey.Backspace);
        Check(buttons[0].IsFocused, "A still-unmatched query does not move desktop focus.");
        Move(Key.Back, PhysicalKey.Backspace);
        Move(Key.F3, PhysicalKey.F3);
        Check(buttons[1].IsFocused, "Backspace removes a whole unmatched combining character and restores the Chinese matches.");
        host.KeyTextInput("5");
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(buttons[5].IsFocused && InDesktop(5) && vm.DesktopEntries.Single(item => item.IsSelected).Id == "file-7",
            "Continued typing reveals a later icon without replacing the desktop selection.");
        Move(Key.End, PhysicalKey.End);
        DesktopClipboardChecks.CheckIconFocus(buttons[7], true);
        var beforeRefresh = state.Desktop!;
        var selectedIcon = buttons[7];
        var inserted = entries[1] with { Id = "incoming", DisplayName = "New file" };
        state.PublishDesktop(beforeRefresh with { DesktopEntries = [inserted, .. beforeRefresh.DesktopEntries] });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        buttons = Icons();
        Check(buttons.Length == 9 && ReferenceEquals(buttons[8], selectedIcon) && selectedIcon.IsFocused &&
            InDesktop(8) && vm.DesktopEntries[8].IsSelected,
            "Inserting a desktop file keeps the focused icon visible in its new column.");
        state.PublishDesktop(beforeRefresh with { DesktopEntries = beforeRefresh.DesktopEntries.Select((item, index) =>
            index == 0 ? item with { DisplayName = "Renamed file" } : item).ToArray() });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        buttons = Icons();
        Check(buttons.Length == 8 && ReferenceEquals(buttons[7], selectedIcon) && selectedIcon.IsFocused &&
            InDesktop(7) && vm.DesktopEntries[0].DisplayName == "Renamed file",
            "Removing and renaming other icons preserve the focused desktop file.");
        state.PublishDesktop(beforeRefresh);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        buttons = Icons();
        Move(Key.PageUp, PhysicalKey.PageUp, RawInputModifiers.Control);
        Check(buttons[6].IsFocused && InDesktop(6) && vm.DesktopEntries[7].IsSelected,
            "Ctrl+PageUp reveals the preceding desktop column without changing selection.");
        Move(Key.PageDown, PhysicalKey.PageDown);
        Check(buttons[7].IsFocused && InDesktop(7), "PageDown reveals the last desktop column.");
        Move(Key.Home, PhysicalKey.Home);
        Check(buttons[0].IsFocused && InDesktop(0) && vm.DesktopEntries[0].IsSelected, "Home returns to the first column.");
        for (var i = 1; i < buttons.Length; i++) WheelDesktop(-1);
        Check(buttons.Length == 8 && InDesktop(7), "Repeated wheel input reaches the eighth desktop column.");
        Check(buttons[0].IsFocused && !InDesktop(0), "Wheel scrolling leaves keyboard focus on the first icon.");
        host.KeyPress(Key.Enter, default, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Move(Key.Enter, PhysicalKey.Enter);
        Check(InDesktop(0) && buttons[0].IsFocused && openedDesktopIds.Count == 1,
            "Holding Enter reveals the scrolled-away desktop shortcut without opening it.");
        desktopScroll.Width = 80;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        for (var i = 1; i < buttons.Length; i++) WheelDesktop(-1);
        Check(desktopScroll.Viewport.Width < buttons[0].Bounds.Width &&
            buttons[0].TranslatePoint(default, desktopScroll) is { } hidden && hidden.X + buttons[0].Bounds.Width <= 0,
            "The first shortcut is completely hidden in a viewport narrower than one tile.");
        Move(Key.Enter, PhysicalKey.Enter);
        Check(openedDesktopIds.Count == 1 && buttons[0].TranslatePoint(default, desktopScroll) is { } revealed &&
            revealed.X < desktopScroll.Viewport.Width && revealed.X + buttons[0].Bounds.Width > 0,
            "Enter reveals an oversized desktop shortcut before activation.");
        vm.ClearDesktopSelection();
        Move(Key.Space, PhysicalKey.Space);
        Check(vm.DesktopEntries[0].IsSelected && openedDesktopIds.Count == 1,
            "An oversized shortcut can be selected once visible without another reveal.");
        desktopScroll.Width = 164;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        for (var i = 1; i < buttons.Length; i++) WheelDesktop(-1);
        for (var i = 1; i < buttons.Length; i++) WheelDesktop(1);
        Check(InDesktop(0), "Repeated wheel input returns to the first desktop column.");
        var dragStart = buttons[0].TranslatePoint(new Point(44, -5), host)!.Value;
        var dragEdge = new Point(desktopScroll.TranslatePoint(default, host)!.Value.X + desktopScroll.Viewport.Width - 3, dragStart.Y + 55);
        host.MouseDown(dragStart, MouseButton.Left);
        host.MouseMove(dragEdge);
        var reached = SpinWait.SpinUntil(() =>
        {
            using var tick = new CancellationTokenSource(60);
            Dispatcher.UIThread.MainLoop(tick.Token);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            return InDesktop(3) && vm.DesktopEntries[3].IsSelected;
        }, 2500);
        host.MouseUp(dragEdge, MouseButton.Left);
        Check(reached && vm.DesktopEntries.Take(4).All(item => item.IsSelected),
            $"Edge drag {dragStart} to {dragEdge}: reached={reached}, offset={desktopScroll.Offset}, selection={string.Join(",", vm.DesktopEntries.Select(item => item.IsSelected))}");
        var releasedOffset = desktopScroll.Offset;
        using (var pause = new CancellationTokenSource(160)) Dispatcher.UIThread.MainLoop(pause.Token);
        Check(desktopScroll.Offset == releasedOffset, "Releasing the pointer stops marquee scrolling.");
        desktopScroll.Offset = default;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        host.MouseDown(dragStart, MouseButton.Left);
        var outsideDrag = new Point(dragEdge.X + 400, dragEdge.Y);
        host.MouseMove(outsideDrag);
        Check(vm.DesktopEntries[0].IsSelected && !vm.DesktopEntries[3].IsSelected,
            "Pointer capture outside the viewport does not select hidden columns ahead of scrolling.");
        Move(Key.Escape, PhysicalKey.Escape);
        var cancelledOffset = desktopScroll.Offset;
        using (var pause = new CancellationTokenSource(160)) Dispatcher.UIThread.MainLoop(pause.Token);
        host.MouseUp(outsideDrag, MouseButton.Left);
        Check(desktopScroll.Offset == cancelledOffset && vm.DesktopEntries.All(item => !item.IsSelected),
            "Escape cancels edge scrolling and clears the marquee.");
        desktopScroll.Offset = default;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        buttons[0].Focus(NavigationMethod.Tab);
        Move(Key.Home, PhysicalKey.Home);
        desktopScroll.Width = 340;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Move(Key.PageDown, PhysicalKey.PageDown);
        Check(buttons[2].IsFocused && InDesktop(2), "A three-column desktop keeps one column in common.");
        Move(Key.PageDown, PhysicalKey.PageDown, RawInputModifiers.Shift);
        Check(buttons[4].IsFocused && InDesktop(4) && vm.DesktopEntries.Count(entry => entry.IsSelected) == 3,
            "Shift+PageDown selects every icon across the page.");
        Move(Key.PageUp, PhysicalKey.PageUp);
        Check(buttons[2].IsFocused && InDesktop(2) && vm.DesktopEntries.Count(entry => entry.IsSelected) == 1,
            "PageUp returns to the previous page and selects the focused icon.");
        desktopScroll.Width = 164;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        iconSurface.Height = 320;
        host.UpdateLayout();
        buttons[2].Focus(NavigationMethod.Tab);
        Move(Key.Right, PhysicalKey.ArrowRight);
        Check(buttons[5].IsFocused, "A full column preserves the third row.");
        Move(Key.Right, PhysicalKey.ArrowRight);
        Check(buttons[7].IsFocused && InDesktop(7) && vm.DesktopEntries[7].IsSelected,
            "The last short column selects its closest row.");
        Move(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Control);
        Check(buttons[5].IsFocused && vm.DesktopEntries[7].IsSelected,
            "Ctrl+Left restores the original row without moving the selection.");
        Move(Key.PageDown, PhysicalKey.PageDown);
        Move(Key.PageUp, PhysicalKey.PageUp);
        Check(buttons[5].IsFocused, "PageUp returns to the original row above the short column.");
        Move(Key.Right, PhysicalKey.ArrowRight);
        iconSurface.Height = 110;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(buttons[7].IsFocused && InDesktop(7) && vm.DesktopEntries[7].IsSelected, "Shortening the desktop keeps the focused icon visible and selected.");
        iconSurface.Height = 320;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Move(Key.Right, PhysicalKey.ArrowRight);
        Check(buttons[7].IsFocused, "Right stops at the last column.");
        Move(Key.Left, PhysicalKey.ArrowLeft);
        Check(buttons[4].IsFocused, "Left preserves the new row.");
        Move(Key.Home, PhysicalKey.Home, RawInputModifiers.Shift);
        Check(buttons[0].IsFocused && InDesktop(0) && vm.DesktopEntries.Where(entry => entry.IsSelected)
            .SequenceEqual(vm.DesktopEntries.Take(5)), "Shift+Home selects through the anchor in the second column.");
        Move(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
        Check(buttons[3].IsFocused && vm.DesktopEntries.Where(entry => entry.IsSelected)
            .SequenceEqual(vm.DesktopEntries.Skip(3).Take(2)), "Shift+Right shrinks the range without losing its anchor.");
        Move(Key.End, PhysicalKey.End, RawInputModifiers.Shift);
        Check(buttons[7].IsFocused && InDesktop(7) && vm.DesktopEntries.Where(entry => entry.IsSelected)
            .SequenceEqual(vm.DesktopEntries.Skip(4)), "Shift+End extends past the anchor into the last short column.");
        Move(Key.Home, PhysicalKey.Home);
        Check(vm.DesktopEntries.Count(entry => entry.IsSelected) == 1 && buttons[0].IsFocused,
            "Plain Home replaces the range with one selection.");
        desktopScroll.Width = 400;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        void ClickIcon(int index, RawInputModifiers modifiers)
        {
            var point = buttons[index].TranslatePoint(new Point(40, 40), host)!.Value;
            host.MouseDown(point, MouseButton.Left, modifiers);
            host.MouseUp(point, MouseButton.Left, modifiers);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        }
        ClickIcon(0, RawInputModifiers.None);
        ClickIcon(0, RawInputModifiers.Control);
        Check(openedDesktopIds.Count == 1, "A quick Ctrl-click on the same icon changes selection without opening it.");
        ClickIcon(1, RawInputModifiers.Shift);
        ClickIcon(1, RawInputModifiers.Shift);
        Check(openedDesktopIds.Count == 1, "Repeated Shift-clicks do not open desktop entries.");
        ClickIcon(2, RawInputModifiers.None);
        ClickIcon(0, RawInputModifiers.Control);
        ClickIcon(2, RawInputModifiers.Control | RawInputModifiers.Shift);
        Check(vm.DesktopEntries.Count(item => item.IsSelected) == 3, "Ctrl+Shift-click fills the range even when its endpoint is selected.");
        Move(Key.Home, PhysicalKey.Home, RawInputModifiers.Control | RawInputModifiers.Shift);
        Check(vm.DesktopEntries.Where(item => item.IsSelected).SequenceEqual(new[] { vm.DesktopEntries[0], vm.DesktopEntries[2] }),
            "Retracting an additive range restores both originally selected icons and drops the intermediate icon.");
        ClickIcon(0, RawInputModifiers.None);
        ClickIcon(2, RawInputModifiers.Control);
        ClickIcon(1, RawInputModifiers.Control | RawInputModifiers.Shift);
        Check(vm.DesktopEntries.Count(item => item.IsSelected) == 3, "Adding a range keeps selected icons outside it.");
        ClickIcon(2, RawInputModifiers.None);
        ClickIcon(0, RawInputModifiers.Control);
        host.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
        host.KeyPress(Key.LeftShift, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.ShiftLeft, null);
        ClickIcon(2, RawInputModifiers.Control | RawInputModifiers.Shift);
        host.KeyRelease(Key.LeftShift, RawInputModifiers.Control, PhysicalKey.ShiftLeft, null);
        host.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
        Move(Key.Home, PhysicalKey.Home, RawInputModifiers.Control | RawInputModifiers.Shift);
        Check(vm.DesktopEntries.Count(item => item.IsSelected) == 3, "Releasing the modifiers commits the added icons for the next range.");
        ClickIcon(0, RawInputModifiers.None);
        ClickIcon(2, RawInputModifiers.Control);
        host.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
        ClickIcon(2, RawInputModifiers.Control | RawInputModifiers.Shift);
        host.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
        Check(vm.DesktopEntries.Count(item => item.IsSelected) == 2, "Pressing Ctrl preserves the last clicked anchor rather than the first selected icon.");
        ClickIcon(0, RawInputModifiers.None);
        ClickIcon(2, RawInputModifiers.Control);
        Move(Key.Home, PhysicalKey.Home, RawInputModifiers.Control | RawInputModifiers.Shift);
        Check(vm.DesktopEntries.Count(item => item.IsSelected) == 3, "Ctrl+Shift+Home adds the range to the current selection.");
        ClickIcon(1, RawInputModifiers.None);
        var additiveStart = buttons[0].TranslatePoint(new Point(40, -5), host)!.Value;
        var additiveEnd = additiveStart + new Vector(20, 45);
        host.MouseDown(additiveStart, MouseButton.Left, RawInputModifiers.Control);
        host.MouseMove(additiveEnd);
        Check(vm.DesktopEntries.Count(item => item.IsSelected) == 2 && vm.DesktopEntries[0].IsSelected,
            "Ctrl marquee adds the first icon to the existing selection.");
        host.MouseMove(additiveStart);
        Check(vm.DesktopEntries.Count(item => item.IsSelected) == 1 && !vm.DesktopEntries[0].IsSelected,
            "Retracting the marquee restores just the initial selection.");
        host.MouseMove(additiveEnd);
        host.MouseUp(additiveEnd, MouseButton.Left);
        ClickIcon(2, RawInputModifiers.Shift);
        Check(vm.DesktopEntries.Count(item => item.IsSelected) == 3 && vm.DesktopEntries[0].IsSelected,
            "Shift-click after a marquee starts at the first selected icon.");
        ClickIcon(1, RawInputModifiers.None);
        ClickIcon(6, RawInputModifiers.Shift);
        Check(vm.DesktopEntries.Where(x => x.IsSelected).SequenceEqual(vm.DesktopEntries.Skip(1).Take(6)),
            "Shift-click includes intermediate icons across columns.");
        ClickIcon(3, RawInputModifiers.Shift);
        Check(vm.DesktopEntries.Where(x => x.IsSelected).SequenceEqual(vm.DesktopEntries.Skip(1).Take(3)),
            "A second Shift-click shrinks the original range.");
        Move(Key.Home, PhysicalKey.Home, RawInputModifiers.Shift);
        Check(vm.DesktopEntries.Where(x => x.IsSelected).SequenceEqual(vm.DesktopEntries.Take(2)),
            "Shift+Home keeps the pointer anchor when crossing it.");
        Move(Key.End, PhysicalKey.End, RawInputModifiers.Control);
        Check(buttons[7].IsFocused && vm.DesktopEntries.Where(x => x.IsSelected).SequenceEqual(vm.DesktopEntries.Take(2)),
            "Ctrl+End keeps the selected range while moving focus.");
        Move(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        Check(vm.DesktopEntries[7].IsSelected && vm.DesktopEntries.Count(x => x.IsSelected) == 3,
            "Ctrl+Space adds a nonadjacent icon.");
        Move(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Control);
        Check(buttons[4].IsFocused && vm.DesktopEntries.Count(x => x.IsSelected) == 3,
            "Ctrl+Left leaves nonadjacent selection unchanged.");
        Move(Key.End, PhysicalKey.End, RawInputModifiers.Control);
        Move(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        Check(!vm.DesktopEntries[7].IsSelected && vm.DesktopEntries.Count(x => x.IsSelected) == 2,
            "Ctrl+Space removes the focused icon without launching it.");
        Move(Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        var selectedMenu = buttons.First(b => b.DataContext is ShellDesktopEntry { IsSelected: true }).ContextMenu!;
        Check(selectedMenu.IsOpen && !buttons[7].ContextMenu!.IsOpen && vm.DesktopEntries.Count(x => x.IsSelected) == 2,
            "Shift+F10 opens the multiple selection menu without adding the focused icon.");
        Check(selectedMenu.Items.OfType<MenuItem>().First(item => item.IsEffectivelyEnabled).IsFocused,
            "The selection menu focuses its first enabled command.");
        Move(Key.Escape, PhysicalKey.Escape);
        Check(!selectedMenu.IsOpen && buttons[7].IsFocused && vm.DesktopEntries.Count(x => x.IsSelected) == 2,
            "Escape returns to the unselected focus icon without losing the selection.");
        Move(Key.Apps, PhysicalKey.ContextMenu);
        Check(selectedMenu.IsOpen && !buttons[7].ContextMenu!.IsOpen && vm.DesktopEntries.Count(x => x.IsSelected) == 2,
            "The menu key opens the multiple selection menu without adding the focused icon.");
        Move(Key.Escape, PhysicalKey.Escape);
        Check(!selectedMenu.IsOpen && buttons[7].IsFocused, "The menu key preserves the original focus on dismissal.");
        actions.ClearDesktopSelection();
        buttons[7].Focus();
        Move(Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        Check(buttons[7].ContextMenu!.IsOpen && vm.DesktopEntries.Single(x => x.IsSelected) == vm.DesktopEntries[7],
            "Without a selection Shift+F10 selects the focused icon.");
        buttons[7].ContextMenu!.Close();
        Dispatcher.UIThread.RunJobs();
        state.PublishDesktop(originalDesktop);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        buttons = Icons();
        buttons[0].Focus(NavigationMethod.Tab);
        desktopScroll.ClearValue(Control.WidthProperty);
        iconSurface.ClearValue(Control.HeightProperty);
        host.UpdateLayout();
        actions.ClearDesktopSelection();
        Move(Key.Space, PhysicalKey.Space);
        Check(vm.DesktopEntries[0].IsSelected && openedDesktopIds.Count == 1, "Space selects without launching.");
        Move(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Alt);
        Check(propertiesRequests.SequenceEqual(["app"]) && openedDesktopIds.Count == 1,
            "Alt+Enter requests application details without launching the application.");
        ClickIcon(0, RawInputModifiers.None);
        ClickIcon(0, RawInputModifiers.None);
        Check(openedDesktopIds.SequenceEqual(["app", "app"]), "An unmodified double-click still opens the shortcut once.");
        propertiesRequests.Clear();
        ClickIcon(0, RawInputModifiers.Alt);
        ClickIcon(0, RawInputModifiers.Alt);
        Check(propertiesRequests.SequenceEqual(["app"]) && openedDesktopIds.Count == 2,
            "Alt+double-click requests details once without launching the shortcut.");
        propertiesRequests.Clear();
        actions.ClearDesktopSelection();
        var start = buttons[0].TranslatePoint(new Point(-5, -5), host)!.Value;
        var end = buttons[1].TranslatePoint(new Point(103, 105), host)!.Value;
        var singleEnd = buttons[0].TranslatePoint(new Point(40, 40), host)!.Value;
        host.MouseDown(start, MouseButton.Left); host.MouseMove(singleEnd); host.MouseUp(singleEnd, MouseButton.Left);
        Move(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Alt);
        Check(propertiesRequests.SequenceEqual(["app"]), "Alt+Enter opens details after a single-icon marquee.");
        propertiesRequests.Clear();
        host.MouseDown(start, MouseButton.Left); host.MouseMove(end); host.MouseUp(end, MouseButton.Left);
        Move(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Alt);
        Check(propertiesRequests.Count == 0, "A mixed marquee has no single properties target.");
        fileActions.Clear();
        Move(Key.C, PhysicalKey.C, RawInputModifiers.Control);
        Move(Key.X, PhysicalKey.X, RawInputModifiers.Control);
        Check(fileActions.Count == 0, "Mixed selection cannot send a partial clipboard request.");
        Move(Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        Check(buttons[0].ContextMenu!.IsOpen, "Shift+F10 opens the selected icons' menu from wallpaper focus.");
        buttons[0].ContextMenu!.Close();
        Dispatcher.UIThread.RunJobs();
        Check(vm.DesktopEntries.All(entry => entry.IsSelected), "marquee selects shortcuts and files.");
        Check(ReferenceEquals(buttons[0], Icons()[0]), "selection publication preserves icon controls.");
        var center = buttons[0].TranslatePoint(new Point(40, 40), host)!.Value;
        host.MouseDown(center, MouseButton.Left, RawInputModifiers.Control); host.MouseUp(center, MouseButton.Left, RawInputModifiers.Control);
        Check(!vm.DesktopEntries[0].IsSelected && vm.DesktopEntries[1].IsSelected, "Ctrl-click toggles without clearing another selection.");
        host.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null); host.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
        Check(vm.DesktopEntries.All(entry => entry.IsSelected), "Ctrl+A works from the desktop.");
        host.KeyPress(Key.Escape, RawInputModifiers.Control, PhysicalKey.Escape, null);
        host.KeyRelease(Key.Escape, RawInputModifiers.Control, PhysicalKey.Escape, null);
        Check(vm.DesktopEntries.All(entry => entry.IsSelected), "Ctrl+Escape preserves desktop selection.");
        host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Check(vm.DesktopEntries.All(entry => !entry.IsSelected), "Escape clears selection.");
        Check(vm.DesktopEntries[0].IsShortcut && !vm.DesktopEntries[1].IsShortcut, "shortcut badges exclude real files.");
        host.MouseDown(end, MouseButton.Left); host.MouseMove(start); host.MouseUp(start, MouseButton.Left);
        Check(vm.DesktopEntries.All(entry => entry.IsSelected), "reverse marquee selects the same mixed entries.");
        host.MouseDown(start, MouseButton.Left); host.MouseMove(end);
        host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        host.MouseUp(end, MouseButton.Left);
        Check(vm.DesktopEntries.All(entry => !entry.IsSelected), "Escape cancels an active marquee and releases its pointer capture.");
        var many = Enumerable.Range(0, 20).Select(index => new ShellDesktopEntry(index.ToString(), "Shortcut " + index, ShellDesktopEntryKind.Shortcut, "S")).ToArray();
        state.PublishDesktop(state.Desktop! with { DesktopEntries = many });
        host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var columns = Icons().Select(button => button.TranslatePoint(default, host)!.Value.X).Distinct().Count();
        Check(columns > 1, "desktop grid wraps into additional columns within the available height.");
        var before = Icons().Select(button => (button, point: button.TranslatePoint(default, host), button.Bounds)).ToArray();
        vm.SetDesktopSelection(many.Take(12).Select(entry => entry.Id));
        host.UpdateLayout();
        foreach (var entry in before)
            Check(entry.button.Bounds == entry.Bounds && entry.button.TranslatePoint(default, host) == entry.point, "multi-column shortcut positions do not change on selection.");
        var selectedEntry = vm.DesktopEntries.First(entry => entry.IsSelected);
        var batchMenu = (ContextMenu)typeof(DesktopShortcutsView).GetMethod("CreateContextMenu", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [vm, selectedEntry])!;
        Check(Equals(batchMenu.ItemsSource!.OfType<MenuItem>().Single().Header, vm.RemoveFromDesktop), "multi-shortcut menu offers removal from the desktop.");

        var beforePinned = actionCalls;
        foreach (var command in new[] { vm.OpenSettingsCommand, vm.OpenPersonalizationCommand, vm.RefreshDesktopCommand, vm.ShowDesktopCommand })
        {
            vm.ToggleStartCommand.Execute(null);
            host.UpdateLayout();
            using var frame = host.CaptureRenderedFrame();
            var tile = view.GetVisualDescendants().OfType<Button>().First(button => button.Classes.Contains("start-tile") && ReferenceEquals(button.Command, command));
            var point = tile.TranslatePoint(new Point(30, 30), host)!.Value;
            host.MouseDown(point, MouseButton.Left); host.MouseUp(point, MouseButton.Left);
            Check(!vm.IsStartOpen, "clicking a pinned action dismisses Start.");
        }
        Check(actionCalls == beforePinned + 4, "each pinned action reaches its host command exactly once.");
        var beforeQuick = actionCalls;
        foreach (var command in new[] { vm.OpenPersonalizationCommand, vm.OpenDisplaySettingsCommand, vm.OpenTimeLanguageCommand, vm.OpenSettingsCommand })
        {
            vm.ToggleQuickSettingsCommand.Execute(null);
            host.UpdateLayout();
            using var frame = host.CaptureRenderedFrame();
            var action = view.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, command));
            var point = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), host)!.Value;
            host.MouseDown(point, MouseButton.Left); host.MouseUp(point, MouseButton.Left);
            Check(!vm.IsQuickSettingsOpen, "clicking a quick setting dismisses its panel.");
        }
        Check(actionCalls == beforeQuick + 3 && timeLanguageRequests == 1 && overlayCalls == 1, "quick settings routes each action to its host once.");
        vm.ToggleStartCommand.Execute(null);
        vm.OpenDisplaySettingsCommand.Execute(null);
        Check(overlayCalls == 2 && !vm.IsStartOpen, "display settings dismisses Start before opening its dialog.");
        vm.ToggleStartCommand.Execute(null);
        vm.SearchQuery = "hidden";
        filtered = true;
        state.PublishDesktop(state.Desktop! with { });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var filterButton = view.FindControl<Button>("ConfigureLauncherFilter")!;
        Check(filterButton.IsEffectivelyVisible && !vm.IsSearchEmpty && vm.FilteredApplications.Count == 0,
            "Hidden matches offer settings without exposing launch targets.");
        search.Focus();
        search.SelectAll();
        Check(Avalonia.Automation.AutomationProperties.GetHelpText(filterButton) == vm.FilteredApps,
            "Filter settings expose the reason for hidden matches.");
        Move(Key.Up, PhysicalKey.ArrowUp);
        Check(filterButton.IsFocused && overlayCalls == 2, "Up reaches the only available filter action.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(search.IsFocused && overlayCalls == 2, "Down returns to search without changing filters.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(filterButton.IsFocused && overlayCalls == 2, "Down reaches filter settings without invoking them.");
        host.KeyTextInput("界");
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(search.IsFocused && search.Text == "hidden界" && vm.IsSearchEmpty && overlayCalls == 2,
            "Committed input from the filter action keeps the query even when the action disappears.");
        Move(Key.Back, PhysicalKey.Backspace);
        Check(search.Text == "hidden" && filterButton.IsEffectivelyVisible, "Correcting the query restores the filter action.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Move(Key.Up, PhysicalKey.ArrowUp);
        Check(search.IsFocused && search.Text == "hidden" && overlayCalls == 2, "Up keeps the filtered query intact.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        filtered = false;
        state.PublishDesktop(state.Desktop! with { });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(vm.IsSearchEmpty && !filterButton.IsEffectivelyVisible && search.IsFocused &&
            search.SelectedText == "hidden" && overlayCalls == 2,
            "Removing the last hidden match returns focus to the query without opening settings.");
        filtered = true;
        state.PublishDesktop(state.Desktop! with { });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Move(Key.Down, PhysicalKey.ArrowDown);
        Move(Key.Enter, PhysicalKey.Enter);
        Check(overlayCalls == 3 && !vm.IsStartOpen && displayTargets is [false, false, true], "Only filtered search targets the readiness toggle.");
        void VerifyDesktopCommands(bool workspace)
        {
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var backdrop = (Border)view.DesktopBackdropSurface;
            var menu = backdrop.ContextMenu!;
            menu.Open(backdrop);
            Dispatcher.UIThread.RunJobs();
            var visible = menu.Items.OfType<Control>().Where(item => item.IsVisible).ToArray();
            var commands = visible.OfType<MenuItem>().Select(item => item.Command).ToArray();
            Check(commands.Contains(vm.PasteDesktopCommand) == workspace &&
                commands.Contains(vm.CreateDesktopFolderCommand) == workspace &&
                commands.Contains(vm.OpenDesktopFolderCommand) == workspace &&
                commands.Contains(vm.OpenDisplaySettingsCommand) == workspace &&
                commands.Contains(vm.OpenFileExplorerCommand) && commands.Contains(vm.OpenTerminalCommand) &&
                visible.Zip(visible.Skip(1)).All(pair => pair.First is not Separator || pair.Second is not Separator),
                "Desktop commands follow workspace availability: " + workspace);
            menu.Close();
            view.FindControl<Grid>("DesktopArea")!.Focus();
            var creates = folderCreates;
            Move(Key.N, PhysicalKey.N, RawInputModifiers.Control);
            Move(Key.N, PhysicalKey.N, RawInputModifiers.Control | RawInputModifiers.Shift);
            Check(folderCreates == creates + (workspace ? 1 : 0), "New folder shortcut is restricted to workspace desktops.");
            var before = pasteCalls;
            host.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, null);
            host.KeyRelease(Key.V, RawInputModifiers.Control, PhysicalKey.V, null);
            Check(pasteCalls == before + (workspace ? 1 : 0), "Desktop paste shortcut follows workspace availability.");
        }
        VerifyDesktopCommands(true);
        var refreshBefore = desktopRefreshes;
        Move(Key.F5, PhysicalKey.F5, RawInputModifiers.Control);
        Move(Key.F5, PhysicalKey.F5);
        Check(desktopRefreshes == refreshBefore + 1, "Only plain F5 refreshes the wallpaper.");
        var previousEntries = state.Desktop!.DesktopEntries;
        var pasteFolder = new ShellDesktopEntry("destination", "Folder", ShellDesktopEntryKind.Folder, "F");
        state.PublishDesktop(state.Desktop! with { DesktopEntries = [entries[1], pasteFolder] });
        vm.SetDesktopSelection([pasteFolder.Id]);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var pasteIcons = Icons();
        void VerifyFolderHints(bool workspace, bool multiple)
        {
            pasteIcons[1].Focus();
            Move(Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
            var menu = pasteIcons[1].ContextMenu!;
            var options = menu.Items.OfType<MenuItem>().Where(item => item.IsVisible).ToArray();
            bool Has(string key) => options.Any(item => Equals(item.InputGesture, KeyGesture.Parse(key)));
            Check(menu.IsOpen && Has("Ctrl+C") && Has("Ctrl+X") && Has("Delete") &&
                Has("F2") == (workspace && !multiple) && Has("Alt+Enter") == !multiple &&
                Has("Ctrl+V") == (workspace && !multiple) &&
                options.Any(item => item.Command == vm.PasteDesktopEntryCommand) == (workspace && !multiple),
                $"Folder actions and gesture hints match workspace={workspace}, multiple={multiple}.");
            menu.Close();
            Dispatcher.UIThread.RunJobs();
        }
        VerifyFolderHints(true, false);
        pasteIcons[0].Focus();
        fileActions.Clear();
        Move(Key.A, PhysicalKey.A, RawInputModifiers.Control | RawInputModifiers.Shift);
        Move(Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
        Move(Key.X, PhysicalKey.X, RawInputModifiers.Control | RawInputModifiers.Alt);
        Move(Key.Delete, PhysicalKey.Delete, RawInputModifiers.Shift);
        Check(fileActions.Count == 0 && vm.DesktopEntries.Count(item => item.IsSelected) == 1,
            "Additional modifiers leave selection and clipboard unchanged.");
        Move(Key.C, PhysicalKey.C, RawInputModifiers.Control);
        Move(Key.X, PhysicalKey.X, RawInputModifiers.Meta);
        Move(Key.Delete, PhysicalKey.Delete);
        Check(fileActions.SequenceEqual([DesktopEntryAction.Copy, DesktopEntryAction.Cut, DesktopEntryAction.Delete]),
            "Only the exact copy, cut and delete shortcuts reach the host.");
        Move(Key.F2, PhysicalKey.F2, RawInputModifiers.Control);
        Move(Key.F2, PhysicalKey.F2);
        Check(renamed.SequenceEqual([pasteFolder.Id]), "Only plain F2 renames the single selected folder even when focus moved.");
        Move(Key.F5, PhysicalKey.F5);
        Check(desktopRefreshes == refreshBefore + 2 && pasteIcons[0].IsFocused &&
            vm.DesktopEntries.Single(entry => entry.IsSelected).Id == pasteFolder.Id,
            "F5 on an icon refreshes once without opening or changing selection.");
        var beforeOpen = openedDesktopIds.Count;
        Move(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Alt);
        Check(propertiesRequests.SequenceEqual([pasteFolder.Id]) && openedDesktopIds.Count == beforeOpen,
            "Alt+Enter requests properties for the selected folder without opening the focused file.");
        var beforePaste = pasteCalls;
        Move(Key.V, PhysicalKey.V, RawInputModifiers.Control);
        Check(folderPastes.SequenceEqual([pasteFolder.Id]) && pasteCalls == beforePaste,
            "Keyboard paste uses the selected folder even when another icon has focus.");
        pasteIcons[1].Focus();
        vm.SetDesktopSelection([entries[1].Id, pasteFolder.Id]);
        VerifyFolderHints(true, true);
        Move(Key.V, PhysicalKey.V, RawInputModifiers.Control);
        Move(Key.F2, PhysicalKey.F2);
        Move(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Alt);
        Check(propertiesRequests.Count == 1 && openedDesktopIds.Count == beforeOpen, "Alt+Enter ignores multi-selection without launching.");
        Check(renamed.Count == 1, "F2 does not rename one item out of a multi-selection.");
        Check(folderPastes.Count == 1 && pasteCalls == beforePaste + 1,
            "A multi-selection pastes to the desktop once.");
        vm.SetDesktopSelection([pasteFolder.Id]);
        state.PublishDesktop(state.Desktop! with { AreDesktopIconsVisible = false });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(vm.DesktopEntries.All(item => !item.IsSelected), "A hidden desktop ignores selected flags from a host snapshot.");
        view.FindControl<Grid>("DesktopArea")!.Focus();
        Move(Key.F2, PhysicalKey.F2);
        Move(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Alt);
        Move(Key.V, PhysicalKey.V, RawInputModifiers.Control);
        Check(renamed.Count == 1 && propertiesRequests.Count == 1 && folderPastes.Count == 1 && pasteCalls == beforePaste + 2,
            "A hidden folder cannot be renamed, inspected or used as a paste target.");
        actions.ClearDesktopSelection();
        state.PublishDesktop(state.Desktop! with { AreDesktopIconsVisible = true, IsWorkspaceDesktop = false });
        vm.SetDesktopSelection([pasteFolder.Id]);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        VerifyFolderHints(false, false);
        state.PublishDesktop(state.Desktop! with { DesktopEntries = previousEntries });
        state.PublishDesktop(state.Desktop! with { IsWorkspaceDesktop = false });
        VerifyDesktopCommands(false);
        vm.ToggleStartCommand.Execute(null);
        vm.SearchQuery = "hidden";
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(!filterButton.IsEffectivelyVisible && vm.IsSearchEmpty, "SSH search does not offer workspace settings.");
        vm.CloseFlyoutsCommand.Execute(null);
        quickButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(!timeLanguage.IsEffectivelyVisible && !view.FindControl<Button>("QuickDisplaySettings")!.IsEffectivelyVisible &&
            view.FindControl<Button>("QuickPersonalization")!.IsFocused,
            "Quick settings skips the unavailable display action.");
        Move(Key.End, PhysicalKey.End);
        Check(openSettings.IsFocused, "End reaches settings on SSH.");
        Move(Key.Home, PhysicalKey.Home);
        Move(Key.Up, PhysicalKey.ArrowUp);
        Check(personalization.IsFocused, "Home and Up skip workspace-only actions on SSH.");
        Move(Key.Escape, PhysicalKey.Escape);
        filtered = false;
        state.PublishDesktop(state.Desktop! with { IsWorkspaceDesktop = true });
        vm.ToggleStartCommand.Execute(null);
        vm.OpenApplicationCommand.Execute(new ShellApplicationEntry(new RelaxKonOS.Core.Applications.AppId("test.launch"), "Application", "A", null));
        vm.ToggleStartCommand.Execute(null);
        host.UpdateLayout();
        view.GetVisualDescendants().OfType<TextBox>().First(text => text.IsEffectivelyVisible).Focus();
        host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Check(!vm.IsStartOpen, "Escape dismisses Start.");
        host.Width = 400;
        var taskbarItems = Enumerable.Range(0, 18).Select(index => new ShellTaskbarEntry(
            new($"test.item{index}"), $"Item {index}", "I", null, true, 0, false, false)).ToArray();
        const string longDate = "Wednesday, September 30, 2026";
        state.PublishDesktop(state.Desktop! with { TaskbarEntries = taskbarItems, Clock = "11:59 PM", DateText = longDate, FullDateText = longDate, CompactDateText = "9/30" });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var strip = view.FindControl<ScrollViewer>("TaskbarApplicationScroller")!;
        var tray = view.FindControl<StackPanel>("SystemTray")!;
        var date = view.FindControl<TextBlock>("TrayDate")!;
        state.PublishDesktop(state.Desktop! with { DateText = "Sep 30" });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(date.Text == "Sep 30" && Equals(ToolTip.GetTip(date), longDate) &&
            Avalonia.Automation.AutomationProperties.GetHelpText(quickButton) == $"11:59 PM · {longDate}",
            "A fitting custom date retains the complete host date on hover and in accessible help.");
        state.PublishDesktop(state.Desktop! with { FullDateText = "30 September 2026" });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(Equals(ToolTip.GetTip(date), "30 September 2026") &&
            Avalonia.Automation.AutomationProperties.GetHelpText(quickButton) == "11:59 PM · 30 September 2026",
            "Changing only the full date updates both descriptions.");
        state.PublishDesktop(state.Desktop! with { FullDateText = longDate });
        state.PublishDesktop(state.Desktop! with { DateText = longDate });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var time = view.FindControl<TextBlock>("TrayTime")!;
        Check(time.Text == "11:59 PM" && date.Text == "9/30" && date.Bounds.Width <= 72 && date.TextLayout.TextLines.All(line => !line.HasCollapsed)
            && Equals(ToolTip.GetTip(date), longDate), "The compact tray uses host time and keeps the full custom date accessible.");
        var clockPoint = date.TranslatePoint(new Point(6, 6), host)!.Value;
        host.MouseDown(clockPoint, MouseButton.Left); host.MouseUp(clockPoint, MouseButton.Left);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var quickDate = view.FindControl<TextBlock>("QuickDate")!;
        var quickClock = view.FindControl<TextBlock>("QuickClock")!;
        Check(quickClock.IsEffectivelyVisible && quickClock.Text == time.Text &&
            quickClock.TextLayout.TextLines.All(line => !line.HasCollapsed), "Quick settings mirrors the host clock.");
        Check(vm.IsQuickSettingsOpen && quickDate.IsEffectivelyVisible && quickDate.Text == longDate &&
            quickDate.TextLayout.TextLines.All(line => !line.HasCollapsed),
            "Clicking the compact date exposes the full host date without a hover tooltip.");
        const string hostZone = "UTC+10:30 · Australia/Lord_Howe";
        var zone = view.FindControl<TextBlock>("QuickHostZone")!;
        state.PublishDesktop(state.Desktop! with { HostZoneText = hostZone });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var tallHeight = host.Height;
        host.Height = 240;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var titleInQuickSettings = view.FindControl<TextBlock>("QuickTitle")!;
        var compactDatePoint = quickDate.TranslatePoint(default, quickScroll)!.Value;
        var compactTimePoint = quickClock.TranslatePoint(default, quickScroll)!.Value;
        Check(!titleInQuickSettings.IsVisible && quickClock.IsEffectivelyVisible && quickClock.Text == "11:59 PM" &&
            compactDatePoint.X + quickDate.Bounds.Width <= compactTimePoint.X && compactTimePoint.Y >= 0 &&
            compactTimePoint.Y + quickClock.Bounds.Height <= quickScroll.Viewport.Height &&
            quickDate.TextLayout.TextLines.All(line => !line.HasCollapsed),
            "Short quick settings keep the complete date and clock side by side without clipping.");
        var compactActions = view.FindControl<Avalonia.Controls.Primitives.UniformGrid>("QuickCommands")!;
        Check(compactActions.Columns == 2 && quickScroll.Extent.Height <= quickScroll.Viewport.Height + 1 &&
            compactActions.Children.OfType<Button>().All(action =>
                action.Bounds.Height >= 40 && action.TranslatePoint(default, quickScroll) is { } point &&
                point.Y >= 0 && point.Y + action.Bounds.Height <= quickScroll.Viewport.Height + 1 &&
                action.GetVisualDescendants().OfType<TextBlock>().All(label =>
                    label.TextLayout.TextLines.All(line => !line.HasCollapsed))),
            $"All actions fit at 400 × 240 with a time zone ({quickScroll.Extent} in {quickScroll.Viewport}).");
        using (var compactFrame = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)host.Width, (int)host.Height)))
        {
            compactFrame.Render(host);
            compactFrame.Save(Path.Combine(previewDirectory, "windows11-quick-short.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        host.Width = 640;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Move(Key.Home, PhysicalKey.Home);
        var displayAction = view.FindControl<Button>("QuickDisplaySettings")!;
        Check(displayAction.IsFocused && quickScroll.Extent.Height <= quickScroll.Viewport.Height + 1 &&
            personalization.TranslatePoint(default, quickScroll)!.Value.X > displayAction.TranslatePoint(default, quickScroll)!.Value.X &&
            timeLanguage.TranslatePoint(default, quickScroll)!.Value.Y > displayAction.TranslatePoint(default, quickScroll)!.Value.Y,
            "A wide short desktop exposes the four quick actions without scrolling.");
        Move(Key.Right, PhysicalKey.ArrowRight);
        Check(personalization.IsFocused, "Right moves across the first quick row.");
        Move(Key.Down, PhysicalKey.ArrowDown);
        Check(openSettings.IsFocused, "Down preserves the quick action column.");
        Move(Key.Left, PhysicalKey.ArrowLeft);
        Check(timeLanguage.IsFocused, "Left moves across the second quick row.");
        Move(Key.Up, PhysicalKey.ArrowUp);
        Check(displayAction.IsFocused && vm.IsQuickSettingsOpen, "Up returns to display without invoking a command.");
        using (var wideFrame = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(640, 240)))
        {
            wideFrame.Render(host);
            wideFrame.Save(Path.Combine(previewDirectory, "windows11-quick-wide.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        var traySurface = view.FindControl<Border>("QuickPanel")!;
        Move(Key.End, PhysicalKey.End);
        foreach (var h in new[] { 260, 299, 300, 340, 359, 360, 400 })
        {
            host.Height = h;
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var expectedWidth = h <= 300 ? 500 : 500 - (h - 300) * 1.6;
            Check(Math.Abs(traySurface.Bounds.Width - expectedWidth) <= 1 &&
                Math.Abs(traySurface.Padding.Left - Math.Clamp((h - 180) / 10d, 8, 16)) < .01 &&
                compactActions.Columns == (h < 360 ? 2 : 1),
                $"Quick settings resizes continuously at {h} DIP ({traySurface.Bounds.Width}).");
            Check(openSettings.IsFocused && openSettings.TranslatePoint(default, quickScroll) is { } actionPoint &&
                actionPoint.Y >= -1 && actionPoint.Y + openSettings.Bounds.Height <= quickScroll.Viewport.Height + 1,
                $"The last quick action stays focused and visible at {h} DIP.");
        }
        Move(Key.Home, PhysicalKey.Home);
        host.Width = 400;
        host.Height = tallHeight;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(titleInQuickSettings.IsEffectivelyVisible && Grid.GetRow(quickDate) == 1 &&
            Grid.GetColumnSpan(quickDate) == 2 && vm.IsQuickSettingsOpen,
            "Expanding the open panel restores its title and full-width date.");
        Check(zone.IsEffectivelyVisible && zone.Text == hostZone &&
            Avalonia.Automation.AutomationProperties.GetHelpText(quickButton) == $"11:59 PM · {longDate} · {hostZone}" &&
            zone.TextLayout.TextLines.All(line => !line.HasCollapsed), "Quick settings shows the full remote time zone.");
        state.PublishDesktop(state.Desktop! with { HostZoneText = "" });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(!zone.IsVisible && string.IsNullOrEmpty(zone.Text), "An open tray clears the stale host time zone.");
        using (var clockFrame = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(400, (int)host.Height)))
        {
            clockFrame.Render(view);
            clockFrame.Save(Path.Combine(previewDirectory, "windows11-clock.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        state.PublishDesktop(state.Desktop! with { Clock = "12:00 AM", CompactDateText = "10/1", DateText = "Thursday, October 1, 2026", FullDateText = "Thursday, October 1, 2026" });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(date.Text == "10/1" && quickClock.Text == "12:00 AM" && quickDate.Text == "Thursday, October 1, 2026" &&
            Avalonia.Automation.AutomationProperties.GetHelpText(quickButton) == "12:00 AM · Thursday, October 1, 2026",
            "Midnight updates both clock surfaces and removes the old zone from accessible help.");
        Move(Key.Escape, PhysicalKey.Escape);
        Check(!vm.IsQuickSettingsOpen && quickButton.IsFocused, "Escape restores the shared clock and settings button.");
        var wheelPoint = strip.TranslatePoint(new Point(20, 20), host)!.Value;
        Check(strip.Bounds.Width >= 46 && strip.TranslatePoint(new Point(strip.Bounds.Width, 0), host)!.Value.X <=
            tray.TranslatePoint(default, host)!.Value.X, "The crowded taskbar reserves space for quick settings.");
        DesktopShellSwitchChecks.CheckFineWheel(host, strip, 46);
        host.MouseMove(wheelPoint);
        host.MouseWheel(wheelPoint, new Vector(0, -1), RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Check(strip.Offset.X > 0, "A vertical wheel scrolls horizontal taskbar groups.");
        var beforeTick = strip.Offset.X;
        state.PublishDesktop(state.Desktop! with { Clock = "—:—", DateText = "—", FullDateText = "—", CompactDateText = "—" });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(time.Text == "—:—" && date.Text == "—" && strip.Offset.X == beforeTick
            && strip.TranslatePoint(new Point(20, 20), host)!.Value == wheelPoint,
            "Unavailable server time clears both labels without resetting taskbar position.");
        host.MouseWheel(wheelPoint, new Vector(0, 1), RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Check(strip.Offset.X == 0, "Reverse scrolling returns to the first application.");
        var tasks = strip.GetVisualDescendants().OfType<Button>().Where(b => b.DataContext is ShellTaskbarEntry).ToArray();
        tasks[0].Focus();
        var activeEntries = taskbarItems.ToArray();
        activeEntries[^1] = activeEntries[^1] with { IsActive = true, WindowCount = 1 };
        PublishTasks(activeEntries);
        Check(tasks[0].IsFocused && strip.Offset.X == 0, "An activation does not interrupt keyboard browsing.");
        PublishTasks(taskbarItems);
        quickButton.Focus();
        PublishTasks(activeEntries);
        Check(quickButton.IsFocused && strip.Offset.X > 0 &&
            tasks[^1].TranslatePoint(default, strip)!.Value.X + tasks[^1].Bounds.Width <= strip.Viewport.Width + 1,
            "Activating an offscreen app reveals its group without moving tray focus.");
        strip.Offset = default;
        activeEntries[^1] = activeEntries[^1] with { DisplayName = "Updated title" };
        PublishTasks(activeEntries);
        Check(strip.Offset.X == 0 && quickButton.IsFocused, "A renamed active task respects manual scrolling.");
        host.Content = null;
        Dispatcher.UIThread.RunJobs();
        host.Content = view;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Check(strip.Offset.X > 0 && !strip.IsKeyboardFocusWithin, "Reattaching Start reveals the already active application.");
        PublishTasks(taskbarItems);
        tasks[0].Focus();
        host.KeyTextInput("Item");
        Move(Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
        Check(tasks[^1].IsFocused && strip.Offset.X > 0, "Shift+F3 reveals the last matching task.");
        Move(Key.F3, PhysicalKey.F3);
        Check(tasks[0].IsFocused, "F3 wraps to the first task.");
        Move(Key.Home, PhysicalKey.Home);
        Check(tasks[0].IsFocused, "Home stays on the first matching task.");
        Move(Key.Back, PhysicalKey.Backspace);
        Move(Key.F3, PhysicalKey.F3);
        Check(tasks[0].IsFocused, "Backspace cannot revive a task lookup after navigation.");
        host.KeyTextInput("iTeM 1");
        host.KeyTextInput("6");
        Move(Key.Back, PhysicalKey.Backspace);
        Check(tasks[16].IsFocused, "Shortening a task name keeps the current match.");
        host.KeyTextInput("7");
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(tasks[^1].IsFocused && strip.Offset.X > 0, $"Typing reveals an offscreen taskbar app across multiple inputs. Focus {Array.FindIndex(tasks, b => b.IsFocused)}, offset {strip.Offset.X}.");
        Check(ToolTip.GetIsOpen(tasks[^1]) && ToolTip.GetTip(tasks[^1])?.ToString()?.Contains("Item 17") == true,
            "Keyboard lookup displays the name of the offscreen application.");
        Move(Key.Home, PhysicalKey.Home);
        Check(!ToolTip.GetIsOpen(tasks[^1]) && ToolTip.GetIsOpen(tasks[0]), "The application label follows Home.");
        tasks[0].Focus();
        Move(Key.PageDown, PhysicalKey.PageDown);
        Check(tasks[1].IsFocused, "A two-button taskbar advances one application per page.");
        DesktopShellSwitchChecks.CheckHiddenTask(host, tasks[^1], strip);
        tasks[1].Focus();
        Move(Key.PageUp, PhysicalKey.PageUp);
        host.Width = 900;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Move(Key.PageDown, PhysicalKey.PageDown);
        var taskPageIndex = Array.FindIndex(tasks, task => task.IsFocused);
        Check(taskPageIndex > 1 && taskPageIndex < tasks.Length - 1,
            $"PageDown moves one viewport along a crowded taskbar (index {taskPageIndex}, width {strip.Viewport.Width}).");
        Move(Key.PageDown, PhysicalKey.PageDown);
        var focused = tasks.Single(task => task.IsFocused);
        var x = focused.TranslatePoint(default, strip)!.Value.X;
        Check(Array.IndexOf(tasks, focused) > taskPageIndex && x >= -1 && x + focused.Bounds.Width <= strip.Viewport.Width + 1,
            "Paging again reveals the focused taskbar button.");
        Move(Key.PageUp, PhysicalKey.PageUp);
        Check(tasks[taskPageIndex].IsFocused, "PageUp returns to the previous taskbar page.");
        Move(Key.End, PhysicalKey.End);
        Check(tasks[^1].IsFocused && strip.Offset.X > 0, "End reveals the last taskbar application.");
        var originalTask = tasks[^1];
        var additional = taskbarItems[0] with { Id = new RelaxKonOS.Core.Applications.AppId("test.added") };
        void PublishTasks(IReadOnlyList<ShellTaskbarEntry> entries)
        {
            state.PublishDesktop(state.Desktop! with { TaskbarEntries = entries });
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            tasks = strip.GetVisualDescendants().OfType<Button>().Where(b => b.DataContext is ShellTaskbarEntry).ToArray();
        }
        PublishTasks([additional, .. taskbarItems]);
        Check(originalTask.IsFocused && ReferenceEquals(tasks[^1], originalTask),
            "Starting another application retains the focused taskbar button.");
        Border TaskSymbol() => tasks[^1].GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("launcher-symbol"));
        Check(TaskSymbol().IsEffectivelyVisible && TaskSymbol().Bounds.Size == new Size(24, 24),
            "Taskbar symbols occupy the same slot as image artwork.");
        using var taskArtwork = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(24, 24));
        PublishTasks([.. taskbarItems[..^1], taskbarItems[^1] with { IconImage = taskArtwork }]);
        Check(tasks[^1].IsFocused && !TaskSymbol().IsEffectivelyVisible &&
            tasks[^1].GetVisualDescendants().OfType<Avalonia.Controls.Image>().Any(i => i.IsEffectivelyVisible && i.Source == taskArtwork),
            "An image replaces the symbol without stealing taskbar focus.");
        var updatedTasks = taskbarItems.ToArray();
        updatedTasks[^1] = updatedTasks[^1] with { WindowCount = 2, IsActive = true, DisplayName = "Renamed group" };
        PublishTasks(updatedTasks);
        Check(TaskSymbol().IsEffectivelyVisible && tasks[^1].IsFocused && Equals(tasks[^1].CommandParameter, updatedTasks[^1]) &&
            Avalonia.Automation.AutomationProperties.GetName(tasks[^1]) == "Renamed group" &&
            Avalonia.Automation.AutomationProperties.GetHelpText(tasks[^1]) == "Active · Windows: 2 · Pinned" &&
            Equals(ToolTip.GetTip(tasks[^1]), "Renamed group\nActive · Windows: 2 · Pinned"),
            "The focused group keeps keyboard focus when its title and window count change.");
        PublishTasks([.. updatedTasks[..^1], updatedTasks[^1] with { NeedsAttention = true }]);
        var waitingMark = tasks[^1].GetVisualDescendants().OfType<Border>().Single(b => b.Name == "NeedsAttention");
        Check(waitingMark.IsEffectivelyVisible && waitingMark.Bounds.Width == 5 &&
            Avalonia.Automation.AutomationProperties.GetHelpText(tasks[^1]) == "Needs attention · Active · Windows: 2 · Pinned",
            "An active group also exposes a pending sibling without covering the active mark.");
        PublishTasks([.. updatedTasks[..^1], updatedTasks[^1] with { NeedsAttention = true, IsActive = false }]);
        Check(Avalonia.Automation.AutomationProperties.GetHelpText(tasks[^1]) == "Needs attention · Windows: 2 · Pinned",
            "Inactive dialogs replace the active status while keeping the window count and pin.");
        PublishTasks(updatedTasks);
        var cycleDesktop = view.FindControl<Grid>("DesktopArea")!;
        var cycleStart = view.FindControl<Button>("StartButton")!;
        var cycleTray = view.FindControl<Button>("QuickSettingsButton")!;
        cycleDesktop.Focus();
        Move(Key.F6, PhysicalKey.F6);
        Check(cycleStart.IsFocused, "F6 reaches Start directly from the desktop.");
        DesktopShellSwitchChecks.CheckBarFocus(cycleStart);
        DesktopShellSwitchChecks.CheckBarPointer(host, cycleStart);
        cycleStart.Focus(NavigationMethod.Directional);
        Move(Key.F6, PhysicalKey.F6);
        Check(tasks[^1].IsFocused && strip.Offset.X > 0, "F6 reveals the active application group.");
        DesktopShellSwitchChecks.CheckBarFocus(tasks[^1]);
        Move(Key.F6, PhysicalKey.F6);
        Check(cycleTray.IsFocused && !vm.IsQuickSettingsOpen, "F6 focuses the tray without opening it.");
        DesktopShellSwitchChecks.CheckBarFocus(cycleTray);
        Move(Key.F6, PhysicalKey.F6);
        Check(cycleDesktop.IsKeyboardFocusWithin, "F6 wraps back to the desktop.");
        Move(Key.F6, PhysicalKey.F6, RawInputModifiers.Shift);
        Check(cycleTray.IsFocused, "Shift+F6 wraps back to the tray.");
        Move(Key.F6, PhysicalKey.F6, RawInputModifiers.Shift);
        Check(tasks[^1].IsFocused, "Shift+F6 returns to the active task.");
        PublishTasks(taskbarItems[..^1]);
        Check(tasks[^1].IsFocused, "Removing the focused last task moves focus to its previous neighbor.");
        PublishTasks(taskbarItems);
        Check(tasks[^2].IsFocused, "Restoring an application does not steal taskbar focus.");
        PublishTasks([]);
        Check(view.FindControl<Button>("StartButton")!.IsFocused, "An empty taskbar returns focus to Start.");
        Move(Key.F6, PhysicalKey.F6);
        Check(cycleTray.IsFocused, "F6 skips an empty application strip.");
        Move(Key.F6, PhysicalKey.F6, RawInputModifiers.Shift);
        Check(cycleStart.IsFocused, "Shift+F6 skips an empty application strip.");
        PublishTasks(taskbarItems);
        Check(view.FindControl<Button>("StartButton")!.IsFocused, "Taskbar publication does not steal focus from Start.");
        tasks[0].Focus();
        Move(Key.End, PhysicalKey.End);
        host.Width = 320;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var lastX = tasks[^1].TranslatePoint(default, strip)!.Value.X;
        Check(tasks[^1].IsFocused && lastX >= -1 && lastX + tasks[^1].Bounds.Width <= strip.Viewport.Width + 1,
            "Narrowing the taskbar keeps the focused application visible.");
        Move(Key.Right, PhysicalKey.ArrowRight);
        Check(view.FindControl<Button>("QuickSettingsButton")!.IsFocused, "Right reaches quick settings at 320 DIP.");
        Move(Key.F6, PhysicalKey.F6, RawInputModifiers.Shift);
        var narrowTask = tasks.Single(task => task.IsFocused);
        var narrowX = narrowTask.TranslatePoint(default, strip)!.Value.X;
        Check(narrowX >= -1 && narrowX + narrowTask.Bounds.Width <= strip.Viewport.Width + 1,
            "Shift+F6 reveals the application group at 320 DIP.");
        Move(Key.F6, PhysicalKey.F6);
        Move(Key.Left, PhysicalKey.ArrowLeft);
        Check(tasks[^1].IsFocused, "Left returns from quick settings to the last application.");
        Move(Key.Home, PhysicalKey.Home);
        var shortcuts = view.FindControl<StackPanel>("TaskbarActions")!.Children.OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled).ToArray();
        Check(shortcuts.Length > 0, "Compact taskbar keeps the launcher.");
        foreach (var shortcut in shortcuts.Reverse())
        {
            Move(Key.Left, PhysicalKey.ArrowLeft);
            Check(shortcut.IsFocused, "Left visits each visible taskbar action.");
        }
        foreach (var shortcut in shortcuts.Skip(1).Append(tasks[0]))
        {
            Move(Key.Right, PhysicalKey.ArrowRight);
            Check(shortcut.IsFocused, "Right returns through visible actions to the first application.");
        }
        var searchAction = view.FindControl<Button>("SearchButton")!;
        searchAction.IsVisible = false;
        try
        {
            Move(Key.Left, PhysicalKey.ArrowLeft);
            Move(Key.Left, PhysicalKey.ArrowLeft);
            Check(view.FindControl<Button>("StartButton")!.IsFocused, "Left skips a hidden Search action.");
            Move(Key.Right, PhysicalKey.ArrowRight);
            Move(Key.Right, PhysicalKey.ArrowRight);
            Check(tasks[0].IsFocused, "Right skips a hidden Search action.");
        }
        finally { searchAction.ClearValue(Visual.IsVisibleProperty); }
        Move(Key.End, PhysicalKey.End);
        strip.Offset = default;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(strip.Offset.X == 0, "Manual scrolling can move away from keyboard focus.");
        host.Width = 400;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Move(Key.Left, PhysicalKey.ArrowLeft);
        Check(tasks[^2].IsFocused, "Left moves focus to the previous application.");
        Move(Key.Home, PhysicalKey.Home);
        Check(tasks[0].IsFocused && strip.Offset.X == 0, "Home reveals the first application.");
        var showDesktop = view.FindControl<Button>("TrayShowDesktop")!;
        var beforeDesktop = actionCalls;
        double? previousStripWidth = null;
        double? previousTaskViewX = null;
        foreach (var width in new[] { 320, 353, 354, 360, 399, 400, 440, 448, 459, 460, 480, 499, 500, 501, 520, 560, 1000 })
        {
            host.Width = width;
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var actionsInOrder = new[] { "StartButton", "SearchButton", "TaskViewButton", "QuickSettingsButton", "TrayShowDesktop" }
                .Select(name => view.FindControl<Button>(name)!).ToArray();
            Check(actionsInOrder.All(button => button.IsEffectivelyVisible && button.Bounds.Width >= 36 &&
                    button.TranslatePoint(default, host)!.Value.X >= 0 &&
                    button.TranslatePoint(new Point(button.Bounds.Width, 0), host)!.Value.X <= width)
                && strip.Bounds.Width >= (width >= 400 ? 92 : 46) && strip.TranslatePoint(new Point(strip.Bounds.Width, 0), host)!.Value.X <=
                    tray.TranslatePoint(default, host)!.Value.X, $"Taskbar actions and the reserved application slots fit at {width}.");
            if (width is >= 440 and <= 520)
            {
                var taskViewX = actionsInOrder[2].TranslatePoint(default, host)!.Value.X;
                Check(previousStripWidth is null || strip.Bounds.Width >= previousStripWidth - 2,
                    $"Growing the tray at {width} preserves app slots ({previousStripWidth} to {strip.Bounds.Width}).");
                if (width is 500 or 501)
                    Check(Math.Abs(taskViewX - previousTaskViewX!.Value) <= 2,
                        $"Task View stays under the pointer across the 500 DIP boundary ({previousTaskViewX} to {taskViewX}).");
                previousStripWidth = strip.Bounds.Width;
                previousTaskViewX = taskViewX;
            }
            var nextPage = view.FindControl<Button>("NextTaskbarPage")!;
            Check(nextPage.IsEffectivelyVisible
                && !nextPage.Focusable && Equals(ToolTip.GetTip(nextPage), vm.NextApps),
                $"Taskbar paging respects the reserved slots at {width} (strip {strip.Bounds.Width}, next {nextPage.IsEffectivelyVisible}).");
            Check(view.FindControl<Grid>("QuickIconSlot")!.IsEffectivelyVisible == (width >= 354),
                $"Compact quick settings preserve the clock target at {width}.");
            if (width == 560)
            {
                strip.Offset = new Vector(17, 0);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                DesktopShellSwitchChecks.CheckTaskbarHits(host, strip);
                strip.Offset = default;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            }
            if (width != 320) continue;
            var previousPage = view.FindControl<Button>("PreviousTaskbarPage")!;
            void PageByMouse(Button arrow, Button expected)
            {
                var point = arrow.TranslatePoint(new Point(arrow.Bounds.Width / 2, arrow.Bounds.Height / 2), host)!.Value;
                host.MouseDown(point, MouseButton.Left);
                host.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                var left = expected.TranslatePoint(default, strip)!.Value.X;
                Check(left >= -1 && left + expected.Bounds.Width <= strip.Viewport.Width + 1 &&
                    actionCalls == beforeDesktop, "Compact paging reveals a complete app without activation.");
            }
            var wheelTarget = strip.TranslatePoint(new Point(strip.Bounds.Width / 2, strip.Bounds.Height / 2), host)!.Value;
            void WheelToTask(int direction, Button expected)
            {
                host.MouseWheel(wheelTarget, new Vector(0, direction), RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                var left = expected.TranslatePoint(default, strip)!.Value.X;
                Check(left >= -0.5 && left + expected.Bounds.Width <= strip.Viewport.Width + 0.5 &&
                    actionCalls == beforeDesktop, $"Wheel reveals the full compact task at offset {strip.Offset.X} without activation.");
            }
            foreach (var task in tasks.Skip(1)) WheelToTask(-1, task);
            Check(!nextPage.IsEnabled, "Wheel reaches the last compact task.");
            foreach (var task in tasks.Reverse().Skip(1)) WheelToTask(1, task);
            Check(!previousPage.IsEnabled, "Wheel returns to the first compact task.");
            foreach (var task in tasks.Skip(1)) PageByMouse(nextPage, task);
            Check(!nextPage.IsEnabled && previousPage.IsEnabled, "Compact paging stops at the last app.");
            foreach (var task in tasks.Reverse().Skip(1)) PageByMouse(previousPage, task);
            Check(!previousPage.IsEnabled && nextPage.IsEnabled, "Compact paging returns to the first app.");
            Check(Avalonia.Automation.AutomationProperties.GetName(showDesktop) == vm.ShowDesktop &&
                Equals(ToolTip.GetTip(showDesktop), vm.ShowDesktop), "Show desktop has an accessible label and tooltip.");
            using var trayFrame = host.CaptureRenderedFrame();
            trayFrame!.Save(Path.Combine(previewDirectory, "windows11-compact-taskbar.png"),
                new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            var compactClock = time.TranslatePoint(new Point(4, 4), host)!.Value;
            host.MouseDown(compactClock, MouseButton.Left); host.MouseUp(compactClock, MouseButton.Left);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(vm.IsQuickSettingsOpen && quickDate.IsEffectivelyVisible,
                "The clock still opens quick settings without the decorative glyph.");
            Move(Key.Escape, PhysicalKey.Escape);
            PublishTasks([taskbarItems[0]]);
            Check(!nextPage.IsVisible && !previousPage.IsVisible && view.FindControl<Grid>("QuickIconSlot")!.IsVisible &&
                strip.Viewport.Width >= 46, "A single compact app restores the quick settings glyph and needs no arrows.");
            PublishTasks(taskbarItems);
            Check(nextPage.IsEffectivelyVisible && !view.FindControl<Grid>("QuickIconSlot")!.IsVisible,
                "Restoring crowded applications reclaims the compact glyph space.");
            var trayCenter = showDesktop.TranslatePoint(new Point(showDesktop.Bounds.Width / 2, showDesktop.Bounds.Height / 2), host)!.Value;
            host.MouseDown(trayCenter, MouseButton.Left); host.MouseUp(trayCenter, MouseButton.Left);
            Check(actionCalls == beforeDesktop + 1, "Clicking the tray shows the desktop once.");
            showDesktop.Focus();
            Move(Key.Enter, PhysicalKey.Enter);
            Check(actionCalls == beforeDesktop + 2, "Enter on the tray shows the desktop once.");
        }
        var taskbarId = new RelaxKonOS.Core.Applications.AppId("test.pinned");
        state.PublishDesktop(state.Desktop! with { TaskbarEntries = [new ShellTaskbarEntry(taskbarId, "Pinned application", "P", null, true, 0, false, false)] });
        host.UpdateLayout();
        using var taskbarFrame = host.CaptureRenderedFrame();
        var taskbarButton = view.GetVisualDescendants().OfType<Button>().Single(button => button.DataContext is ShellTaskbarEntry);
        Check(taskbarButton.IsEffectivelyVisible, "a pinned closed application is rendered in the taskbar.");
        var forwarded = 0;
        var activated = 0;
        var documents = new ShellTaskbarWindow[] { new(new(10), "First", true, false, false), new(new(20), "Second", false, false, false) };
        var closedId = 0;
        var beforeTaskbarHandler = ((DesktopClipboardProxy)(object)actions).Handler;
        ((DesktopClipboardProxy)(object)actions).Handler = (method, values) =>
        {
            if (method.Name == nameof(IShellActions.GetTaskbarWindows))
                return documents;
            if (method.Name == nameof(IShellActions.CloseWindow))
            {
                closedId = ((RelaxKonOS.Core.Windows.WindowId)values![0]!).Value;
                return null;
            }
            if (method.Name == nameof(IShellActions.ActivateWindow))
            {
                activated = ((RelaxKonOS.Core.Windows.WindowId)values![0]!).Value;
                return null;
            }
            if (method.Name == nameof(IShellActions.ToggleWindowGroup)) { forwarded++; return null; }
            if (method.Name == nameof(IShellActions.SetTaskbarPinnedAsync))
            {
                state.PublishDesktop(state.Desktop! with { TaskbarEntries = [] });
                return Task.CompletedTask;
            }
            return beforeTaskbarHandler(method, values);
        };
        var taskbarPoint = taskbarButton.TranslatePoint(new Point(20, 20), host)!.Value;
        host.MouseDown(taskbarPoint, MouseButton.Left); host.MouseUp(taskbarPoint, MouseButton.Left);
        Check(forwarded == 1, "clicking a pinned application forwards activation to the host.");
        vm.ToggleTaskbarPinCommand.Execute(vm.TaskbarEntries.Single());
        Check(vm.TaskbarEntries.Count == 0, "unpinning a closed application removes the external taskbar entry.");
        state.PublishDesktop(state.Desktop! with { TaskbarEntries = [new ShellTaskbarEntry(taskbarId, "Documents", "D", null, true, 1, false, true)] });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var attention = view.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "NeedsAttention");
        Check(attention.IsEffectivelyVisible && attention.Bounds.Width == 11 && attention.Background != null,
            "A background dialog shows a distinct attention mark.");
        state.PublishDesktop(state.Desktop! with { TaskbarEntries = [new ShellTaskbarEntry(taskbarId, "Documents", "D", null, true, 2, true, false)] });
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var groupButton = view.GetVisualDescendants().OfType<Button>().Single(b => b.DataContext is ShellTaskbarEntry);
        Check(groupButton.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "MultipleWindowMark").IsEffectivelyVisible,
            "A second activity mark identifies grouped windows before opening the list.");
        using var groupFrame = host.CaptureRenderedFrame();
        var groupPoint = groupButton.TranslatePoint(new Point(20, 20), host)!.Value;
        host.MouseDown(groupPoint, MouseButton.Left); host.MouseUp(groupPoint, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Check(groupButton.ContextMenu!.IsOpen && forwarded == 1, "grouped taskbar click opens a window list without toggling the group.");
        groupButton.ContextMenu.Close();
        Dispatcher.UIThread.RunJobs();
        groupButton.Focus();
        Move(Key.Apps, PhysicalKey.ContextMenu);
        Check(groupButton.ContextMenu.IsOpen && forwarded == 1 && activated == 0 &&
            groupButton.ContextMenu.Items.OfType<MenuItem>().Any(item => item.IsFocused &&
                Equals(item.Tag, new RelaxKonOS.Core.Windows.WindowId(10))),
            "The menu key focuses the active task without activating it.");
        Move(Key.Escape, PhysicalKey.Escape);
        Check(groupButton.IsFocused && !groupButton.ContextMenu.IsOpen, "Escape restores the taskbar group.");
        Move(Key.Up, PhysicalKey.ArrowUp);
        Check(groupButton.ContextMenu.IsOpen && forwarded == 1 && activated == 0 &&
            groupButton.ContextMenu.Items.OfType<MenuItem>().Any(item => item.IsFocused &&
                Equals(item.Tag, new RelaxKonOS.Core.Windows.WindowId(10))),
            "Up reveals the active window without toggling or activating the group.");
        var secondWindow = groupButton.ContextMenu.Items.OfType<MenuItem>().Single(item =>
            Equals(item.Tag, new RelaxKonOS.Core.Windows.WindowId(20)));
        secondWindow.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(!groupButton.ContextMenu.IsOpen, "the list closes before returning focus to the window.");
        Check(activated == 20, "window selection activates the requested host window.");
        documents = [new(new(10), "First", false, true, false), new(new(20), "Renamed", true, false, false)];
        host.MouseDown(groupPoint, MouseButton.Left); host.MouseUp(groupPoint, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        var currentDocument = groupButton.ContextMenu.Items.OfType<MenuItem>().Single(item =>
            Equals(item.Tag, new RelaxKonOS.Core.Windows.WindowId(20)));
        Check(currentDocument.IsFocused && Avalonia.Automation.AutomationProperties.GetName(currentDocument) == "Renamed",
            "Reopening the list highlights the renamed current window.");
        var closeMenu = groupButton.ContextMenu.Items.OfType<MenuItem>().Single(item => item.Items.Count == 2);
        var minimized = groupButton.ContextMenu.Items.OfType<MenuItem>().Single(item =>
            Equals(item.Tag, new RelaxKonOS.Core.Windows.WindowId(10)));
        var closeMinimized = closeMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, minimized.Tag));
        Check(new[] { minimized, closeMinimized }.All(row => row.Icon is TextBlock &&
            Avalonia.Automation.AutomationProperties.GetHelpText(row) == vm.MinimizedLabel &&
            Equals(ToolTip.GetTip(row), $"First · {vm.MinimizedLabel}")),
            "Both window lists identify minimized documents without changing the active title.");
        var closeCurrent = closeMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, currentDocument.Tag));
        Check(new[] { currentDocument, closeCurrent }.All(row =>
            row.Icon is Avalonia.Controls.Shapes.Ellipse && Avalonia.Automation.AutomationProperties.GetHelpText(row) == vm.ActiveWindowLabel &&
            Equals(ToolTip.GetTip(row), $"Renamed · {vm.ActiveWindowLabel}")),
            "Both window lists distinguish the active window from keyboard focus.");
        closeMinimized.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(closedId == 10 && !groupButton.ContextMenu.IsOpen && activated == 20,
            "Closing a background window dismisses the menu and targets only that window.");
        host.MouseDown(groupPoint, MouseButton.Left); host.MouseUp(groupPoint, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        var stale = groupButton.ContextMenu.Items.OfType<MenuItem>().Single(item =>
            Equals(item.Tag, new RelaxKonOS.Core.Windows.WindowId(10)));
        documents = [documents[1]];
        stale.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(!groupButton.ContextMenu.IsOpen && activated == 20,
            "A stale menu item cannot activate a window removed while the list was open.");
        documents = [documents[0] with { IsActive = false, IsMinimized = true }];
        host.MouseDown(groupPoint, MouseButton.Right); host.MouseUp(groupPoint, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        var directClose = groupButton.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, vm.CloseWindowLabel));
        Check(groupButton.ContextMenu.IsOpen && directClose.Items.Count == 0 &&
            Equals(ToolTip.GetTip(directClose), $"{vm.CloseWindowLabel} Renamed · {vm.MinimizedLabel}") &&
            Avalonia.Automation.AutomationProperties.GetHelpText(directClose) == vm.MinimizedLabel,
            "Direct close identifies a single minimized document without a submenu.");
        void CheckWindowKeys(MenuItem row)
        {
            row.Focus();
            foreach (var (key, code) in new[] { (Key.Enter, PhysicalKey.Enter), (Key.Space, PhysicalKey.Space) })
            {
                host.KeyPress(key, RawInputModifiers.Control, code, null);
                host.KeyPress(key, RawInputModifiers.None, code, null);
                host.KeyRelease(key, RawInputModifiers.None, code, null);
                Dispatcher.UIThread.RunJobs();
                Check(row.IsFocused && groupButton.ContextMenu!.IsOpen && activated == 20 && closedId == 10,
                    $"Modified {key} and its repeat preserve the focused window menu action.");
            }
        }
        CheckWindowKeys(directClose);
        documents = [documents[0] with { HasOpenDialog = true }];
        directClose.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(closedId == 10 && !groupButton.ContextMenu.IsOpen, "A late dialog invalidates an already open close command.");
        host.MouseDown(groupPoint, MouseButton.Right); host.MouseUp(groupPoint, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        var protectedClose = groupButton.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, vm.CloseWindowLabel));
        Check(!protectedClose.IsEnabled && Avalonia.Automation.AutomationProperties.GetHelpText(protectedClose) == vm.TaskAttention,
            "A single dialog owner has a disabled close command with an explanation.");
        groupButton.ContextMenu.Close();
        documents = [documents[0], new(new(30), "Replacement", false, false, false)];
        groupButton.Focus();
        Move(Key.Up, PhysicalKey.ArrowUp);
        var blocked = groupButton.ContextMenu.Items.OfType<MenuItem>().Single(row => Equals(row.Tag, documents[0].Id));
        var closeOptions = groupButton.ContextMenu.Items.OfType<MenuItem>().Single(item => item.Items.Count == 2);
        Check(blocked.IsEnabled && blocked.Icon is TextBlock { Text: "!" } &&
            Avalonia.Automation.AutomationProperties.GetHelpText(blocked) == vm.TaskAttention &&
            closeOptions.Items.OfType<MenuItem>().Select(row => row.IsEnabled).SequenceEqual([false, true]),
            "A pending dialog can be resumed but only its sibling can be closed.");
        groupButton.ContextMenu.Close();
        documents = [documents[1], documents[0] with { IsMinimized = false }];
        groupButton.Focus();
        Move(Key.Up, PhysicalKey.ArrowUp);
        Check(groupButton.ContextMenu.Items.OfType<MenuItem>().Any(row => row.IsFocused && Equals(row.Tag, documents[1].Id))
            && activated == 20 && closedId == 10, "An inactive group initially focuses the dialog owner without invoking it.");
        groupButton.ContextMenu.Close();
        documents = [documents[0] with { IsActive = true }, documents[1]];
        groupButton.Focus();
        Move(Key.Up, PhysicalKey.ArrowUp);
        Check(groupButton.ContextMenu.Items.OfType<MenuItem>().Any(row => row.IsFocused && Equals(row.Tag, documents[0].Id))
            && activated == 20, "An active sibling keeps priority over a waiting window.");
        groupButton.ContextMenu.Close();
        documents = [documents[0] with { IsActive = false, HasOpenDialog = true }, documents[1] with { IsActive = true }];
        groupButton.Focus();
        Move(Key.Up, PhysicalKey.ArrowUp);
        var dialogRows = groupButton.ContextMenu.Items.OfType<MenuItem>().Where(row => row.Tag is RelaxKonOS.Core.Windows.WindowId).ToArray();
        Check(dialogRows.Length == 2 && dialogRows[1].IsFocused &&
            dialogRows[1].Icon is Avalonia.Controls.Shapes.Ellipse &&
            Avalonia.Automation.AutomationProperties.GetHelpText(dialogRows[1]) == vm.ActiveWindowLabel &&
            dialogRows[0].Icon is TextBlock { Text: "!" } &&
            Avalonia.Automation.AutomationProperties.GetHelpText(dialogRows[0]) == vm.TaskAttention &&
            !groupButton.ContextMenu.Items.OfType<MenuItem>().Single(row => Equals(row.Header, vm.CloseWindowLabel)).IsEnabled,
            "The active dialog owner is distinct from another waiting owner and neither permits closing.");
        groupButton.ContextMenu.Close();
        documents = [documents[1] with { HasOpenDialog = false, IsActive = false }];
        host.MouseDown(groupPoint, MouseButton.Right); host.MouseUp(groupPoint, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        directClose = groupButton.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, vm.CloseWindowLabel));
        Check(directClose.IsEnabled, "Resolving the dialog restores the close command.");
        documents = [new(new(30), "Replacement", false, false, false)];
        directClose.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(closedId == 10 && !groupButton.ContextMenu.IsOpen,
            "A replacement window cannot inherit an open close command.");
        documents = [new(new(10), "Hidden", false, true, false), documents[0]];
        groupButton.Focus();
        Move(Key.Up, PhysicalKey.ArrowUp);
        Check(groupButton.ContextMenu.Items.OfType<MenuItem>().Any(row => row.IsFocused && Equals(row.Tag, documents[1].Id))
            && activated == 20, "Background groups focus a visible document before a minimized one.");
        groupButton.ContextMenu.Close();
        Dispatcher.UIThread.RunJobs();
        documents = Enumerable.Range(1, 48).Select(index => new ShellTaskbarWindow(
            new(index), $"Document {index} " + new string('W', 100) + (index is 23 or 43 ? "报告" : index == 48 ? "终稿" : ""), index == 48, false, false)).ToArray();
        var sharedTail = "Archive/" + new string('W', 100);
        documents[4] = documents[4] with { Title = sharedTail + "/North👩‍💻" };
        documents[8] = documents[8] with { Title = sharedTail + "/South" };
        var sharedWindowsDirectory = @"C:\Design\" + new string('W', 100);
        documents[12] = documents[12] with { Title = sharedWindowsDirectory + @"\draft.txt" };
        documents[13] = documents[13] with { Title = sharedWindowsDirectory + @"\notes.txt" };
        documents[14] = documents[14] with { Title = @"D:\Backup\Draft.txt" };
        documents[15] = documents[15] with { Title = sharedWindowsDirectory + @"\North\report.txt" };
        documents[16] = documents[16] with { Title = sharedWindowsDirectory + @"\South\report.txt" };
        documents[17] = documents[17] with { Title = @"D:\Backup\REPORT.txt" };
        var sharedBuild = new string('W', 80) + @"\build\";
        documents[24] = documents[24] with { Title = sharedWindowsDirectory + @"\East\" + sharedBuild + "preview.png" };
        documents[25] = documents[25] with { Title = sharedWindowsDirectory + @"\West\" + sharedBuild + "preview.png" };
        var nested = new[] { @"East\Dev", @"East\Test", @"West\Dev", @"West\Test" };
        for (var i = 0; i < nested.Length; i++)
            documents[26 + i] = documents[26 + i] with { Title = sharedWindowsDirectory + "\\" + nested[i] + "\\" + sharedBuild + "app.log" };
        documents[18] = documents[18] with { Title = "Invoice" };
        documents[38] = documents[38] with { Title = "Invoice" };
        groupButton.Focus();
        Move(Key.Up, PhysicalKey.ArrowUp);
        var groupMenu = groupButton.ContextMenu;
        groupMenu.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var lastDocument = groupMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, documents[^1].Id));
        var windowScroll = lastDocument.GetVisualAncestors().OfType<ScrollViewer>().First();
        var windowViewport = lastDocument.GetVisualAncestors().OfType<Avalonia.Controls.Presenters.ScrollContentPresenter>().First();
        Check(lastDocument.IsFocused && windowScroll.Viewport.Height > 0 &&
            windowScroll.Viewport.Height < windowScroll.Extent.Height &&
            lastDocument.TranslatePoint(default, windowViewport) is { } activePoint && activePoint.Y >= -1 &&
            activePoint.Y + lastDocument.Bounds.Height <= windowScroll.Viewport.Height + 1,
            "The last active document is fully visible in a long window list.");
        Check(Avalonia.Automation.AutomationProperties.GetName(lastDocument) == documents[^1].Title &&
            Equals(ToolTip.GetTip(lastDocument), $"{documents[^1].Title} · {vm.ActiveWindowLabel}"),
            "Trimming keeps the full document title available to assistive technology and pointer users.");
        host.KeyTextInput("Invoice ＃２");
        Dispatcher.UIThread.RunJobs(); groupMenu.UpdateLayout();
        Check(groupMenu.Items.OfType<MenuItem>().Any(row => row.IsFocused && Equals(row.Tag, documents[38].Id))
            && activated == 20 && closedId == 10, "The numbered menu query focuses the second duplicate without activating it.");
        Move(Key.Back, PhysicalKey.Backspace);
        Move(Key.F3, PhysicalKey.F3);
        Check(groupMenu.Items.OfType<MenuItem>().Any(row => row.IsFocused && Equals(row.Tag, documents[18].Id)),
            "Removing the number allows F3 to cycle between duplicate menu rows.");
        Move(Key.End, PhysicalKey.End);
        host.KeyTextInput("Ａrchｉve");
        Dispatcher.UIThread.RunJobs(); groupMenu.UpdateLayout();
        var archive = groupMenu.Items.OfType<MenuItem>().Single(item => item.IsFocused);
        Check(!lastDocument.IsFocused && lastDocument.Icon is Avalonia.Controls.Shapes.Ellipse &&
            archive.Icon is null, "Moving focus preserves the active document marker.");
        Check(archive.Header is TextBlock { Text: { } archiveText } && archiveText.Contains("Archive") &&
            archiveText.Contains("North👩‍💻") && Equals(ToolTip.GetTip(archive), documents[4].Title),
            "A shared long directory must leave the matching query and unique filename visible.");
        Move(Key.F3, PhysicalKey.F3);
        Check(groupMenu.Items.OfType<MenuItem>().Single(item => item.IsFocused).Header is TextBlock { Text: { } south } &&
            south.Contains("South") && south.Contains("Archive"), "F3 reveals the other filename beyond a common path.");
        Move(Key.End, PhysicalKey.End);
        host.KeyTextInput("报");
        host.KeyTextInput("告");
        Dispatcher.UIThread.RunJobs(); groupMenu.UpdateLayout();
        var report = groupMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, documents[22].Id));
        Check(report.IsFocused && report.TranslatePoint(default, windowViewport) is { } reportPoint &&
            reportPoint.Y >= -1 && reportPoint.Y + report.Bounds.Height <= windowScroll.Viewport.Height + 1 &&
            activated == 20 && closedId == 10, "Typing finds a hidden title suffix and reveals it without switching windows.");
        Check(report.Header is TextBlock { Text: { } reportText } && reportText.StartsWith("Document 23") && reportText.EndsWith("…报告") &&
            Avalonia.Automation.AutomationProperties.GetName(report) == documents[22].Title,
            "The focused match exposes its truncated suffix without replacing the accessible title.");
        host.KeyTextInput("👩‍💻");
        Move(Key.Back, PhysicalKey.Backspace);
        Check(report.IsFocused && ((TextBlock)report.Header!).Text!.EndsWith("…报告") &&
            activated == 20 && closedId == 10, "Backspace corrects a whole grapheme and restores the matching menu excerpt.");
        CheckWindowKeys(report);
        Move(Key.Home, PhysicalKey.Home, RawInputModifiers.Control);
        Check(report.IsFocused, "Ctrl+Home preserves the current window match.");
        var otherReport = groupMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, documents[42].Id));
        Move(Key.F3, PhysicalKey.F3);
        Check(otherReport.IsFocused && otherReport.Header is TextBlock { Text: { } otherText } &&
            otherText.StartsWith("Document 43") && otherText.EndsWith("…报告") &&
            ((TextBlock)report.Header!).Text == documents[22].Title &&
            otherReport.TranslatePoint(default, windowViewport) is { } otherPoint && otherPoint.Y >= -1 &&
            otherPoint.Y + otherReport.Bounds.Height <= windowScroll.Viewport.Height + 1,
            "F3 reveals the next matching window and restores the previous full title.");
        Move(Key.F3, PhysicalKey.F3);
        Check(report.IsFocused, "F3 wraps to the first matching window.");
        foreach (var modifier in new[] { RawInputModifiers.Control, RawInputModifiers.Meta })
        {
            Move(Key.G, PhysicalKey.G, modifier);
            Check(otherReport.IsFocused && ((TextBlock)report.Header!).Text == documents[22].Title &&
                otherReport.TranslatePoint(default, windowViewport) is { } nextPoint && nextPoint.Y >= -1 &&
                nextPoint.Y + otherReport.Bounds.Height <= windowScroll.Viewport.Height + 1,
                $"{modifier}+G reveals the next grouped window and restores the previous title.");
            Move(Key.G, PhysicalKey.G, modifier | RawInputModifiers.Shift);
            Check(report.IsFocused && groupMenu.IsOpen && activated == 20 && closedId == 10 &&
                ((TextBlock)otherReport.Header!).Text == documents[42].Title &&
                report.TranslatePoint(default, windowViewport) is { } previousMatchPoint && previousMatchPoint.Y >= -1 &&
                previousMatchPoint.Y + report.Bounds.Height <= windowScroll.Viewport.Height + 1,
                $"{modifier}+Shift+G scrolls back without activating or closing a window.");
        }
        Move(Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
        Check(otherReport.IsFocused && activated == 20 && closedId == 10, "Shift+F3 wraps without activating or closing.");
        Move(Key.F3, PhysicalKey.F3);
        host.KeyTextInput("missing");
        Move(Key.Enter, PhysicalKey.Enter);
        Move(Key.Space, PhysicalKey.Space);
        Check(report.IsFocused && groupMenu.IsOpen && ((TextBlock)report.Header!).Text!.Contains(vm.NoMatchingWindows) &&
            activated == 20 && closedId == 10, "A failed menu search cannot activate the old window.");
        Move(Key.End, PhysicalKey.End);
        Check(((TextBlock)report.Header!).Text == documents[22].Title, "Leaving a match restores the original window title.");
        var documentRows = groupMenu.Items.OfType<MenuItem>().Where(item => item.Tag is RelaxKonOS.Core.Windows.WindowId).ToArray();
        void CheckPathContext(MenuItem[] rows)
        {
            for (var i = 0; i < nested.Length; i++)
            {
                var row = rows[26 + i];
                var label = (TextBlock)row.Header!;
                Check(label.Text == $@"…\{nested[i]}\…\app.log" && label.TextLayout.TextLines.All(line => !line.HasCollapsed) &&
                    Equals(ToolTip.GetTip(row), documents[26 + i].Title),
                    "Repeated build folders retain their project and configuration in the window menu.");
            }
            foreach (var (index, folder) in new[] { (24, "East"), (25, "West") })
            {
                var block = (TextBlock)rows[index].Header!;
                Check(block.Text!.Contains(folder) && block.Text.EndsWith("preview.png") &&
                    block.TextLayout.TextLines.All(line => !line.HasCollapsed) &&
                    Equals(ToolTip.GetTip(rows[index]), documents[index].Title) &&
                    Avalonia.Automation.AutomationProperties.GetName(rows[index])!.EndsWith(documents[index].Title),
                    "A shared root and build path leave the distinguishing folder and filename visible.");
            }
        }
        CheckPathContext(documentRows);
        host.KeyTextInput("终稿");
        Dispatcher.UIThread.RunJobs(); groupMenu.UpdateLayout();
        var lastTitle = (TextBlock)documentRows[^1].Header!;
        Check(documentRows[^1].IsFocused && lastTitle.Text != documents[^1].Title && lastTitle.Text!.Contains("终稿"),
            "A suffix match exposes the clipped end of the last title.");
        Move(Key.End, PhysicalKey.End);
        Check(documentRows[^1].IsFocused && lastTitle.Text == documents[^1].Title && activated == 20 && closedId == 10,
            "End clears the search excerpt even when focus stays on the final window.");
        Move(Key.PageUp, PhysicalKey.PageUp);
        var pageRow = Array.FindIndex(documentRows, item => item.IsFocused);
        Check(pageRow > 0 && pageRow < documentRows.Length - 2 &&
            documentRows[pageRow].TranslatePoint(default, windowViewport) is { } pagePoint &&
            pagePoint.Y >= -1 && pagePoint.Y + documentRows[pageRow].Bounds.Height <= windowScroll.Viewport.Height + 1,
            $"PageUp reveals a previous page of grouped windows (row {pageRow}).");
        Move(Key.Home, PhysicalKey.Home);
        Check(documentRows[0].IsFocused && documentRows[0].TranslatePoint(default, windowViewport) is { } firstPoint &&
            firstPoint.Y >= -1 && firstPoint.Y + documentRows[0].Bounds.Height <= windowScroll.Viewport.Height + 1,
            "Home reveals the first grouped window.");
        Move(Key.End, PhysicalKey.End);
        Check(lastDocument.IsFocused && lastDocument.TranslatePoint(default, windowViewport) is { } endPoint &&
            endPoint.Y >= -1 && endPoint.Y + lastDocument.Bounds.Height <= windowScroll.Viewport.Height + 1,
            "End reveals the last grouped window without entering pin or close.");
        Move(Key.PageUp, PhysicalKey.PageUp);
        Move(Key.PageDown, PhysicalKey.PageDown);
        Move(Key.PageDown, PhysicalKey.PageDown);
        Check(lastDocument.IsFocused && groupMenu.IsOpen && activated == 20 && closedId == 10,
            "Paging stops at the last document without entering pin or close actions.");
        Move(Key.Escape, PhysicalKey.Escape);
        Check(!groupMenu.IsOpen && groupButton.IsFocused && activated == 20 && closedId == 10,
            "Escape returns from a crowded window list to the taskbar without changing windows.");
        Move(Key.Up, PhysicalKey.ArrowUp);
        var closeGroup = groupMenu.Items.OfType<MenuItem>().Single(item => item.Items.Count == documents.Length);
        closeGroup.Focus();
        closeGroup.IsSubMenuOpen = true;
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        var closeRows = closeGroup.Items.OfType<MenuItem>().ToArray();
        CheckPathContext(closeRows);
        Check(((TextBlock)closeRows[12].Header!).TextTrimming == Avalonia.Media.TextTrimming.CharacterEllipsis &&
            ((TextBlock)closeRows[14].Header!).TextTrimming == Avalonia.Media.TextTrimming.CharacterEllipsis &&
            ((TextBlock)closeRows[17].Header!).TextTrimming == Avalonia.Media.TextTrimming.CharacterEllipsis,
            "Repeated filenames keep the drive and directory visible in the close menu.");
        foreach (var i in new[] { 4, 8, 13, 15, 16 })
        {
            var pathLabel = (TextBlock)closeRows[i].Header!;
            Check(pathLabel.TextTrimming == Avalonia.Media.TextTrimming.LeadingCharacterEllipsis &&
                pathLabel.TextLayout.TextLines.Any(line => line.HasCollapsed) &&
                Equals(ToolTip.GetTip(closeRows[i]), documents[i].Title) &&
                Avalonia.Automation.AutomationProperties.GetName(closeRows[i])?.EndsWith(documents[i].Title) == true,
                "Close menu keeps the filename end of a shared long path and exposes the full title.");
        }
        closeRows[0].Focus();
        host.KeyTextInput("报告");
        Move(Key.F3, PhysicalKey.F3);
        Move(Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
        Move(Key.Back, PhysicalKey.Backspace);
        Check(closeRows[0].IsFocused && closedId == 10, "Typing and F3 never retarget a close command.");
        Move(Key.G, PhysicalKey.G, RawInputModifiers.Control);
        Move(Key.G, PhysicalKey.G, RawInputModifiers.Meta | RawInputModifiers.Shift);
        Check(closeRows[0].IsFocused && closeGroup.IsSubMenuOpen && closedId == 10,
            "Find next and previous never retarget a close command.");
        CheckWindowKeys(closeRows[0]);
        Move(Key.End, PhysicalKey.End);
        Check(closeRows[^1].IsFocused && closeGroup.IsSubMenuOpen && closedId == 10,
            "End reaches the last close candidate without closing it.");
        Move(Key.Home, PhysicalKey.Home);
        Check(closeRows[0].IsFocused && closeGroup.IsSubMenuOpen && closedId == 10,
            "Home returns to the first close candidate without closing it.");
        Move(Key.PageDown, PhysicalKey.PageDown);
        Check(closeRows.Skip(2).Any(row => row.IsFocused) && closeGroup.IsSubMenuOpen && closedId == 10,
            "The close submenu pages through documents without invoking an action.");
        Move(Key.PageUp, PhysicalKey.PageUp);
        Move(Key.PageUp, PhysicalKey.PageUp);
        Check(closeRows[0].IsFocused && closedId == 10 && activated == 20,
            "Paging back in the close submenu stops at the first document.");
        Move(Key.Escape, PhysicalKey.Escape);
        Check(groupMenu.IsOpen && !closeGroup.IsSubMenuOpen && closeGroup.IsFocused && closedId == 10 && activated == 20,
            "Escape leaves only the close submenu and restores the parent action.");
        Move(Key.Escape, PhysicalKey.Escape);
        Check(!groupMenu.IsOpen && groupButton.IsFocused && closedId == 10 && activated == 20,
            "A second Escape returns to the taskbar without changing documents.");
        var manager = new RelaxKonOS.WindowManager.WindowManager();
        manager.Attach(view.WindowHostSurface);
        manager.AttachFullScreenHost(view.FullScreenHostSurface);
        manager.SetHostBounds(new RelaxKonOS.Core.Primitives.Rect(0, 0, 1000, 650));
        manager.SetFullScreenHostBounds(new RelaxKonOS.Core.Primitives.Rect(0, 0, 1000, 700));
        var owner = manager.Create(new RelaxKonOS.WindowManager.WindowCreateOptions(new RelaxKonOS.Core.Applications.AppId("test.external.owner"), "Owner", new TextBox { Text = "editable" }));
        host.UpdateLayout();
        var applicationField = (TextBox)owner.View.Content!;
        var appKey = false;
        applicationField.KeyDown += (_, e) => appKey |= e.Key == Key.F6;
        applicationField.Focus();
        Move(Key.F6, PhysicalKey.F6);
        Check(appKey && applicationField.IsFocused, "The application keeps its F6 shortcut.");
        applicationField.SelectAll();
        host.KeyTextInput(vm.DesktopEntries[0].DisplayName);
        Check(applicationField.IsFocused && applicationField.Text == vm.DesktopEntries[0].DisplayName,
            "Typing an icon name inside an application stays in the editor.");
        Check(quickButton.Focus(), "taskbar opener can receive keyboard focus.");
        var shellInput = new TextBox { Text = "shell dialog text", Margin = new Thickness(20) };
        RelaxKonOS.WindowManager.ModalDialog<bool>? shellModal = null;
        var shellResult = manager.ShowShellDialogAsync<bool>("Shell dialog", handle => { shellModal = handle; return shellInput; }, new RelaxKonOS.Core.Primitives.Size(400, 300));
        host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Check(shellInput.IsFocused, "shell dialog focuses its input before a pointer click.");
        ModalCancellationChecks.CheckTabCycle(host, shellModal!.Window!, shellInput);
        using var shellFrame = host.CaptureRenderedFrame();
        var shellPoint = shellInput.TranslatePoint(new Point(30, 15), host)!.Value;
        var shellHit = host.InputHitTest(shellPoint) as Visual;
        Check(shellHit is not null && (ReferenceEquals(shellHit, shellInput) || shellHit.GetVisualAncestors().Contains(shellInput)), "shell dialog is above the desktop blocker.");
        host.MouseDown(shellPoint, MouseButton.Left); host.MouseUp(shellPoint, MouseButton.Left);
        Check(shellInput.IsKeyboardFocusWithin, "shell dialog field keeps focus after a pointer click.");
        Move(Key.F6, PhysicalKey.F6, RawInputModifiers.Shift);
        Check(shellInput.IsKeyboardFocusWithin, "Shift+F6 cannot leave the shell dialog.");
        var nestedField = new TextBox();
        var nestedAction = new Button { Content = "Continue" };
        RelaxKonOS.WindowManager.ModalDialog<bool>? nestedSystem = null;
        manager.ShowSystemDialogAsync<bool>("Approval", handle =>
        {
            nestedSystem = handle;
            return new StackPanel { Children = { new Button { IsVisible = false }, nestedField, nestedAction } };
        }, new RelaxKonOS.Core.Primitives.Size(360, 240));
        host.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Check(nestedField.IsFocused && nestedSystem!.Window!.IsActive, "nested system dialog owns keyboard input.");
        Tab(false);
        Check(nestedAction.IsFocused, "Tab reaches the nested action.");
        ModalCancellationChecks.CheckTabCycle(host, nestedSystem!.Window!, nestedAction, nestedField);
        host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return shellInput.IsFocused; }, 2000);
        Check(shellInput.IsFocused && manager.IsSystemModalOpen && shellModal!.Window!.IsActive,
            "cancelling approval restores the underlying shell field and keeps its blocker.");
        shellModal!.Close(true);
        SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return shellResult.IsCompleted && !manager.IsSystemModalOpen; }, 2000);
        Check(!manager.IsSystemModalOpen && quickButton.IsFocused, "closed shell dialog restores the taskbar opener.");
        var ownerField = (TextBox)owner.View.Content!;
        Check(ownerField.Focus(), "application field can receive focus.");
        var input = new TextBox { Text = "dialog text", Margin = new Thickness(20) };
        RelaxKonOS.WindowManager.ModalDialog<bool>? modal = null;
        var result = manager.ShowSystemDialogAsync<bool>("System dialog", handle => { modal = handle; return input; }, new RelaxKonOS.Core.Primitives.Size(400, 300));
        host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Check(input.IsFocused, "system dialog focuses its field instead of title bar controls.");
        using var dialogFrame = host.CaptureRenderedFrame();
        var dialogPoint = input.TranslatePoint(new Point(30, 15), host)!.Value;
        var hit = host.InputHitTest(dialogPoint) as Visual;
        Check(hit is not null && (ReferenceEquals(hit, input) || hit.GetVisualAncestors().Contains(input)), "system dialog remains above its input blocker and receives pointer input.");
        host.MouseDown(dialogPoint, MouseButton.Left); host.MouseUp(dialogPoint, MouseButton.Left);
        Check(input.IsKeyboardFocusWithin, "system dialog text field can receive focus.");
        modal!.Close(true);
        SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return result.IsCompleted && !manager.IsSystemModalOpen; }, 2000);
        Check(ownerField.IsFocused && owner.IsActive, "system dialog returns to the application field.");
        // The desktop menu belongs to the wallpaper surface. Hanging it on the desktop area instead
        // made every right click inside a managed window answer with the wallpaper menu.
        var desktopBackdrop = (Border)view.DesktopBackdropSurface;
        Check(desktopBackdrop.ContextMenu is not null, "the wallpaper surface owns the desktop context menu.");
        Check(!view.WindowHostSurface.GetVisualAncestors().Contains(desktopBackdrop),
            "the desktop context menu surface sits outside the window host.");
        var desktopMenusOpened = 0;
        desktopBackdrop.ContextMenu!.Opening += (_, _) => desktopMenusOpened++;
        var probeContent = new TextBlock { Text = "content", Margin = new Thickness(24), Focusable = true };
        var menuProbe = manager.Create(new RelaxKonOS.WindowManager.WindowCreateOptions(
            new RelaxKonOS.Core.Applications.AppId("test.window.menu"), "Window menu", probeContent));
        host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var titleBar = menuProbe.View.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_TitleBar");
        var windowMenu = titleBar.ContextMenu;
        Check(windowMenu is not null, "the title bar offers the window menu.");
        void CheckKeyboardMenu(string action)
        {
            host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Check(probeContent.Focus(), "The document accepts focus before opening the window menu.");
            Move(Key.Space, PhysicalKey.Space, RawInputModifiers.Alt);
            var currentMenu = menuProbe.IsFullScreen
                ? (host.FocusManager?.GetFocusedElement() as MenuItem)?.FindAncestorOfType<ContextMenu>()
                : windowMenu;
            Check(currentMenu is { IsOpen: true } && currentMenu.Items.OfType<MenuItem>().Any(item =>
                    item.IsFocused && item.IsEffectivelyVisible && Equals(item.Header, action)),
                $"Alt+Space focuses {action} in {menuProbe.State}.");
            Move(Key.Escape, PhysicalKey.Escape);
            Check(!currentMenu!.IsOpen && probeContent.IsFocused, "Escape returns to the document after the window menu.");
        }
        var captions = RelaxKonOS.WindowManager.WindowCaptionLabels.Current;
        CheckKeyboardMenu(captions.Maximize);
        manager.ToggleMaximize(menuProbe);
        CheckKeyboardMenu(captions.Restore);
        manager.ToggleMaximize(menuProbe);
        manager.EnterFullScreen(menuProbe);
        CheckKeyboardMenu(captions.Restore);
        Move(Key.Space, PhysicalKey.Space, RawInputModifiers.Alt);
        Move(Key.Enter, PhysicalKey.Enter);
        Check(!menuProbe.IsFullScreen && !menuProbe.IsMaximized && menuProbe.IsActive,
            "Enter on Restore exits full screen and keeps the same window active.");
        CheckKeyboardMenu(captions.Maximize);
        var contentPoint = menuProbe.View.TranslatePoint(new Point(400, 300), host)!.Value;
        host.MouseDown(contentPoint, MouseButton.Right); host.MouseUp(contentPoint, MouseButton.Right);
        host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Check(desktopMenusOpened == 0, "right-clicking a managed window never opens the desktop menu.");
        Check(!windowMenu!.IsOpen, "the window menu belongs to the title bar, not to the window content.");
        // A shell that owns its menu on an ancestor of the window host still cannot answer a window
        // right click: the window ends the request before the shell sees it.
        var shellSawRequest = 0;
        ((Control)view.WindowHostSurface.GetVisualParent()!)
            .AddHandler(InputElement.ContextRequestedEvent, (_, _) => shellSawRequest++, RoutingStrategies.Bubble);
        host.MouseDown(contentPoint, MouseButton.Right); host.MouseUp(contentPoint, MouseButton.Right);
        host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Check(shellSawRequest == 0, "an unclaimed context request stops at the window instead of reaching the shell.");
        var titlePoint = menuProbe.View.TranslatePoint(new Point(200, 15), host)!.Value;
        host.MouseDown(titlePoint, MouseButton.Right); host.MouseUp(titlePoint, MouseButton.Right);
        host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Check(windowMenu.IsOpen, "right-clicking a title bar opens the window menu.");
        var windowActions = windowMenu.ItemsSource!.OfType<MenuItem>().ToArray();
        Check(windowActions.Length == 6 && ReferenceEquals(windowActions[^1].Command, menuProbe.CloseCommand) &&
              Equals(windowActions[3].Header, captions.SnapLeft) && Equals(windowActions[4].Header, captions.SnapRight) &&
              Equals(windowActions[0].Header, captions.Restore),
            "the window menu includes both snap commands in the host's language.");
        windowMenu.Close();
        // Alt+Space is the pointer-free route to the same menu. A keyboard open has no pointer to
        // anchor to, so the host places it under the caption instead.
        host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        manager.Focus(menuProbe);
        host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        host.KeyPress(Key.Space, RawInputModifiers.Alt, PhysicalKey.Space, null);
        host.KeyRelease(Key.Space, RawInputModifiers.Alt, PhysicalKey.Space, null);
        host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Check(windowMenu.IsOpen && windowMenu.Placement == PlacementMode.BottomEdgeAlignedLeft,
            "Alt+Space opens the window menu under the title bar.");
        windowMenu.Close();
        var originalBounds = menuProbe.Info.Bounds;
        void ChoosePlacement(string label)
        {
            manager.Focus(menuProbe);
            Move(Key.Space, PhysicalKey.Space, RawInputModifiers.Alt);
            var item = windowMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, label));
            Check(windowMenu.IsOpen && item.IsEffectivelyVisible && item.IsEnabled && item.Focus(),
                $"Window menu offers {label}.");
            Move(Key.Enter, PhysicalKey.Enter);
            Check(!windowMenu.IsOpen, $"{label} closes the menu.");
        }
        ChoosePlacement(captions.SnapLeft);
        Check(menuProbe.Info.Bounds == new RelaxKonOS.Core.Primitives.Rect(0, 0, 500, 650),
            "Snap left uses half the workspace.");
        ChoosePlacement(captions.SnapRight);
        manager.Minimize(menuProbe);
        manager.SetHostBounds(new RelaxKonOS.Core.Primitives.Rect(20, 30, 900, 600));
        manager.Restore(menuProbe);
        Check(menuProbe.Info.Bounds == new RelaxKonOS.Core.Primitives.Rect(470, 30, 450, 600),
            "Snap right follows workspace changes while minimized.");
        manager.SetHostBounds(new RelaxKonOS.Core.Primitives.Rect(0, 0, 1000, 650));
        ChoosePlacement(captions.Restore);
        Check(menuProbe.Info.Bounds == originalBounds, "Restore returns to the original unsnapped position.");
        ChoosePlacement(captions.SnapRight);
        manager.SetHostBounds(new RelaxKonOS.Core.Primitives.Rect(0, 0, 460, 600));
        Check(menuProbe.Info.Bounds.Width == originalBounds.Width && menuProbe.Info.Bounds.X <= 340,
            "A workspace too small for two panes releases the snap and keeps the title reachable.");
        Move(Key.Space, PhysicalKey.Space, RawInputModifiers.Alt);
        Check(windowMenu.IsOpen && windowMenu.Items.OfType<MenuItem>().Count(i =>
            (Equals(i.Header, captions.SnapLeft) || Equals(i.Header, captions.SnapRight)) && !i.IsEnabled) == 2,
            "A narrow workspace disables both halves.");
        Move(Key.Escape, PhysicalKey.Escape);
        manager.SetHostBounds(new RelaxKonOS.Core.Primitives.Rect(0, 0, 1000, 650));
        // An application's own menu inside the window keeps working: the boundary only stops
        // requests nobody claimed.
        var appContent = new Border { Background = Avalonia.Media.Brushes.DimGray, Margin = new Thickness(24) };
        var appProbe = manager.Create(new RelaxKonOS.WindowManager.WindowCreateOptions(
            new RelaxKonOS.Core.Applications.AppId("test.window.app.menu"), "Application menu", appContent));
        var appMenuOpened = 0;
        var appMenu = new ContextMenu { ItemsSource = new object[] { new MenuItem { Header = "Application action" } } };
        appMenu.Opening += (_, _) => appMenuOpened++;
        appContent.ContextMenu = appMenu;
        host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var appPoint = appContent.TranslatePoint(new Point(8, 8), host)!.Value;
        host.MouseDown(appPoint, MouseButton.Right); host.MouseUp(appPoint, MouseButton.Right);
        host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Check(appMenuOpened == 1 && desktopMenusOpened == 0,
            "an application menu inside a window still opens and stays inside the window.");
        appMenu.Close();
        manager.ForceClose(appProbe);
        manager.ForceClose(menuProbe);
        manager.ForceClose(owner);
        host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var wallpaperPoint = desktopBackdrop.TranslatePoint(new Point(600, 320), host)!.Value;
        host.MouseDown(wallpaperPoint, MouseButton.Right); host.MouseUp(wallpaperPoint, MouseButton.Right);
        host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Check(desktopMenusOpened == 1, "right-clicking empty wallpaper still opens the desktop menu.");
        desktopBackdrop.ContextMenu.Close();
        manager.Detach();
        host.Close();
        return Task.CompletedTask;
    }
}

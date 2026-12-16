using RelaxKonOS.Client.Localization;
using System.Reflection;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Protocol.Files;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.VirtualSystemDrive;
using RelaxKonOS.Client.ViewModels.Shell;
using RelaxKonOS.Client.Views.Shell;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.VirtualSystemDrive;
using RelaxKonOS.Runtime;
using RelaxKonOS.Shell;

internal static class DesktopActionsChecks
{
    private static void VerifyDisplayModal(ApplicationManager applications, Action<bool, string> check, bool shortList = false)
    {
        var canvas = new Canvas { Width = 800, Height = 600 };
        var host = new Window { Content = canvas, Width = 800, Height = 600 };
        var manager = new RelaxKonOS.WindowManager.WindowManager();
        manager.Attach(canvas);
        void Press(Key key, PhysicalKey physical)
        {
            host.KeyPress(key, RawInputModifiers.None, physical, null);
            host.KeyRelease(key, RawInputModifiers.None, physical, null);
            Dispatcher.UIThread.RunJobs();
        }
        try
        {
            host.Show();
            var filtered = manager.ShowShellDialogAsync<DesktopSetupResult>("Filter", dialog =>
                new DesktopDisplayDialogs(new ShellSettings(null!) { OnlyReadyApplications = true, ShowBuiltInApps = true, VisibleAppIds = ["actions.first"] }, applications,
                    _ => throw new InvalidOperationException(), dialog.Close, false, focusReadyApps: true),
                new RelaxKonOS.Core.Primitives.Size(320, 250));
            Dispatcher.UIThread.RunJobs();
            var target = canvas.GetVisualDescendants().OfType<DesktopDisplayDialogs>().Single();
            var ready = target.FindControl<CheckBox>("ReadyAppsToggle")!;
            var edit = target.FindControl<ScrollViewer>("Editor")!;
            check(ready.IsFocused && ready.IsChecked == true && (shortList || edit.Offset.Y > 0) &&
                ready.TranslatePoint(new Point(8, ready.Bounds.Height / 2), edit) is { } point &&
                new Rect(edit.Bounds.Size).Contains(point), "Filtered launch focuses the visible readiness toggle without changing it.");
            Press(Key.Escape, PhysicalKey.Escape);
            check(filtered.IsCompletedSuccessfully && filtered.Result == DesktopSetupResult.Cancelled, "Escape leaves the filter unchanged.");
            var result = manager.ShowShellDialogAsync<DesktopSetupResult>("Display", dialog =>
                new DesktopDisplayDialogs(new ShellSettings(null!) { ShowBuiltInApps = true }, applications,
                    _ => throw new InvalidOperationException(), dialog.Close, false),
                new RelaxKonOS.Core.Primitives.Size(560, 520));
            Dispatcher.UIThread.RunJobs();
            var view = canvas.GetVisualDescendants().OfType<DesktopDisplayDialogs>().Single();
            view.FindControl<RadioButton>("CustomAppsRadio")!.IsChecked = true;
            var search = view.FindControl<TextBox>("AppSearch")!;
            if (shortList)
            {
                Dispatcher.UIThread.RunJobs();
                var rows = view.FindControl<StackPanel>("AppList")!.Children.OfType<CheckBox>().ToArray();
                rows[0].Focus();
                Press(Key.End, PhysicalKey.End);
                check(!search.IsEffectivelyVisible && rows[^1].IsFocused, "Short lists support End without search.");
                Press(Key.Up, PhysicalKey.ArrowUp);
                Press(Key.Up, PhysicalKey.ArrowUp);
                check(rows[0].IsFocused, "Up stays on the first app without a search box.");
                Press(Key.Escape, PhysicalKey.Escape);
                check(result.IsCompletedSuccessfully, "Unfiltered short lists cancel immediately.");
                return;
            }
            search.Text = "actions.fi";
            Dispatcher.UIThread.RunJobs();
            search.Focus();
            var matches = view.FindControl<StackPanel>("AppList")!.Children.OfType<CheckBox>()
                .Where(row => row.IsVisible).ToArray();
            Press(Key.Enter, PhysicalKey.Enter);
            Press(Key.PageDown, PhysicalKey.PageDown);
            check(matches[1].IsFocused && !result.IsCompleted, "Page Down skips filtered shortcuts in the shell modal.");
            Press(Key.End, PhysicalKey.End);
            check(matches.Length == 2 && matches[1].IsFocused, "End reaches the last visible application.");
            Press(Key.Home, PhysicalKey.Home);
            check(matches[0].IsFocused, "Home reaches the first visible application.");
            Press(Key.Up, PhysicalKey.ArrowUp);
            check(search.IsFocused, "Up from the first match returns to search.");
            Press(Key.Down, PhysicalKey.ArrowDown);
            Press(Key.Down, PhysicalKey.ArrowDown);
            check(matches[1].IsFocused, "Down stays within the filtered applications.");
            Press(Key.Escape, PhysicalKey.Escape);
            check(!result.IsCompleted && search.IsFocused && string.IsNullOrEmpty(search.Text),
                "The shell keeps the modal open when Escape clears its filter.");
            Press(Key.Escape, PhysicalKey.Escape);
            check(result.IsCompletedSuccessfully && result.Result == DesktopSetupResult.Cancelled, "A second Escape cancels the shell modal.");
        }
        finally { host.Close(); }
    }

    private static void VerifyDisplayDialog(ApplicationManager applications, Action<bool, string> check)
    {
        var settings = new ShellSettings(null!) { ShowBuiltInApps = true, ShowServerDesktopFiles = true };
        var pending = new TaskCompletionSource<bool>();
        var calls = 0;
        var closed = new List<DesktopSetupResult>();
        var view = new DesktopDisplayDialogs(settings, applications, draft =>
        {
            calls++;
            if (draft.ShowServerDesktopFiles) throw new InvalidOperationException();
            return calls switch
            {
                1 => pending.Task,
                2 => Task.FromException<bool>(new IOException()),
                _ => Task.FromResult(true)
            };
        }, closed.Add, false);
        var window = new Window { Width = 320, Height = 410, Content = view };
        static void Click(Button button) => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var files = view.FindControl<CheckBox>("ShowFilesToggle")!;
            var save = view.FindControl<Button>("SaveButton")!;
            var cancel = view.FindControl<Button>("CancelOrSkipButton")!;
            var error = view.FindControl<TextBlock>("SaveError")!;
            var list = view.FindControl<ScrollViewer>("AppListViewer")!;
            check(!list.IsVisible, "All apps hides the redundant checklist.");
            view.FindControl<RadioButton>("CustomAppsRadio")!.IsChecked = true;
            check(list.IsVisible, "Selecting individual apps reveals the checklist.");
            var search = view.FindControl<TextBox>("AppSearch")!;
            var rows = view.FindControl<StackPanel>("AppList")!.Children.Cast<CheckBox>().ToArray();
            search.Text = " ACTIONS.FI ";
            Dispatcher.UIThread.RunJobs();
            check(search.IsEffectivelyVisible && rows.Count(row => row.IsVisible) == 2, "Search matches app IDs ignoring case and surrounding spaces.");
            foreach (var row in rows.Where(row => row.IsVisible)) row.IsChecked = false;
            var summary = view.FindControl<TextBlock>("SelectionSummary")!;
            check(summary.IsEffectivelyVisible && summary.Text!.Contains('3'),
                "The selection count includes checked apps outside the search results.");
            search.Text = "missing";
            Dispatcher.UIThread.RunJobs();
            check(view.FindControl<TextBlock>("EmptySearch")!.IsEffectivelyVisible, "Empty searches explain the missing results.");
            var clear = view.FindControl<Button>("ClearAppSearch")!;
            check(clear.IsEffectivelyVisible, "Empty results keep a clear action.");
            Click(clear);
            Dispatcher.UIThread.RunJobs();
            check(search.IsFocused && !clear.IsVisible, "Clearing returns focus to search.");
            void ImmediateKey(Key key)
            {
                search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
                search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key });
            }
            search.Text = "missing";
            ImmediateKey(Key.Enter);
            check(search.IsFocused && search.SelectedText == "missing" && calls == 0,
                "An immediate Enter selects an unmatched query without focusing stale rows or saving.");
            search.Text = "actions.second";
            ImmediateKey(Key.Down);
            check(rows.Single(row => row.IsVisible).IsFocused, "Immediate Down focuses only the new result.");
            search.Focus();
            search.Text = "actions.fi";
            ImmediateKey(Key.Up);
            check(rows.Last(row => row.IsVisible).IsFocused && rows.Count(row => row.IsChecked == true) == 3,
                "Immediate Up reaches the last match without changing checked apps.");
            search.Text = " ACTIONS.FI ";
            Dispatcher.UIThread.RunJobs();
            files.Focus();
            void Press(Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
            {
                window.KeyPress(key, mods, physical, null);
                window.KeyRelease(key, mods, physical, null);
                Dispatcher.UIThread.RunJobs();
            }
            Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            check(search.IsFocused && search.SelectedText == search.Text, "Find selects the current filter.");
            Press(Key.Down, PhysicalKey.ArrowDown);
            check(rows.First(row => row.IsVisible).IsFocused, "Down focuses the first match.");
            Press(Key.Escape, PhysicalKey.Escape);
            check(search.IsFocused && !clear.IsVisible && closed.Count == 0, "Escape clears before closing.");
            check(rows.All(row => row.IsVisible) && rows.Count(row => row.IsChecked == true) == 3, "Clearing search retains selections.");
            var choices = rows.Select(row => row.IsChecked).ToArray();
            Press(Key.Enter, PhysicalKey.Enter);
            check(rows[0].IsFocused && calls == 0, "Enter in desktop search focuses the first result without saving.");
            Press(Key.PageDown, PhysicalKey.PageDown);
            var page = Array.FindIndex(rows, row => row.IsFocused);
            check(page > 0 && rows[page].Bounds.Bottom - rows[0].Bounds.Top <= list.Viewport.Height,
                "Page Down advances focus by the visible checklist height.");
            Press(Key.PageUp, PhysicalKey.PageUp);
            check(rows[0].IsFocused, "Page Up returns to the first shortcut.");
            rows[1].MinHeight = list.Viewport.Height * 0.8;
            window.UpdateLayout();
            Press(Key.PageDown, PhysicalKey.PageDown);
            check(rows[1].IsFocused, "Paging never skips a tall shortcut.");
            rows[1].MinHeight = 0;
            window.UpdateLayout();
            Press(Key.End, PhysicalKey.End);
            Press(Key.PageDown, PhysicalKey.PageDown);
            var editor = view.FindControl<ScrollViewer>("Editor")!;
            var center = new Point(rows[^1].Bounds.Width / 2, rows[^1].Bounds.Height / 2);
            check(new Rect(list.Bounds.Size).Contains(rows[^1].TranslatePoint(center, list)!.Value) &&
                new Rect(editor.Bounds.Size).Contains(rows[^1].TranslatePoint(center, editor)!.Value),
                "The focused shortcut stays visible in the list and the outer editor.");
            check(rows[^1].IsFocused && choices.SequenceEqual(rows.Select(row => row.IsChecked)),
                "Paging at the end retains focus and does not toggle shortcuts.");
            Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            search.Text = "second";
            Dispatcher.UIThread.RunJobs();
            files.IsChecked = false;
            Click(save);
            Click(save);
            Click(cancel);
            check(view.IsSaving && !cancel.IsEnabled && !save.IsEnabled && calls == 1 && closed.Count == 0
                && settings.ShowServerDesktopFiles, "A pending display save locks actions and does not change live settings.");
            pending.SetException(new IOException());
            Dispatcher.UIThread.RunJobs();
            check(error.IsVisible && settings.ShowServerDesktopFiles && !view.IsSaving && files.IsChecked == false,
                "A delayed connection failure keeps the desktop unchanged and the draft editable.");
            Click(save);
            var mark = view.FindControl<PathIcon>("ErrorMark")!;
            check(save.IsFocused && mark.IsEffectivelyVisible && error.Foreground != null && Equals(error.Foreground, mark.Foreground)
                && Avalonia.Automation.AutomationProperties.GetLiveSetting(error) == Avalonia.Automation.AutomationLiveSetting.Assertive,
                "Failed saves show accessible feedback and restore keyboard focus for retry.");
            check(calls == 2 && error.IsVisible && closed.Count == 0 && settings.ShowServerDesktopFiles,
                "A failed display write stays open for retry.");
            Click(save);
            check(calls == 3 && closed.SequenceEqual([DesktopSetupResult.Saved]) && !settings.ShowServerDesktopFiles && settings.VisibleAppIds.Count == 3,
                "Only a successful retry applies the selected display settings.");
        }
        finally { window.Close(); }

        foreach (var firstRun in new[] { false, true })
        {
            var staleCalls = 0;
            DesktopSetupResult? saved = null;
            var stale = new DesktopDisplayDialogs(settings, applications, _ =>
            {
                staleCalls++;
                return Task.FromResult(false);
            }, result => saved = result, firstRun);
            var owner = new Window { Width = 320, Height = 280, Content = stale };
            try
            {
                owner.Show();
                Dispatcher.UIThread.RunJobs();
                var submit = stale.FindControl<Button>("SaveButton")!;
                var close = stale.FindControl<Button>("CancelOrSkipButton")!;
                stale.FindControl<CheckBox>("ShowFilesToggle")!.IsChecked = true;
                Click(submit);
                Dispatcher.UIThread.RunJobs();
                check(close.IsFocused && Equals(close.Content, LocalizedText.Get("common.close")) &&
                    !submit.IsVisible && !stale.FindControl<ScrollViewer>("Editor")!.IsEnabled &&
                    stale.FindControl<TextBlock>("SaveError")!.Text == LocalizedText.Get("shell.desktop_display.target_changed"),
                    "A changed desktop offers only Close, including during first-run setup.");
                Click(submit);
                Click(close);
                check(staleCalls == 1 && saved == DesktopSetupResult.Cancelled && !settings.ShowServerDesktopFiles,
                    "A stale save event cannot retry or publish the draft.");
            }
            finally { owner.Close(); }
        }

        var empty = new DesktopDisplayDialogs(settings, applications, draft =>
        {
            check(!draft.ShowBuiltInApps && draft.VisibleAppIds.Count == 0,
                "Saving an empty custom selection hides app shortcuts.");
            return Task.FromResult(true);
        }, _ => { }, false);
        var summaryText = empty.FindControl<TextBlock>("SelectionSummary")!;
        foreach (var box in empty.FindControl<StackPanel>("AppList")!.Children.Cast<CheckBox>())
            box.IsChecked = false;
        check(summaryText.IsVisible && summaryText.Text == LocalizedText.Get("shell.desktop_display.none_selected",
            "No apps selected. Saving will hide app shortcuts.") && settings.ShowBuiltInApps,
            "Clearing the last app explains the effect before saving.");
        var show = empty.FindControl<CheckBox>("ShowAppsToggle")!;
        show.IsChecked = false;
        var options = empty.FindControl<StackPanel>("ShortcutOptions")!;
        check(!summaryText.IsVisible && !options.IsVisible && empty.FindControl<CheckBox>("ReadyAppsToggle")!.IsVisible,
            "Turning off shortcuts collapses only the shortcut options.");
        show.IsChecked = true;
        check(options.IsVisible && summaryText.IsVisible &&
              empty.FindControl<StackPanel>("AppList")!.Children.Cast<CheckBox>().All(row => row.IsChecked == false),
            "Restoring shortcuts preserves the custom draft.");
        Click(empty.FindControl<Button>("SaveButton")!);
        check(!settings.ShowBuiltInApps, "The saved desktop matches the empty selection hint.");

        var first = new DesktopDisplayDialogs(settings, applications, _ => throw new InvalidOperationException(), closed.Add, true);
        first.FindControl<CheckBox>("ShowFilesToggle")!.IsChecked = true;
        Click(first.FindControl<Button>("CancelOrSkipButton")!);
        check(!settings.ShowServerDesktopFiles && closed.SequenceEqual([DesktopSetupResult.Saved, DesktopSetupResult.Skipped]), "Skipping setup discards changes.");
    }

    public static async Task RunAsync(ShellSettings settings, LocalizationService localization, IServiceProvider services)
    {
        void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS: Desktop actions: " + message); }
        var manager = new RelaxKonOS.WindowManager.WindowManager();
        manager.Attach(new Canvas { Width = 1000, Height = 700 });
        var applications = new ApplicationManager(manager, services);
        var firstApp = new ActionApplication("actions.first");
        var secondApp = new ActionApplication("actions.second");
        applications.Register(firstApp); applications.Register(secondApp);
        var catalog = new ApplicationManager(manager, services);
        foreach (var id in new[] { "first", "second", "third", "fourth", "fifth" })
            catalog.Register(new ActionApplication("actions." + id));
        VerifyDisplayDialog(catalog, Check);
        VerifyDisplayModal(catalog, Check);
        VerifyDisplayModal(applications, Check, shortList: true);
        var previewCatalog = new ApplicationManager(manager, services);
        foreach (var name in new[] { "Remote desktop and application connection manager", "Calendar", "Files", "Photos", "Terminal" })
            previewCatalog.Register(new ActionApplication("preview." + name.Split(' ')[0].ToLowerInvariant(), name,
                name == "Terminal" ? "SSH sessions" : null));
        var output = Directory.CreateDirectory(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "desktop-display"));
        var originalLanguage = localization.CurrentLanguage;
        var change = typeof(LocalizationService).GetMethod("SetLanguage", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                change.Invoke(localization, [language]);
                var display = new DesktopDisplayDialogs(new ShellSettings(null!) { ShowBuiltInApps = true },
                    previewCatalog, _ => Task.FromException<bool>(new IOException()), _ => { }, false);
                var preview = new Window { Width = 320, Height = 410, Content = display };
                try
                {
                    preview.Show();
                    display.FindControl<RadioButton>("CustomAppsRadio")!.IsChecked = true;
                    Dispatcher.UIThread.RunJobs();
                    var longRow = display.FindControl<StackPanel>("AppList")!.Children.Cast<CheckBox>()
                        .Single(row => Avalonia.Automation.AutomationProperties.GetName(row)?.StartsWith("Remote desktop") == true);
                    var filter = display.FindControl<TextBox>("AppSearch")!;
                    var rows = display.FindControl<StackPanel>("AppList")!.Children.Cast<CheckBox>().ToArray();
                    filter.Text = "ＳＳＨ　preview. term";
                    Dispatcher.UIThread.RunJobs();
                    var terminal = rows.Single(row => row.IsVisible);
                    var reason = ((StackPanel)terminal.Content!).Children.OfType<TextBlock>().Last();
                    Check(reason.IsEffectivelyVisible && reason.Text == "preview.terminal · SSH sessions" &&
                        Avalonia.Automation.AutomationProperties.GetHelpText(terminal) == reason.Text &&
                        filter.Text == "ＳＳＨ　preview. term", language + " explains mixed launcher matches without rewriting the query.");
                    using (var match = preview.CaptureRenderedFrame() ?? throw new Exception("Missing shortcut match preview."))
                        match.Save(Path.Combine(output.FullName, language + "-match.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                    filter.Text = "terminal";
                    Dispatcher.UIThread.RunJobs();
                    Check(!reason.IsVisible && string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetHelpText(terminal)),
                        language + " removes stale visual and spoken match details when the same title suffices.");
                    terminal.IsChecked = false;
                    filter.Text = "manager ＲＥＭＯＴＥ";
                    Dispatcher.UIThread.RunJobs();
                    Check(rows.Single(row => row.IsVisible) == longRow && !reason.IsVisible && terminal.IsChecked == false &&
                        ((StackPanel)longRow.Content!).Children.Count(child => child.IsVisible) == 1,
                        language + " reordered title terms keep the checklist concise and preserve hidden choices.");
                    var label = (TextBlock)((StackPanel)longRow.Content!).Children[0];
                    Check(label.Bounds.Height > 30 && label.Bounds.Width < display.FindControl<ScrollViewer>("AppListViewer")!.Bounds.Width && display.FindControl<Button>("SaveButton")!.Bounds.Height > 0,
                        language + " wraps long app names and keeps actions visible.");
                    using var frame = preview.CaptureRenderedFrame() ?? throw new Exception("Missing desktop display preview.");
                    frame.Save(Path.Combine(output.FullName, language + ".png"));
                    preview.Width = 280;
                    preview.Height = 260;
                    display.FontSize = 20;
                    var save = display.FindControl<Button>("SaveButton")!;
                    save.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    var editor = display.FindControl<ScrollViewer>("Editor")!;
                    var shortcutToggle = display.FindControl<CheckBox>("ShowShortcutsToggle")!;
                    Dispatcher.UIThread.RunJobs();
                    editor.ScrollToEnd();
                    Dispatcher.UIThread.RunJobs();
                    using var failure = preview.CaptureRenderedFrame() ?? throw new Exception("Missing display failure preview.");
                    failure.Save(Path.Combine(output.FullName, language + "-failure.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                    var error = display.FindControl<TextBlock>("SaveError")!;
                    Check(save.IsFocused && error.IsEffectivelyVisible && editor.Viewport.Height >= shortcutToggle.Bounds.Height &&
                        save.TranslatePoint(new Point(save.Bounds.Width, save.Bounds.Height), preview) is { X: <= 280, Y: <= 260 } &&
                        Avalonia.Automation.AutomationProperties.GetHelpText(shortcutToggle)?.Contains(".desktop") == true,
                        language + " keeps shortcut details, the error and retry available at 280 × 260.");

                    var setup = new DesktopDisplayDialogs(new ShellSettings(null!), previewCatalog,
                        _ => Task.FromResult(true), _ => { }, true) { FontSize = 20 };
                    preview.Content = setup;
                    Dispatcher.UIThread.RunJobs();
                    var skip = setup.FindControl<Button>("CancelOrSkipButton")!;
                    var start = setup.FindControl<Button>("SaveButton")!;
                    Check(skip.Bounds.Width > 0 && start.Bounds.Width > 0 &&
                        skip.TranslatePoint(default, preview) is { X: >= 0, Y: >= 0 } &&
                        start.TranslatePoint(new Point(start.Bounds.Width, start.Bounds.Height), preview) is { X: <= 280, Y: <= 260 } &&
                        setup.FindControl<ScrollViewer>("Editor")!.Viewport.Height > 0,
                        language + " keeps both first-run actions inside the compact desktop setup.");
                }
                finally { preview.Close(); }
            }
        }
        finally { change.Invoke(localization, [originalLanguage]); }
        await DesktopWelcomeChecks.RunAsync();
        var session = DispatchProxy.Create<IAuthSession, SettingsWindowSession>();
        var auth = (SettingsWindowSession)(object)session;
        auth.State = AuthSessionState.Authenticated;
        var prefs = new SettingsWindowPreferences();
        var displaySettings = new ShellSettings(null!) { PinnedAppIds = ["kept"], ShowBuiltInApps = true };
        var displaySsh = new SshDesktopSession(null!, displaySettings);
        var displayVm = new DesktopShellViewModel(manager, applications, displaySettings, localization, session,
            displaySsh, () => { }, null!, null!, null!, new DefaultAppRegistry(),
            prefs, null!, null!, null!, null!, null!, null!, null!, null);
        var saveDisplay = displayVm.CreateDisplaySave(() => Task.FromResult(true));
        var draft = new RelaxKonOS.Protocol.Desktop.DesktopDisplaySettingsDto { ShowBuiltInApps = false };
        var reject = displayVm.CreateDisplaySave(() => Task.FromResult(false));
        Check(!await reject(draft) && prefs.Submitted is null, "Unverified setup identity cannot issue a workspace write.");
        var saving = saveDisplay(draft);
        Check(prefs.Submitted?.DesktopDisplay is { ShowBuiltInApps: false, HasCompletedFirstTimeSetup: true } submitted
            && submitted.PinnedAppIds.SequenceEqual(["kept"]) && displaySettings.ShowBuiltInApps,
            "Staging the welcome draft preserves taskbar pins and does not publish changes early.");
        auth.SwitchWorkspace();
        prefs.Pending.SetResult(prefs.Submitted!);
        Check(!await saving && !await saveDisplay(draft), "A workspace switch rejects both late completion and stale retries.");
        prefs.Pending = new();
        var interrupted = displayVm.CreateDisplaySave(null)(draft);
        auth.SwitchWorkspace();
        prefs.Pending.SetException(new IOException());
        Check(!await interrupted, "A failed response after switching workspaces does not offer a stale retry.");
        var workspaceSave = displayVm.CreateDisplaySave(null);
        typeof(SshDesktopSession).GetProperty(nameof(SshDesktopSession.Endpoint))!.SetValue(displaySsh,
            ServerCenterSshEndpoint.Create("fixture.invalid", 22, "fixture"));
        var welcomeShown = false;
        displayVm.RequestFirstTimeDesktopSetupAsync = _ => { welcomeShown = true; return Task.FromResult(DesktopSetupResult.Cancelled); };
        await displayVm.TryTriggerFirstTimeSetupAsync();
        Check(!welcomeShown && !displaySettings.HasCompletedFirstTimeSetup && !await workspaceSave(draft),
            "An SSH desktop skips workspace setup and rejects a pending workspace draft.");
        var drive = new VirtualSystemDrive();
        typeof(VirtualSystemDrive).GetField("<Root>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(drive, Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "desktop-actions", Guid.NewGuid().ToString("N")));
        var shortcuts = new ShortcutStore(drive);
        var link = await shortcuts.CreateAsync(new RelaxKonOsShortcut(1, Guid.NewGuid().ToString(), "Link", RelaxKonOsShortcutKind.Application, firstApp.Manifest.Id.Value));
        var deleted = new List<string>();
        var files = DispatchProxy.Create<IExplorerClient, DesktopClipboardProxy>();
        ((DesktopClipboardProxy)(object)files).Handler = (method, values) =>
        {
            if (method.Name == nameof(IExplorerClient.DeleteAsync)) { deleted.Add((string)values![0]!); return Task.CompletedTask; }
            throw new Exception("Unexpected file call: " + method.Name);
        };
        var promptsShown = 0;
        TaskCompletionSource? pendingDelete = null;
        var mutations = 0;
        var listing = DispatchProxy.Create<IExplorerClient, DesktopClipboardProxy>();
        var folder = new FileSystemEntryDto("/desktop/notes", "notes", null, FileSystemEntryType.Directory,
            null, null, null, false, false, null);
        var reads = 0;
        TaskCompletionSource<DirectoryDto>? pendingDirectory = null;
        ((DesktopClipboardProxy)(object)listing).Handler = (method, _) =>
        {
            if (method.Name is nameof(IExplorerClient.RenameAsync) or nameof(IExplorerClient.DeleteAsync)) mutations++;
            if (method.Name == nameof(IExplorerClient.DeleteAsync) && pendingDelete is not null) return pendingDelete.Task;
            if (method.Name == nameof(IExplorerClient.GetSpecialLocationsAsync))
                return Task.FromResult<IReadOnlyList<SpecialLocationDto>>([new(SpecialFolderKind.Desktop, "Desktop", "/desktop")]);
            if (method.Name != nameof(IExplorerClient.GetDirectoryAsync)) throw new Exception(method.Name);
            reads++;
            if (pendingDirectory is not null) return pendingDirectory.Task;
            return Task.FromResult(new DirectoryDto("/desktop", "Desktop", FileSystemEntryType.Directory,
                [folder with { }], [], null, null));
        };
        var refreshSettings = new ShellSettings(null!) { ShowServerDesktopFiles = true };
        var refreshSession = DispatchProxy.Create<IAuthSession, SettingsWindowSession>();
        var refreshAuth = (SettingsWindowSession)(object)refreshSession;
        refreshAuth.State = AuthSessionState.Authenticated;
        var refreshVm = new DesktopShellViewModel(manager, applications, refreshSettings, localization,
            refreshSession, new SshDesktopSession(null!, refreshSettings), () => { },
            null!, listing, null!, null!, null!, null!, null!, null!, null!, shortcuts, null!, null!, null);
        refreshVm.PopulateDesktop();
        var original = refreshVm.DesktopFiles.Single();
        refreshVm.SetDesktopSelection([original]);
        refreshVm.RefreshDesktopCommand.Execute(null);
        Check(reads == 2 && ReferenceEquals(original, refreshVm.DesktopFiles.Single()) && original.IsDesktopSelected,
            "Refreshing an unchanged server directory keeps its selected icon.");
        var previousRead = pendingDirectory = new TaskCompletionSource<DirectoryDto>();
        refreshVm.RefreshDesktopCommand.Execute(null);
        var nextRead = pendingDirectory = new TaskCompletionSource<DirectoryDto>();
        refreshAuth.SwitchWorkspace();
        Dispatcher.UIThread.RunJobs();
        Check(refreshVm.DesktopFiles.Count == 0 && !refreshVm.DesktopItems.Contains(original),
            "The previous workspace disappears before the new directory responds.");
        previousRead.SetResult(new DirectoryDto("/desktop", "Desktop", FileSystemEntryType.Directory,
            [folder with { Name = "stale" }], [], null, null));
        Dispatcher.UIThread.RunJobs();
        Check(refreshVm.DesktopFiles.Count == 0, "A late directory cannot repopulate another workspace.");
        nextRead.SetResult(new DirectoryDto("/desktop", "Desktop", FileSystemEntryType.Directory, [folder], [], null, null));
        Dispatcher.UIThread.RunJobs();
        Check(!ReferenceEquals(original, refreshVm.DesktopFiles.Single()) && !refreshVm.DesktopFiles.Single().IsDesktopSelected,
            "Identical paths in another workspace never inherit the previous selection.");
        var currentFolder = refreshVm.DesktopFiles.Single();
        refreshVm.RequestDesktopRenameAsync = _ =>
        {
            promptsShown++;
            refreshAuth.SwitchWorkspace();
            return Task.FromResult<string?>("renamed");
        };
        await refreshVm.RenameDesktopEntryCommand.ExecuteAsync(currentFolder);
        Check(promptsShown == 1 && mutations == 0, "Switching workspaces during rename never changes a same-path folder.");
        pendingDirectory = null;
        refreshVm.PopulateDesktop();
        refreshVm.RequestDesktopConfirmAsync = (_, _, _) =>
        {
            promptsShown++;
            refreshAuth.SwitchWorkspace();
            return Task.FromResult(true);
        };
        await refreshVm.DeleteDesktopItemsCommand.ExecuteAsync(refreshVm.DesktopFiles.Single());
        Check(promptsShown == 2 && mutations == 0, "Switching workspaces during confirmation cancels deletion.");

        refreshVm.PopulateDesktop();
        var firstTarget = refreshVm.DesktopFiles.Single();
        var nextTarget = new DesktopFileEntryViewModel(folder with { Name = "next", Path = "/desktop/next" });
        refreshVm.DesktopFiles.Add(nextTarget);
        refreshVm.DesktopItems.Add(nextTarget);
        refreshVm.SetDesktopSelection([firstTarget, nextTarget]);
        refreshVm.RequestDesktopConfirmAsync = (_, text, _) => Task.FromResult(text.Contains("next") && text.Contains("notes"));
        pendingDelete = new TaskCompletionSource();
        var deleting = refreshVm.DeleteDesktopItemsCommand.ExecuteAsync(firstTarget);
        Check(mutations == 1 && !deleting.IsCompleted, "Only the first confirmed delete is in flight.");
        refreshAuth.SwitchWorkspace();
        refreshVm.PopulateDesktop();
        var replacement = refreshVm.DesktopFiles.Single();
        pendingDelete.SetResult();
        await deleting;
        Check(mutations == 1 && replacement != firstTarget && refreshVm.DesktopFiles.Single() == replacement,
            "A late delete leaves the new desktop intact and never dispatches the second delete.");
        var vm = new DesktopShellViewModel(manager, applications, settings, localization,
            refreshSession, new SshDesktopSession(null!, new ShellSettings(null!)), () => { },
            null!, files, null!, null!, null!, null!, null!, null!, null!, shortcuts, null!, null!, null);
        vm.PopulateDesktop(); Dispatcher.UIThread.RunJobs();
        var first = vm.DesktopIcons.Single(app => app.Id == firstApp.Manifest.Id);
        var second = vm.DesktopIcons.Single(app => app.Id == secondApp.Manifest.Id);
        var state = new ShellStateStore(); state.Publish(vm);
        using var adapter = new DesktopShellStateAdapter(vm, state, new EmptyShellCatalog());
        state.PublishDesktop(adapter.Current);
        var shell = new WindowsLikeDesktopShell();
        var surfaces = new PreviewSurfaceRegistry(manager);
        await shell.InitializeAsync(new ShellPresentationContext(state, null!, null!, surfaces, null!), CancellationToken.None);
        manager.Detach(); manager.Attach(surfaces.Surfaces!.WindowHost); manager.AttachFullScreenHost(surfaces.Surfaces.FullScreenWindowHost);
        var host = new Window { Width = 1000, Height = 700, Content = shell.View };
        host.Show(); host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var buttons = shell.View.GetVisualDescendants().OfType<Button>().Where(button => button.DataContext is AppEntryViewModel).ToArray();
        vm.SetDesktopSelection([first]);
        buttons[0].Focus();
        host.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        host.KeyRelease(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
        Check(buttons[0].IsFocused && first.IsDesktopSelected, "F5 retains focus and selection on an unchanged application.");
        vm.ClearDesktopSelectionCommand.Execute(null);
        var hoverPoint = buttons[0].TranslatePoint(new Point(40, 40), host)!.Value;
        host.MouseMove(hoverPoint);
        using var hoverFrame = host.CaptureRenderedFrame();
        var presenter = buttons[0].GetVisualDescendants().OfType<ContentPresenter>().First();
        Check(presenter.Background is ISolidColorBrush hover && hover.Color.A is > 0 and < 128,
            "desktop hover uses a translucent Windows-style surface instead of an opaque application button background.");
        var geometry = buttons.Select(button => (button, button.Bounds, point: button.TranslatePoint(default, host))).ToArray();
        for (var round = 0; round < 10; round++)
        {
            vm.SetDesktopSelection([first, second]); host.UpdateLayout();
            foreach (var entry in geometry)
                Check(entry.button.Bounds == entry.Bounds && entry.button.TranslatePoint(default, host) == entry.point, "selection keeps application icon geometry fixed.");
            vm.ClearDesktopSelectionCommand.Execute(null); host.UpdateLayout();
        }
        vm.SetDesktopSelection([first, second]);
        var menu = (ContextMenu)typeof(LauncherDesktopShellBase).GetMethod("CreateDesktopItemContextMenu", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [vm, first])!;
        Check(Equals(menu.ItemsSource!.OfType<MenuItem>().Single().Header, LocalizedText.Get("shell.desktop.remove")) && ReferenceEquals(menu.ItemsSource!.OfType<MenuItem>().Single().Command, vm.DeleteDesktopItemsCommand), "multi-application menu hides single-item actions.");
        await vm.ToggleTaskbarPinCommand.ExecuteAsync(first.Id);
        Dispatcher.UIThread.RunJobs();
        Check(vm.TaskbarGroups.Single().IsPinned && vm.TaskbarGroups.Single().WindowCount == 0, "pinning creates a taskbar entry before launch.");
        Check(adapter.Current.TaskbarEntries!.Single().IsPinned && !adapter.Current.TaskbarEntries!.Single().IsRunning,
            "the external-shell projection receives a pinned closed application.");
        vm.ToggleTaskbarGroupCommand.Execute(vm.TaskbarGroups.Single());
        Check(firstApp.Activations == 1 && vm.TaskbarGroups.Single().WindowCount == 1, "clicking a pinned closed application launches it.");
        Check(adapter.Current.TaskbarEntries!.Single().IsRunning, "the external-shell projection follows launched windows.");
        manager.Close(manager.Windows.Single());
        Check(vm.TaskbarGroups.Single().WindowCount == 0 && vm.TaskbarGroups.Single().HasIconImage, "closing the last window retains the pinned application and artwork.");
        var snapshot = settings.ToPreferences();
        var generation = settings.DesktopWriteGeneration;
        settings.BeginDesktopWrite();
        Check(!settings.CanApplySynchronizedPreferences(settings.DesktopWriteGeneration, snapshot.Revision), "sync cannot overwrite a pending taskbar write.");
        settings.EndDesktopWrite();
        Check(!settings.CanApplySynchronizedPreferences(generation, snapshot.Revision), "a read begun before pinning is rejected after the save completes.");
        settings.Apply(snapshot with { Revision = 12 });
        Check(!settings.CanApplySynchronizedPreferences(settings.DesktopWriteGeneration, 11), "sync rejects a revision older than the acknowledged pin save.");
        Check(settings.CanApplySynchronizedPreferences(settings.DesktopWriteGeneration, 12), "a fresh read at the saved revision can synchronize.");
        settings.Apply(snapshot);
        Check(settings.PinnedAppIds.SequenceEqual(new[] { first.Id.Value }), "taskbar pins round-trip through workspace preferences.");
        vm.SelectDesktopItemCommand.Execute(second);
        await vm.DeleteDesktopItemsCommand.ExecuteAsync(second);
        Dispatcher.UIThread.RunJobs();
        Check(settings.ShowBuiltInApps && settings.VisibleAppIds.SequenceEqual(new[] { first.Id.Value }) && vm.DesktopIcons.Count == 1,
            "deleting one application shortcut switches all-app visibility to the remaining explicit selection.");
        vm.SetDesktopSelection([first]);
        await vm.DeleteDesktopItemsCommand.ExecuteAsync(first);
        Dispatcher.UIThread.RunJobs();
        Check(!settings.ShowBuiltInApps && vm.DesktopIcons.Count == 0, "deleting the last selected application shortcuts does not restore all apps.");
        Check(applications.Registered.Count == 2 && settings.PinnedAppIds.Contains(first.Id.Value), "shortcut removal preserves installed applications and taskbar pins.");
        var editType = typeof(DesktopDisplayDialogs).Assembly.GetType("RelaxKonOS.Client.Views.Shell.DesktopDisplayEditBuffer")!;
        var buffer = Activator.CreateInstance(editType, settings, applications)!;
        Check(!(bool)editType.GetProperty("ShowBuiltInApps")!.GetValue(buffer)!, "desktop display configuration reflects shortcut removal.");
        var shortcutVm = new ShortcutEntryViewModel(link, null!);
        vm.DesktopShortcuts.Add(shortcutVm); vm.DesktopItems.Add(shortcutVm);
        await vm.DeleteDesktopItemsCommand.ExecuteAsync(shortcutVm);
        Check(!(await shortcuts.ListAsync()).Any(item => item.Id == link.Id), "deleting a shortcut removes only its persisted link.");
        await vm.ToggleTaskbarPinCommand.ExecuteAsync(first.Id);
        Dispatcher.UIThread.RunJobs();
        Check(vm.TaskbarGroups.Count == 0 && settings.PinnedAppIds.Count == 0, "unpinning a closed application removes its taskbar entry.");
        var firstFile = new DesktopFileEntryViewModel(new FileSystemEntryDto("/desktop/a.txt", "a.txt", 1, FileSystemEntryType.File, null, null, null, false, false, null));
        var secondFile = new DesktopFileEntryViewModel(firstFile.Entry with { Path = "/desktop/b.txt", Name = "b.txt" });
        vm.DesktopFiles.Add(firstFile); vm.DesktopFiles.Add(secondFile);
        vm.DesktopItems.Add(firstFile); vm.DesktopItems.Add(secondFile);
        vm.DesktopItems.Add(first);
        vm.SetDesktopSelection([first, firstFile]);
        var publications = 0;
        vm.PublishRemoteFilesAsync = _ => { publications++; return Task.CompletedTask; };
        await vm.CopyDesktopEntryCommand.ExecuteAsync(firstFile);
        Check(publications == 0, "mixed shortcut/file selection does not silently copy only its files.");
        string? prompt = null;
        vm.RequestDesktopConfirmAsync = (_, message, _) => { prompt = message; return Task.FromResult(false); };
        await vm.DeleteDesktopItemsCommand.ExecuteAsync(firstFile);
        Check(prompt == LocalizedText.Format("shell.desktop.delete_mixed", firstFile.DisplayName, first.DisplayName)
            && deleted.Count == 0, "Mixed confirmation distinguishes files from shortcuts before any removal.");
        vm.DesktopItems.Remove(first);
        vm.SetDesktopSelection([firstFile, secondFile]);
        var prompts = 0;
        vm.RequestDesktopConfirmAsync = (_, message, _) => { prompt = message; prompts++; return Task.FromResult(false); };
        await vm.DeleteDesktopItemsCommand.ExecuteAsync(firstFile);
        Check(prompt == LocalizedText.Format("shell.desktop.delete_selection", firstFile.DisplayName + "\n" + secondFile.DisplayName)
            && deleted.Count == 0 && prompts == 1, "cancelling a file batch deletes no files.");
        vm.RequestDesktopConfirmAsync = (_, _, _) => { prompts++; return Task.FromResult(true); };
        await vm.DeleteDesktopItemsCommand.ExecuteAsync(firstFile);
        Check(deleted.SequenceEqual(new[] { firstFile.Entry.Path, secondFile.Entry.Path }) && prompts == 2, "confirmed multi-file deletion processes every selected file with one confirmation.");
        host.Close(); await shell.DisposeAsync();
    }

    private sealed class EmptyShellCatalog : IShellCatalog
    {
        public IReadOnlyList<RelaxKonOS.Shell.ShellDescriptor> Available => [];
        public event EventHandler? Changed { add { } remove { } }
        public bool TryGet(string id, out RelaxKonOS.Shell.ShellDescriptor descriptor) { descriptor = null!; return false; }
    }

    private sealed class ActionApplication(string id, string? name = null, string? description = null) : RemoteApplicationBase
    {
        public int Activations { get; private set; }
        public override ApplicationManifest Manifest { get; } = new(new AppId(id), name ?? id, IconGlyph: "A", Description: description, IconPath: "avares://RelaxKonOS.Client/Assets/AppIcons/terminal.png");
        public override void Activate(RelaxKonOS.AppSDK.AppContext context) { Activations++; context.ShowWindow("Action application", new Border()); }
    }
}

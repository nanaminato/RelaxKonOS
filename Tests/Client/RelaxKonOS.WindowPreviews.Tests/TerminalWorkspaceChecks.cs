using Avalonia;
using RelaxKonOS.App.Terminal;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Text.Json;
using System.Reflection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Client.Apps.Terminal;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Workspace;

internal static class TerminalWorkspaceChecks
{
    private static TerminalViewModel CreateModel(string? initialSessionId = null, ITerminalDevicePreferences? devicePreferences = null, ITerminalWorkspacePreferences? preferences = null)
    {
        var services = RelaxKonOS.Client.App.Services;
        var terminal = new ExternalTerminal(null, services.GetRequiredService<RelaxKonOS.Client.Services.ServerCenter.SshDesktopSession>(), null);
        return new TerminalViewModel(services.GetRequiredService<LocalizationService>(), terminal, initialSessionId,
            preferences: preferences, devicePreferences: devicePreferences);
    }

    public static void Run(ShellSettings shellSettings)
    {
        var workspace = new TerminalWorkspaceView();
        var first = CreateModel();
        var second = CreateModel();
        first.Title = @"C:\WINDOWS\system32\WindowsPowerShell\v1.0\powershell.exe";
        Check(first.DisplayTitle == "powershell.exe", "Executable paths should have compact labels while preserving their full title.");
        first.Title = "user@host: ~/project";
        Check(first.DisplayTitle == first.Title, "Shell-provided titles must remain intact.");
        var firstView = new TerminalView { DataContext = first };
        Check(firstView.FindControl<Button>("SessionMenuButton")!.Flyout is MenuFlyout menu && menu.Items.Count >= 7,
            "The named session menu exposes editing and settings actions.");
        var secondView = new TerminalView { DataContext = second };
        workspace.AddTab(first, firstView);
        workspace.AddTab(second, secondView);
        var strip = workspace.FindControl<ListBox>("TabStrip")!;
        var host = workspace.FindControl<Grid>("SessionHost")!;
        Check(strip.SelectedItem == second && !firstView.IsVisible && secondView.IsVisible, "New tab selection");
        var originalParent = firstView.Parent;
        strip.SelectedItem = first;
        Check(firstView.IsVisible && !secondView.IsVisible && firstView.Parent == originalParent && host.Children.Count == 2,
            "Switching must retain both session controls, without unloading a PTY");
        workspace.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.Tab, KeyModifiers = KeyModifiers.Control });
        Check(strip.SelectedItem == second, "Ctrl+Tab switches sessions");
        workspace.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.Tab, KeyModifiers = KeyModifiers.Control | KeyModifiers.Shift });
        Check(strip.SelectedItem == first, "Ctrl+Shift+Tab switches back");
        var requested = 0;
        workspace.RequestNewTab = () => requested++;
        workspace.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.T, KeyModifiers = KeyModifiers.Control | KeyModifiers.Shift });
        Check(requested == 1 && workspace.Tabs.Count == 2, "New tab shortcut delegates to the app");
        TerminalTabViewModel? closing = null;
        workspace.RequestCloseTabAsync = model => { closing = model; return Task.CompletedTask; };
        workspace.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.W, KeyModifiers = KeyModifiers.Control | KeyModifiers.Shift });
        Check(closing == first && workspace.Tabs.Count == 2, "Close shortcut must request confirmation before removing a tab");
        workspace.RemoveTab(first);
        Check(workspace.Tabs.Count == 1 && strip.SelectedItem == second && secondView.IsVisible
            && host.Children.Count == 1 && firstView.Parent is null, "Close only the requested session and select its neighbor");
        Check(!first.HasLiveSession && !second.HasLiveSession, "Unattached test views must not start processes");
        var addButton = workspace.FindControl<Button>("AddTabButton")!;
        var scroller = workspace.FindControl<ScrollViewer>("TabScroller")!;
        Check(addButton.Parent is StackPanel { } row && ReferenceEquals(row.Parent, scroller) && row.Children.Count == 2
            && ReferenceEquals(row.Children[0], strip) && ReferenceEquals(row.Children[1], addButton),
            "The new-tab command follows the last tab inside the strip's own scroll row");

        // A strip that outgrows its window scrolls sideways instead of squeezing every session.
        var crowded = new TerminalWorkspaceView();
        var preview = new Window { Width = 480, Height = 240, Content = crowded };
        preview.Show();
        Dispatcher.UIThread.RunJobs();
        for (var index = 0; index < 6; index++)
        {
            var model = CreateModel();
            crowded.AddTab(model, new TerminalView { DataContext = model });
        }
        Dispatcher.UIThread.RunJobs();
        var crowdedScroller = crowded.FindControl<ScrollViewer>("TabScroller")!;
        var crowdedStrip = crowded.FindControl<ListBox>("TabStrip")!;
        var pickerPanel = (DockPanel)((Flyout)crowded.FindControl<Button>("TabPickerButton")!.Flyout!).Content!;
        var picker = pickerPanel.Children.OfType<ListBox>().Single();
        var overflowAdds = 0;
        crowded.RequestNewTab = () => overflowAdds++;
        pickerPanel.Children.OfType<Button>().Single().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Check(overflowAdds == 1, "A crowded strip exposes the new-session action in its overflow menu");
        Check(picker is not null && ReferenceEquals(picker.ItemsSource, crowded.Tabs),
            "The overflow list enumerates the same sessions as the strip");
        Check(crowdedScroller.Extent.Width > crowdedScroller.Viewport.Width,
            "A crowded strip overflows instead of squeezing every session");
        Check(crowdedScroller.Offset.X > 0, "The active session stays in view after the strip grows");
        var atEnd = crowdedScroller.Offset.X;
        picker!.SelectedItem = crowded.Tabs[2];
        Dispatcher.UIThread.RunJobs();
        Check(crowdedStrip.SelectedItem == crowded.Tabs[2], "Choosing a session from the overflow list activates it");
        Check(crowdedScroller.Offset.X < atEnd, "Activating an off-screen session scrolls the strip to it");
        crowdedStrip.SelectedItem = crowded.Tabs[0];
        Dispatcher.UIThread.RunJobs();
        Check(crowdedScroller.Offset.X == 0, "The leftmost session returns the strip to its start");
        Check(crowded.ScrollTabsBy(-1) && crowdedScroller.Offset.X > 0, "The wheel scrolls a crowded strip");
        Check(crowded.ScrollTabsBy(1) && crowdedScroller.Offset.X == 0, "The wheel scrolls the strip back");
        preview.Close();
        Dispatcher.UIThread.RunJobs();
        CheckEngineMigration(shellSettings);
        CheckSessionDisconnect();
        CheckSdkWorkspace();
        CheckWorkspacePreferenceScope();
        CheckRenderingPreferences(RoyalTerminal.Terminal.VtProcessorPreference.Managed);
        if (new RoyalTerminal.Terminal.GhosttyVtProcessorProvider().IsAvailable)
            CheckRenderingPreferences(RoyalTerminal.Terminal.VtProcessorPreference.Native);
        Console.WriteLine("Terminal workspace checks passed (tabs, overflow, VT selection, presentation).");
    }

    private static void CheckSessionDisconnect()
    {
        var terminal = new SessionProbe();
        var model = new TerminalViewModel(null, terminal);
        var view = new TerminalView { DataContext = model };
        var window = new Window { Content = view, Width = 460, Height = 320 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var first = terminal.Active;
        var menu = first.View.ContextMenu!;
        var paste = (MenuItem)menu.Items[1]!;
        Check(!model.CanPaste && !paste.IsEnabled, "Pending start accepted paste.");
        first.Start.SetResult();
        Dispatcher.UIThread.RunJobs();
        Check(model.CanPaste && paste.IsEnabled && model.HasLiveSession, "Connected session did not enable paste.");
        paste.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Check(first.Pastes == 1, "Paste did not target the active session.");
        window.Width = 320;
        first.View.Focus();
        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = default)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
        Press(Key.F, PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Shift);
        var find = view.FindControl<TextBox>("FindBox")!;
        var count = view.FindControl<TextBlock>("FindCount")!;
        var next = view.FindControl<Button>("NextMatch")!;
        Check(find.IsFocused && find.Bounds.Width > 80 && !next.IsEnabled, "Compact search must take focus.");
        window.KeyTextInput("item");
        Dispatcher.UIThread.RunJobs();
        Check(first.Query == "item" && count.Text == "1 / 3", "Typing did not start local search.");
        Press(Key.Enter, PhysicalKey.Enter);
        Check(count.Text == "2 / 3", "Enter did not advance the search.");
        next.Focus();
        Press(Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
        Check(count.Text == "3 / 3", "Shift+F3 did not reach the previous match from a button.");
        Press(Key.Escape, PhysicalKey.Escape);
        Check(first.View.IsFocused && first.Query == "" && !find.IsEffectivelyVisible, "Escape did not restore the session.");
        ((MenuItem)menu.Items[2]!).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        window.KeyTextInput("missing");
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(find.IsFocused && count.Text == model.NoMatchesLabel && !next.IsEnabled && find.Bounds.Width > 60,
            "No-match feedback must leave the compact input available.");
        Press(Key.Enter, PhysicalKey.Enter);
        Check(find.SelectedText == "missing", "Submitting a miss should select the query for correction.");
        var clearQuery = view.FindControl<Button>("ClearQuery")!;
        Check(clearQuery.IsEffectivelyVisible && clearQuery.Focus(), "Clear search must be keyboard accessible.");
        Press(Key.Space, PhysicalKey.Space);
        Check(find.IsFocused && string.IsNullOrEmpty(find.Text) && first.Query == "" && count.Text == "" &&
            !clearQuery.IsVisible && !next.IsEnabled, "Clearing search keeps focus in the compact search bar.");
        window.KeyTextInput("missing");
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        var status = view.FindControl<TextBlock>("FindSessionStatus")!;
        Check(!status.IsEffectivelyVisible, "A connected search should leave room for output.");
        first.Disconnect();
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        var disconnected = model.StatusText;
        Check(find.IsFocused && find.Text == "missing" && status.IsEffectivelyVisible &&
            status.Text == disconnected && status.Bounds.Height > 0 && status.Bounds.Width <= window.ClientSize.Width &&
            status.TextLayout.TextLines.All(line => !line.HasCollapsed) && Equals(ToolTip.GetTip(status), disconnected),
            "Disconnect during search must show the complete status without losing the query.");
        find.SelectAll();
        window.KeyTextInput("item");
        Dispatcher.UIThread.RunJobs();
        Press(Key.Enter, PhysicalKey.Enter);
        Check(count.Text == "2 / 3" && status.IsEffectivelyVisible, "Disconnected output should remain searchable.");
        using (var frame = window.CaptureRenderedFrame())
        {
            var folder = Directory.CreateDirectory(Path.Combine(System.AppContext.BaseDirectory, "preview-qa"));
            frame!.Save(Path.Combine(folder.FullName, "terminal-find-disconnected.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        Press(Key.Escape, PhysicalKey.Escape);
        var headerStatus = view.FindControl<TextBlock>("SessionStatus")!;
        Check(!status.IsEffectivelyVisible && headerStatus.IsEffectivelyVisible &&
            Equals(ToolTip.GetTip(headerStatus), disconnected), "Closing search must retain the disconnect explanation.");
        Check(!model.CanPaste && !paste.IsEnabled && !model.HasLiveSession && !model.HasExited
            && ((MenuItem)menu.Items[0]!).IsEnabled, "Disconnect did not retain copy while preventing input.");
        paste.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Check(first.Pastes == 1, "Queued paste reached a disconnected session.");
        window.Close();
        Dispatcher.UIThread.RunJobs();
        var attaching = model.AttachAsync();
        var second = terminal.Active;
        second.Disconnect();
        second.Start.SetResult();
        Dispatcher.UIThread.RunJobs();
        attaching.GetAwaiter().GetResult();
        Check(!model.CanPaste && model.StatusText == disconnected, "A late start reopened a disconnected tab.");
        model.Detach();
        var restarting = model.AttachAsync();
        var third = terminal.Active;
        third.Start.SetResult();
        Dispatcher.UIThread.RunJobs();
        restarting.GetAwaiter().GetResult();
        second.Disconnect();
        Check(model.CanPaste && model.HasLiveSession && third.Pastes == 0, "Previous tab state affected a replacement session.");
        third.Exit();
        Check(model.HasExited && !model.CanPaste && !model.HasLiveSession, "Exited process still accepted paste.");
        model.Detach();
        Console.WriteLine("Terminal connection, paste, delayed start and process exit checks passed.");
    }

    private sealed class SessionProbe(ITerminalSurface? surface = null) : IExternalTerminal
    {
        public bool CanOpenAdministratorTerminal => false;
        public Session Active { get; private set; } = null!;
        public IExternalTerminalSession CreateSession(string engine, string? id, string? directory, bool administrator)
            => Active = new Session(surface);
    }

    private sealed class Session(ITerminalSurface? surface) : IExternalTerminalSession, ITerminalSurface
    {
        public event EventHandler? Disconnected;
        public event EventHandler<int>? ProcessExited;
        public event EventHandler<string>? TitleChanged { add { } remove { } }
        public event EventHandler? SelectionChanged { add { } remove { } }
        public TaskCompletionSource Start { get; } = new();
        public int Pastes { get; private set; }
        public bool IsRemote => true;
        public bool HasAuthenticatedServer => true;
        public string? SessionId => null;
        public ITerminalSurface Surface => surface ?? this;
        public Control View { get; } = new Border { Focusable = true };
        public bool HasSelection => true;
        public void Disconnect() => Disconnected?.Invoke(this, EventArgs.Empty);
        public void Exit() => ProcessExited?.Invoke(this, 0);
        public Task StartAsync(CancellationToken cancellationToken) => Start.Task;
        public Task CopySelectionAsync() => Task.CompletedTask;
        public Task PasteAsync() { Pastes++; return Task.CompletedTask; }
        public void Focus() => View.Focus();
        public void SelectAll() { }
        public void ClearScreen() { }
        public string Query = "";
        public void StartSearch(string text) { Query = text; SearchStatus = text == "item" ? (1, 3) : (0, 0); }
        public void MoveSearch(bool previous) => SearchStatus = (previous ? 3 : 2, 3);
        public void EndSearch() { Query = ""; SearchStatus = default; }
        public (int Position, int Total) SearchStatus { get; private set; }
        public void ApplyAppearance(TerminalSettingsDto appearance) { }
        public void ApplyLabels(IReadOnlyDictionary<string, string> labels) { }
        public void SetNativeVisible(bool visible) { }
        public void Dispose() { }
    }

    private static void CheckSdkWorkspace()
    {
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        windows.Attach(new Canvas { Width = 1100, Height = 700 });
        var context = DispatchProxy.Create<IExternalAppContext, ImageViewerPackageFixture>();
        var language = RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>();
        var id = new AppId("relaxkonos.terminal");
        ((ImageViewerPackageFixture)(object)context).Initialize(windows, language, id);
        var sessions = new List<(string? Id, string? Directory)>();
        Check(TerminalSessionReservations.TryReserve("restored"), "The restored session can be reserved before loading the workspace");
        TerminalWorkspace.Open(context, "T", (sessionId, directory, _) =>
        {
            sessions.Add((sessionId, directory));
            return CreateModel(initialSessionId: sessionId);
        }, () => Task.CompletedTask, _ => { }, "restored", "/workspace", false);

        var window = windows.Windows.Single();
        var workspace = (TerminalWorkspaceView)window.View.Content!;
        workspace.RequestNewTab!();
        Check(window.Info.OwnerAppId == id && workspace.Tabs.Count == 2
            && sessions.SequenceEqual(new (string?, string?)[] { ("restored", "/workspace"), (null, "/workspace") }),
            "SDK workspace keeps ownership, restores the initial session, and passes its directory to new tabs");
        workspace.RequestCloseTabAsync!(workspace.Tabs[0]).GetAwaiter().GetResult();
        Check(workspace.Tabs.Count == 1 && !TerminalSessionReservations.IsOpen("restored"),
            "Closing an inactive tab releases its restored session even if the view never loaded");
        windows.ForceClose(window);

        var discovery = new TerminalDiscoveryFixture();
        ((ImageViewerPackageFixture)(object)context).TerminalSessions = discovery;
        var restored = new List<string?>();
        void Open(string? sessionId, bool administrator) => restored.Add(sessionId);
        try
        {
            TerminalWorkspace.ActivateAsync(context, true, Open, default).GetAwaiter().GetResult();
            TerminalWorkspace.ActivateAsync(context, true, Open, default).GetAwaiter().GetResult();
            Check(restored.SequenceEqual(new[] { "sdk-old", "sdk-new" }),
                "SDK discovery restores live sessions in order without duplicates or a fresh session");
            discovery.IsCurrent = false;
            TerminalWorkspace.ActivateAsync(context, false, Open, default).GetAwaiter().GetResult();
            Check(restored.Count == 2, "SDK discovery discards sessions after their connection becomes stale");
        }
        finally
        {
            TerminalSessionReservations.Release("sdk-old");
            TerminalSessionReservations.Release("sdk-new");
        }
    }

    private sealed class TerminalDiscoveryFixture : ITerminalSessionDiscovery
    {
        public bool IsCurrent { get; set; } = true;
        public Task<IReadOnlyList<RelaxKonOS.Protocol.Hubs.TerminalSessionInfo>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RelaxKonOS.Protocol.Hubs.TerminalSessionInfo>>(
                [new("sdk-new", DateTimeOffset.UnixEpoch.AddMinutes(1), false, true),
                 new("sdk-exited", DateTimeOffset.UnixEpoch, true, false),
                 new("sdk-old", DateTimeOffset.UnixEpoch, false, false)]);
    }

    private static void CheckWorkspacePreferenceScope()
    {
        var auth = DispatchProxy.Create<RelaxKonOS.Client.Services.Auth.IAuthSession, EventAlertsAuthFixture>();
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "terminal-memory.json"));
        using var preferences = new ClientPresentationPreferences(null!, auth, new PresentationSettingsChanges());
        var client = new TerminalSettingsProbe();
        var connection = new ExternalServerConnection(memory.Capture(auth));
        var sdk = new ExternalTerminalWorkspacePreferences(connection, preferences, client);
        var ssh = new RelaxKonOS.Client.Services.ServerCenter.SshDesktopSession(null!, new ShellSettings(null!));
        var terminal = new ExternalTerminal(connection, ssh, null);
        var appearance = TerminalSettingsDto.Default with { FontSize = 18 };
        sdk.SaveAsync(new(appearance, 0)).GetAwaiter().GetResult();
        Check(client.Saved == appearance && client.Writes == 1, "Terminal appearance writes through the scoped SDK");
        ((EventAlertsAuthFixture)(object)auth).ServiceId = "https://replacement.invalid";
        try
        {
            sdk.SaveAsync(new(appearance with { FontSize = 20 }, 1)).GetAwaiter().GetResult();
            throw new Exception("Stale save reported success.");
        }
        catch (OperationCanceledException) { }
        Check(client.Writes == 1, "A stale Terminal SDK cannot save settings to a replacement server");
        try
        {
            using var stale = terminal.CreateSession("Managed", null, null, false);
            throw new Exception("A stale Terminal SDK created a session.");
        }
        catch (InvalidOperationException error) when (error.Message == "The terminal connection is no longer current.") { }
    }

    private sealed class DelayedAppearance : ITerminalWorkspacePreferences
    {
        public long? AppearanceRevision => 7;
        public List<long?> Revisions { get; } = [];
        public TerminalSettingsDto Appearance => TerminalSettingsDto.Default;
        public RelaxKonOS.Protocol.Registry.TerminalPaddingSettings Padding => RelaxKonOS.Protocol.Registry.TerminalPaddingSettings.Default;
        public IDisposable Observe(Action changed) => new CancellationTokenSource();
        public Task LoadAsync() => Task.CompletedTask;
        public List<TerminalSettingsDto> Writes { get; } = [];
        public TaskCompletionSource First { get; } = new();
        public async Task<WorkspaceSettingsSnapshot<TerminalSettingsDto>> SaveAsync(WorkspaceSettingsUpdate<TerminalSettingsDto> update)
        {
            Writes.Add(update.Value);
            Revisions.Add(update.ExpectedRevision);
            if (Writes.Count == 1) await First.Task;
            if (Writes.Count == 2) throw new IOException("offline");
            return new(update.Value, update.ExpectedRevision!.Value + 1, null);
        }
    }

    private sealed class TerminalSettingsProbe : ITerminalSettingsClient
    {
        public int Writes { get; private set; }
        public TerminalSettingsDto? Saved { get; private set; }

        public Task<WorkspaceSettingsSnapshot<TerminalSettingsDto>> GetAsync(string serverUrl, string accessToken, Guid workspaceId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<WorkspaceSettingsSnapshot<TerminalSettingsDto>> SaveAsync(string serverUrl, string accessToken, Guid workspaceId,
            WorkspaceSettingsUpdate<TerminalSettingsDto> settings, CancellationToken ct = default)
        {
            Writes++;
            Saved = settings.Value;
            return Task.FromResult(new WorkspaceSettingsSnapshot<TerminalSettingsDto>(settings.Value, settings.ExpectedRevision!.Value + 1, null));
        }
    }

    internal static void CheckInstalledSearch(Assembly installed, ISystemLanguage language)
    {
        Check(installed != typeof(TerminalView).Assembly, "The installed terminal was replaced by the test project reference.");
        CheckRenderingPreferences(RoyalTerminal.Terminal.VtProcessorPreference.Managed, installed, language);
    }

    private static void CheckRenderingPreferences(RoyalTerminal.Terminal.VtProcessorPreference preference,
        Assembly? installed = null, ISystemLanguage? language = null)
    {
        var transport = new PresentationTransport { StartGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var surface = new BuiltInTerminalSurface(new PresentationFactory(transport), new SshDesktopCredentialProvider(new RelaxKonOS.Client.Services.ServerCenter.SshDesktopSession(null!, new RelaxKonOS.Client.Services.ShellSettings(null!))), new RoyalTerminal.Terminal.Transport.Ssh.KnownHostsSshHostKeyValidator(), preference);
        var settings = TerminalSettingsDto.Default with { ScrollbackLines = 50, CursorStyle = "bar", CursorBlink = false };
        surface.ApplyAppearance(settings);
        var window = new Window { Width = 640, Height = 320, Content = surface.View };
        window.Show(); Dispatcher.UIThread.RunJobs();
        var start = surface.StartSessionAsync(new RoyalTerminal.Terminal.PtyTransportOptions(null, null, null, new(80, 24, 640, 320)), CancellationToken.None);
        Check(!start.IsCompleted && surface.Control.TerminalSessionService.HasActiveTransport,
            "Pending connection must protect the processor already bound to the session");
        // Network transports remain pending while the window receives its final layout.
        // Key-up resolves the processor through the session service rather than the control.
        surface.Control.Columns += 7;
        surface.Control.Rows += 3;
        surface.Control.ScrollbackLimit = 51;
        Dispatcher.UIThread.RunJobs();
        transport.StartGate.SetResult();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!start.IsCompleted && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }
        if (!start.IsCompleted) throw new TimeoutException("Fake terminal transport did not start.");
        start.GetAwaiter().GetResult();
        surface.Control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Up });
        surface.Control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Up });
        Check(transport.InputBytes > 0, "Keyboard input must still reach the transport after pending-start layout changes");
        transport.InputBytes = 0;
        for (var index = 0; index < 20; index++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        var cursor = surface.Control.GetType().GetField("_vtProcessor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(surface.Control) as RoyalTerminal.Terminal.ITerminalCursorStyleSource;
        Check(cursor is not null && cursor.CursorStyle == RoyalTerminal.Terminal.TerminalCursorStyle.Bar && !cursor.CursorBlinking,
            $"Built-in cursor preferences must reach the actual emulator state. source={surface.Control.TerminalSessionService.ModeSource?.GetType()} style={cursor?.CursorStyle} blink={cursor?.CursorBlinking}");
        Check(surface.Control.ScrollbackLimit == 50 && surface.Control.Screen!.ScrollbackLimit == 50,
            "Session startup must preserve the configured history limit.");
        surface.ApplyAppearance(settings with { ScrollbackLines = 0, CursorStyle = "underline", CursorBlink = true });
        for (var index = 0; index < 20; index++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Check(surface.Control.Screen!.ScrollbackLimit == 0 && cursor!.CursorStyle == RoyalTerminal.Terminal.TerminalCursorStyle.Underline && cursor.CursorBlinking,
            "Live appearance changes must affect history and cursor without restarting a transport.");
        Check(transport.Starts == 1 && transport.InputBytes == 0, "Appearance changes must never become shell input or restart a session.");
        transport.Emit("first item\r\nsecond item\r\n");
        for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        surface.StartSearch("item");
        var until = DateTime.UtcNow.AddSeconds(3);
        while (surface.SearchStatus.Total != 2 && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        var startMatch = surface.SearchStatus;
        surface.MoveSearch(false);
        var nextMatch = surface.SearchStatus;
        surface.MoveSearch(true);
        Console.WriteLine($"Search {preference}: {startMatch} -> {nextMatch} -> {surface.SearchStatus}");
        Check(startMatch.Total == 2 && nextMatch != startMatch && surface.SearchStatus == startMatch,
            "Local search did not navigate the rendered output.");
        surface.EndSearch();
        Check(transport.InputBytes == 0 && transport.Starts == 1, "Searching wrote to or restarted the PTY.");
        window.Content = null;
        var probe = new SessionProbe(surface);
        Control viewer;
        if (installed is null) viewer = new TerminalView { DataContext = new TerminalViewModel(null, probe) };
        else
        {
            viewer = (Control)Activator.CreateInstance(installed.GetType(typeof(TerminalView).FullName!, true)!)!;
            viewer.DataContext = Activator.CreateInstance(installed.GetType(typeof(TerminalViewModel).FullName!, true)!,
                language, probe, null, null, false, null, null);
        }
        window.Content = viewer;
        Dispatcher.UIThread.RunJobs();
        probe.Active.Start.SetResult();
        Dispatcher.UIThread.RunJobs();
        surface.Focus();
        if (installed != null)
        {
            // Exercise output received after the packaged viewer has attached and measured its surface.
            window.UpdateLayout();
            transport.Emit("\r\nfirst result\r\nsecond result\r\n");
            for (var i = 0; i < 25; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        }
        var findKeys = RawInputModifiers.Control | RawInputModifiers.Shift;
        window.KeyPress(Key.F, findKeys, PhysicalKey.F, null);
        window.KeyRelease(Key.F, findKeys, PhysicalKey.F, null);
        Dispatcher.UIThread.RunJobs();
        var field = viewer.FindControl<TextBox>("FindBox")!;
        Check(field.IsFocused, "The live terminal did not yield focus to search.");
        window.KeyTextInput(installed == null ? "item" : "result");
        var count = viewer.FindControl<TextBlock>("FindCount")!;
        until = DateTime.UtcNow.AddSeconds(3);
        while (count.Text != "1 / 2" && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Check(count.Text == "1 / 2", $"Search did not expose the live matches: {count.Text}.");
        window.KeyPress(Key.F3, default, PhysicalKey.F3, null);
        window.KeyRelease(Key.F3, default, PhysicalKey.F3, null);
        Check(count.Text == "2 / 2", "F3 did not advance the actual terminal match.");
        if (installed != null)
        {
            window.Width = 320;
            for (var i = 0; i < 40; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Thread.Sleep(5); }
            Check(count.Text == "2 / 2", $"Resize lost the active match: {count.Text}.");
            foreach (var name in new[] { "PreviousMatch", "NextMatch", "CloseFind" })
            {
                var button = viewer.FindControl<Button>(name)!;
                var glyph = (Control)button.Content!;
                var point = glyph.TranslatePoint(new Point(glyph.Bounds.Width / 2, glyph.Bounds.Height / 2), button)!.Value;
                Check(Math.Abs(point.X - 16) < 2 && Math.Abs(point.Y - 16) < 2, $"{name} glyph at {point}.");
            }
            Check(field.IsFocused && field.Bounds.Width > 60 && count.IsEffectivelyVisible,
                "Installed terminal lost the search field while resizing.");
            using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No installed terminal preview.");
            var output = Path.Combine(System.AppContext.BaseDirectory, "preview-qa");
            frame.Save(Path.Combine(output, "installed-terminal-find.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            field.Text = "item";
            for (var i = 0; i < 50; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
            Check(count.Text == "1 / 2" && surface.Control.SearchNeedle == "item",
                "Search lost output written before the installed view took ownership.");
            using var previous = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No previous output preview.");
            previous.Save(Path.Combine(output, "installed-terminal-previous.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        window.KeyPress(Key.Escape, default, PhysicalKey.Escape, null);
        window.KeyRelease(Key.Escape, default, PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();
        Check(!field.IsEffectivelyVisible && surface.View.IsFocused && transport.InputBytes == 0,
            $"Closing live search lost terminal focus or sent {transport.InputBytes} bytes.");
        window.Close(); surface.StopSession();
        Console.WriteLine($"Terminal {preference} presentation checks passed (cursor, blink, history, no PTY input/restart).");
    }
    private sealed class PresentationFactory(PresentationTransport transport) : RoyalTerminal.Terminal.ITerminalTransportFactory
    {
        public RoyalTerminal.Terminal.ITerminalTransport Create(RoyalTerminal.Terminal.ITerminalTransportOptions options) => transport;
    }
    private sealed class PresentationTransport : RoyalTerminal.Terminal.ITerminalTransport
    {
        public int Starts; public int InputBytes;
        public TaskCompletionSource? StartGate;
        public bool IsRunning { get; private set; }
        public event Action<byte[], int>? DataReceived;
        public void Emit(string text)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            DataReceived?.Invoke(bytes, bytes.Length);
        }
        public event Action<int>? ProcessExited { add { } remove { } }
        public async ValueTask StartAsync(RoyalTerminal.Terminal.ITerminalTransportOptions options, CancellationToken cancellationToken)
        {
            Starts++;
            if (StartGate is not null) await StartGate.Task.WaitAsync(cancellationToken);
            IsRunning = true;
        }
        public void SendInput(ReadOnlySpan<byte> data) => InputBytes += data.Length;
        public void Resize(RoyalTerminal.Terminal.TerminalSessionDimensions dimensions) { }
        public ValueTask StopAsync() { IsRunning = false; return ValueTask.CompletedTask; }
        public void Dispose() => IsRunning = false;
    }

    /// <summary>
    /// VT selection is a device preference independent of the workspace renderer token.
    /// </summary>
    private static void CheckEngineMigration(ShellSettings shellSettings)
    {
        var provider = new RoyalTerminal.Terminal.GhosttyVtProcessorProvider();
        if (OperatingSystem.IsWindows() && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture
            is System.Runtime.InteropServices.Architecture.X64 or System.Runtime.InteropServices.Architecture.Arm64)
            Check(provider.IsAvailable, "Ordinary Windows Debug builds must include a loadable Ghostty native library without an explicit RID");
        var factory = new RoyalTerminal.Terminal.DefaultVtProcessorFactory([provider]);
        foreach (var preference in Enum.GetValues<RoyalTerminal.Terminal.VtProcessorPreference>())
        {
            if (preference == RoyalTerminal.Terminal.VtProcessorPreference.Native && !provider.IsAvailable)
            {
                try
                {
                    factory.Create(new RoyalTerminal.Avalonia.Rendering.TerminalScreen(80, 24), preference);
                    throw new Exception("Native must fail when its library is unavailable");
                }
                catch (InvalidOperationException) { }
                continue;
            }
            var processor = factory.Create(new RoyalTerminal.Avalonia.Rendering.TerminalScreen(80, 24), preference);
            var native = preference != RoyalTerminal.Terminal.VtProcessorPreference.Managed && provider.IsAvailable;
            Check(processor.GetType().Name == (native ? "GhosttyVtProcessor" : "BasicVtProcessor"),
                $"{preference} must instantiate the expected VT processor");
            (processor as IDisposable)?.Dispose();
        }
        Console.WriteLine($"VT processor selection passed; Ghostty available: {provider.IsAvailable}");
        // The protocol still reports what the document asks for; an older document stays readable.
        Check(TerminalSettingsDto.Default.RequestedBackend == TerminalBackends.BuiltIn,
            "The default workspace settings ask for the built-in engine");
        Check((TerminalSettingsDto.Default with { Backend = TerminalBackends.XtermJs }).RequestedBackend == TerminalBackends.XtermJs,
            "The wire contract still canonicalizes the legacy xterm.js token");
        Check((TerminalSettingsDto.Default with { Backend = "  XTerm  " }).RequestedBackend == TerminalBackends.XtermJs,
            "A stored engine token is canonicalized before it is reported");
        Check((TerminalSettingsDto.Default with { Backend = "xterm-wasm" }).RequestedBackend == TerminalBackends.BuiltIn,
            "A token this build does not ship degrades to the built-in request instead of throwing");
        Check((TerminalSettingsDto.Default with { Backend = null }).RequestedBackend == TerminalBackends.BuiltIn,
            "A workspace saved before the field existed keeps the built-in engine");
        Check(TerminalBackends.All.Contains(TerminalBackends.XtermJs),
            "The shipped token set keeps the legacy value so an older document is still accepted");
        Check(!TerminalBackends.TryNormalize("xterm-wasm", out _),
            "The wire contract still refuses an engine token this build does not ship");

        // The desktop does not consume the request: it renders RoyalTerminal either way and rewrites
        // the stored token on the next appearance change, so a legacy document migrates by itself.
        var migrated = CreateModel();
        migrated.Appearance = TerminalSettingsDto.Default with { Backend = TerminalBackends.XtermJs };
        migrated.FontSize = TerminalSettingsDto.Default.FontSize + 1;
        Check(migrated.Appearance.Backend == TerminalBackends.BuiltIn,
            "Saving an appearance change must rewrite a stored legacy token to the built-in engine");

        // VT preference is independent of the workspace backend token. The factory takes an
        // explicit preference and the desktop assembly ships one Avalonia surface.
        Check(typeof(TerminalSurfaceFactory).GetMethod(nameof(TerminalSurfaceFactory.Create))?.GetParameters().Single().ParameterType == typeof(RoyalTerminal.Terminal.VtProcessorPreference),
            "The surface factory must accept the RoyalTerminal VT preference");
        Check(new[] { typeof(TerminalSurfaceFactory).Assembly, typeof(TerminalView).Assembly }
                .SelectMany(assembly => assembly.GetTypes())
                .All(type => !type.Name.Contains("xterm", StringComparison.OrdinalIgnoreCase)),
            "The desktop client must not ship an xterm.js surface");

        // The removed WebView backend API stays absent.
        foreach (var member in new[] { "Backend", "EffectiveBackend", "BackendNotice", "HasBackendNotice", "IsXtermBackendSelected", "IsXtermBackendAvailable" })
        {
            Check(typeof(TerminalViewModel).GetProperty(member) is null,
                $"The terminal view-model must not expose the retired '{member}' engine member");
        }

        var store = new DelayedAppearance();
        var modelWithStore = CreateModel(preferences: store);
        modelWithStore.FontSize = 18;
        modelWithStore.FontSize = 20;
        modelWithStore.FontSize = 24;
        Check(store.Writes.Count == 1 && modelWithStore.SavingAppearance, "Appearance writes ran concurrently.");
        store.First.SetResult();
        Dispatcher.UIThread.RunJobs();
        Check(store.Writes.Count == 2 && store.Writes.Last().FontSize == 24 && modelWithStore.SaveFailed,
            "Latest appearance was not retained after a failed write.");
        var settings = new TerminalSettingsView { DataContext = modelWithStore };
        var host = new Window { Width = 320, Height = 350, Content = settings };
        host.Show();
        Dispatcher.UIThread.RunJobs();
        Check(!settings.GetVisualDescendants().OfType<RadioButton>().Any(),
            "The VT selector uses a ComboBox");
        Check(settings.GetVisualDescendants().OfType<ComboBox>().Count() == 4,
            "The terminal settings expose VT engine, font family, size and colour scheme");
        var originalLanguage = shellSettings.Language;
        var workspace = new TerminalWorkspaceView(RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>());
        var addTab = workspace.FindControl<Button>("AddTabButton")!;
        foreach (var (language, title, addLabel) in new[]
        {
            ("en-US", "Terminal settings", "New tab"), ("zh-CN", "终端设置", "新建标签页"),
            ("ja-JP", "ターミナル設定", "新しいタブ"),
        })
        {
            shellSettings.Language = language;
            Dispatcher.UIThread.RunJobs();
            Check(Avalonia.Automation.AutomationProperties.GetName(settings) == title,
                $"The installed settings view must follow the application language ({language}).");
            Check(settings.GetVisualDescendants().OfType<ComboBox>().All(picker =>
                    !string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(picker))),
                "Terminal preferences require accessible labels.");
            var retry = settings.GetVisualDescendants().OfType<Button>().Single(button => button.Command == modelWithStore.RetrySaveCommand);
            var point = retry.TranslatePoint(default, host)!.Value;
            Check(retry.IsEffectivelyVisible && point.X >= 0 && point.Y >= 0 && point.Y + retry.Bounds.Height <= 351,
                "Retry is unreachable in a compact settings window.");
            Check(Avalonia.Automation.AutomationProperties.GetName(addTab) == addLabel,
                $"The workspace tab controls must follow the application language ({language}).");
        }
        modelWithStore.RetrySaveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(store.Revisions.SequenceEqual([7L, 8L, 8L]), "Retry must retain the revision of the failed edit.");
        Check(!modelWithStore.SaveFailed && store.Writes.Count == 3 && store.Writes.Last().FontSize == 24,
            "Retry did not save the retained appearance.");
        shellSettings.Language = originalLanguage;
        host.Close();
        Dispatcher.UIThread.RunJobs();
        var path = Path.Combine(Path.GetTempPath(), "relaxkon-vt-" + Guid.NewGuid() + ".json");
        try
        {
            var preferences = new RelaxKonOS.Client.Services.DesktopDevicePreferences(path);
            var model = CreateModel(devicePreferences: new ExternalTerminalDevicePreferences(preferences));
            Check(model.VtEngines.SequenceEqual(new[] { "Auto", "Managed", "Native" }), "All VT modes are selectable");
            model.VtEngine = "Native";
            var reloaded = new RelaxKonOS.Client.Services.DesktopDevicePreferences(path);
            Check(reloaded.Value.TerminalVtEngine == "Native", "VT preference survives device settings reload");
            Check(CreateModel(devicePreferences: new ExternalTerminalDevicePreferences(reloaded)).VtEngine == "Native",
                "New terminal reads the saved VT preference");
        }
        finally { File.Delete(path); }
        Console.WriteLine("Terminal VT selection and persistence checks passed.");
    }

    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

}

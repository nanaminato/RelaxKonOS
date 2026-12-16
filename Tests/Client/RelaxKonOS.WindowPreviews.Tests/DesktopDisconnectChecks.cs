using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Automation;
using Avalonia.VisualTree;
using System.Reflection;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.SystemUi;
using RelaxKonOS.Client.Services.WindowLayout;
using RelaxKonOS.Client.Views;
using RelaxKonOS.Core.Primitives;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.WindowManager;

static class DesktopDisconnectChecks
{
    public static void Run(ShellSettings settings)
    {
        var previous = RelaxKonOS.Client.App.Services;
        try
        {
            CheckLayoutSessions();
            RunCase(settings, ssh: true, throwNotification: false);
            RunCase(settings, ssh: true, throwNotification: true);
            RunCase(settings, ssh: false, throwNotification: false);
            RunCase(settings, ssh: false, throwNotification: false, stallSave: true);
            RunCase(settings, ssh: false, throwNotification: false, stallSave: true, popup: PopupKind.TaskMenu);
            RunCase(settings, ssh: false, throwNotification: false, stallSave: true, popup: PopupKind.Sound);
        }
        finally { SetServices(previous); }
    }

    private enum PopupKind { None, TaskMenu, Sound }

    private static void RunCase(ShellSettings settings, bool ssh, bool throwNotification, bool stallSave = false, PopupKind popup = PopupKind.None)
    {
        var sshSession = new SshDesktopSession(null!, new RelaxKonOS.Client.Services.ShellSettings(null!));
        if (ssh)
            typeof(SshDesktopSession).GetProperty(nameof(SshDesktopSession.Endpoint))!.SetValue(
                sshSession, ServerCenterSshEndpoint.Create("localhost", 22, "test"));
        if (throwNotification)
            sshSession.Disconnected += (_, _) => throw new InvalidOperationException("Notification failed");
        var auth = DispatchProxy.Create<IAuthSession, DisconnectSessionProxy>();
        var identity = (DisconnectSessionProxy)auth;
        var client = new FailingLayoutClient(stallSave);
        using var layouts = new WindowLayoutStore(auth, client, sshSession);
        layouts.RecordSize("test", new Size(800, 600));
        var manager = new WindowManager();
        using var overview = new WindowOverviewController(manager);
        using var coordinator = new SystemUiCoordinator(manager, overview);
        using var provider = new ServiceCollection()
            .AddSingleton(new LocalizationService(settings, sshSession))
            .AddSingleton(new DesktopDevicePreferences(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "desktop-device.json")))
            .AddSingleton<RelaxKonOS.AppSDK.IAppActivationDiagnostics, UriSchemeRoutingDiagnostics>()
            .AddSingleton<DesktopNotificationService>()
            .AddSingleton(sshSession)
            .AddSingleton(auth)
            .AddSingleton(coordinator)
            // An SSH disconnect must not even resolve the workspace persistence service.
            .AddSingleton<WindowLayoutStore>(_ => ssh
                ? throw new InvalidOperationException("SSH has no workspace layout") : layouts)
            .BuildServiceProvider();
        SetServices(provider);
        var window = new MainWindow();
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show();
        try
        {
            var loading = window.FindControl<Border>("DesktopLoadingOverlay")!.GetVisualDescendants().OfType<ProgressBar>().Single();
            if (AutomationProperties.GetName(loading) != provider.GetRequiredService<LocalizationService>()
                    .Get("shell.desktop_loading.title", "Getting your desktop ready"))
                throw new Exception("Startup progress must announce desktop preparation.");
            var status = window.FindControl<TextBlock>("DisconnectStatus")!;
            var overlay = window.FindControl<Border>("DisconnectingOverlay")!;
            var menu = new ContextMenu { Items = { new MenuItem { Header = "Open" } } };
            var flyout = new Flyout { Content = new Button { Content = "Sound" } };
            if (!stallSave && !throwNotification)
            {
                var surface = new Canvas { Width = 800, Height = 600 };
                manager.Attach(surface);
                var shell = window.FindControl<ContentControl>("ShellHost")!;
                shell.Content = surface;
                var editor = manager.Create(new WindowCreateOptions(new RelaxKonOS.Core.Applications.AppId("preview.draft"),
                    "Draft", new TextBox { Text = "keep this" }));
                var responses = new Queue<TaskCompletionSource<bool>>();
                editor.CanCloseAsync = () =>
                {
                    var response = new TaskCompletionSource<bool>();
                    responses.Enqueue(response);
                    return response.Task;
                };
                void Click(string name) => window.FindControl<Button>(name)!.RaiseEvent(
                    new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                foreach (var button in new[] { "CloseButton", "DisconnectButton" })
                {
                    Click(button);
                    Click(button == "CloseButton" ? "DisconnectButton" : "CloseButton");
                    if (responses.Count != 1 || overlay.IsVisible || !shell.IsEnabled)
                        throw new Exception("Close and disconnect must share one interactive review.");
                    responses.Dequeue().SetResult(false);
                    Dispatcher.UIThread.RunJobs();
                    if (closed || overlay.IsVisible || !shell.IsEnabled || client.SaveCalls != 0 ||
                        identity.LogoutCalls != 0 || sshSession.IsConnected != ssh || manager.Windows.Single() != editor)
                        throw new Exception($"Cancelling {button} changed the desktop or session.");
                }
                editor.CanCloseAsync = () => Task.FromResult(true);
                Console.WriteLine($"PASS: Both desktop exit actions retain drafts and session on cancel, ssh={ssh}.");
            }
            if (stallSave) window.FindControl<Button>("DisconnectButton")!.Focus();
            if (popup != PopupKind.None)
            {
                var task = new Button { Content = "Task", ContextMenu = menu };
                window.FindControl<ContentControl>("ShellHost")!.Content = task;
                Dispatcher.UIThread.RunJobs();
                task.Focus();
                if (popup == PopupKind.Sound)
                {
                    task.Flyout = flyout;
                    flyout.ShowAt(task);
                }
                else menu.Open(task);
                Dispatcher.UIThread.RunJobs();
                if (!(popup == PopupKind.Sound ? flyout.IsOpen : menu.IsOpen)) throw new Exception("Expected an open desktop popup before disconnect.");
            }
            if (stallSave || throwNotification)
            {
                manager.Attach(new Canvas { Width = 800, Height = 600 });
                manager.Create(new WindowCreateOptions(new RelaxKonOS.Core.Applications.AppId("preview.tests"),
                    "Session window", new TextBox()));
                if (!coordinator.ShowOverview() || !coordinator.IsOverviewVisible)
                    throw new Exception("Expected an open overview before disconnect.");
                Dispatcher.UIThread.RunJobs();
                foreach (var (key, physical) in new[] { (Key.Space, PhysicalKey.Space), (Key.Enter, PhysicalKey.Enter) })
                {
                    window.KeyPress(key, RawInputModifiers.Control, physical, null);
                    window.KeyPress(key, RawInputModifiers.None, physical, null);
                    window.KeyRelease(key, RawInputModifiers.None, physical, null);
                    if (!coordinator.IsOverviewVisible)
                        throw new Exception($"Releasing Ctrl before {key} activated the highlighted window.");
                    window.KeyPress(key, RawInputModifiers.None, physical, null);
                    window.KeyRelease(key, RawInputModifiers.None, physical, null);
                    if (coordinator.IsOverviewVisible || !coordinator.ShowOverview())
                        throw new Exception($"A new {key} press did not activate the window after key release.");
                    Dispatcher.UIThread.RunJobs();
                }
            }
            var disconnect = (Task)typeof(MainWindow).GetMethod("DisconnectAsync",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!;
            if (coordinator.IsOverviewVisible)
                throw new Exception("Disconnect left the previous workspace overview open.");
            if (stallSave && (!overlay.IsFocused || status.Text != provider.GetRequiredService<LocalizationService>()
                    .Get("shell.connection.disconnecting.saving", "Saving desktop layout…")))
                throw new Exception("Pending layout save must take focus and announce its current stage.");
            if (stallSave)
            {
                Dispatcher.UIThread.RunJobs();
                if (flyout.IsOpen) throw new Exception("Sound flyout remained open during sign-out.");
                if (menu.IsOpen) throw new Exception("Task menu remained open during sign-out.");
                window.KeyPress(Key.Tab, RawInputModifiers.Meta, PhysicalKey.Tab, null);
                window.KeyRelease(Key.Tab, RawInputModifiers.Meta, PhysicalKey.Tab, null);
                Dispatcher.UIThread.RunJobs();
                if (coordinator.IsOverviewVisible)
                    throw new Exception("Win+Tab reopened the workspace during sign-out.");
                var disconnectButton = window.FindControl<Button>("DisconnectButton")!;
                var progress = overlay.GetVisualDescendants().OfType<ProgressBar>().Single();
                if (disconnectButton.IsEffectivelyEnabled || disconnectButton.Focus() || !overlay.IsFocused ||
                    window.FindControl<Grid>("Root")!.IsEffectivelyEnabled ||
                    !progress.IsEffectivelyEnabled || AutomationProperties.GetName(progress) != status.Text)
                    throw new Exception("Pending sign-out must isolate desktop actions and expose progress.");
            }
            var deadline = DateTime.UtcNow.AddSeconds(8);
            while (!disconnect.IsCompleted && DateTime.UtcNow < deadline)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(10);
            }
            if (!disconnect.IsCompleted) throw new Exception("Desktop disconnect did not finish.");
            disconnect.GetAwaiter().GetResult();
            if (ssh && overlay.IsVisible)
                throw new Exception("SSH disconnect must skip the workspace save prompt.");
            if (!ssh && status.Text != provider.GetRequiredService<LocalizationService>()
                    .Get("shell.connection.disconnecting.signout", "Signing out…"))
                throw new Exception("Sign-out still reports a pending layout save.");
            if (!ssh && AutomationProperties.GetName(overlay.GetVisualDescendants().OfType<ProgressBar>().Single()) != status.Text)
                throw new Exception("Accessible progress did not advance to sign-out.");
            if (ssh && (!closed || sshSession.IsConnected || identity.LogoutCalls != 0))
                throw new Exception("SSH desktop did not close independently of workspace persistence.");
            if (!ssh && (identity.LogoutCalls != 1 || client.SaveCalls != 1))
                throw new Exception("A failed layout save prevented logout.");
            Console.WriteLine($"PASS: Desktop disconnect: ssh={ssh}, notificationFailure={throwNotification}, stalledSave={stallSave}, popup={popup}");
        }
        finally { if (!closed) window.Close(); }
    }

    private static void SetServices(IServiceProvider services) =>
        typeof(RelaxKonOS.Client.App).GetProperty(nameof(RelaxKonOS.Client.App.Services))!.SetValue(null, services);

    private static void CheckLayoutSessions()
    {
        var auth = DispatchProxy.Create<IAuthSession, DisconnectSessionProxy>();
        var identity = (DisconnectSessionProxy)auth;
        var client = new LayoutProbe();
        var ssh = new SshDesktopSession(null!, new ShellSettings(null!));
        using var layouts = new WindowLayoutStore(auth, client, ssh);
        layouts.RecordSize("old", new Size(500, 400));
        layouts.FlushAsync().GetAwaiter().GetResult();
        if (client.Writes.Count != 0) throw new Exception("Layout was written before a successful read.");
        identity.ReplaceLogin();
        client.Reads[0].SetResult(new(new([new("late", 600, 400)]), 5, 5));
        layouts.RecordSize("editor", new Size(700, 500));
        client.Reads[1].SetResult(new(new([new("editor", 300, 300), new("other", 500, 500)]), 7, 6));
        Dispatcher.UIThread.RunJobs();
        if (layouts.GetSize("old") != null || layouts.GetSize("late") != null || layouts.GetSize("editor")?.Width != 700)
            throw new Exception("A delayed read crossed logins or overwrote a resize.");
        var pending = layouts.FlushAsync();
        if (client.Writes.Single() is not { ExpectedRevision: 7, Value.Windows.Count: 2 })
            throw new Exception("Layout write lost the observed revision or unmodified keys.");
        identity.ReplaceLogin();
        client.Reads[2].SetResult(new(new([]), 11, 11));
        layouts.RecordSize("new", new Size(600, 500));
        client.Reply.SetResult(new(new([]), 8, null));
        Dispatcher.UIThread.RunJobs();
        pending.GetAwaiter().GetResult();
        client.Reply = new();
        client.Reply.SetException(new HttpRequestException("Conflict", null, System.Net.HttpStatusCode.Conflict));
        try { layouts.FlushAsync().GetAwaiter().GetResult(); throw new Exception("Missing conflict."); }
        catch (HttpRequestException) { }
        layouts.FlushAsync().GetAwaiter().GetResult();
        if (client.Writes.Count != 2 || client.Writes[1].ExpectedRevision != 11 ||
            client.Writes[1].Value.Windows.Single().Key != "new" || layouts.GetSize("new") is null)
            throw new Exception("Stale acknowledgement, conflict replay or discarded layout draft.");
        identity.ReplaceLogin();
        client.Reads[3].SetException(new IOException("Unavailable"));
        Dispatcher.UIThread.RunJobs();
        layouts.RecordSize("unsynced", new Size(600, 500));
        layouts.FlushAsync().GetAwaiter().GetResult();
        if (client.Writes.Count != 2) throw new Exception("Failed GET became a default revision.");
        Console.WriteLine("PASS: Layout read/write isolation, in-flight resize, conflict and failed baseline.");
    }

    private sealed class LayoutProbe : IWindowLayoutClient
    {
        public List<TaskCompletionSource<WorkspaceSettingsSnapshot<WorkspaceWindowLayoutDto>>> Reads { get; } = [];
        public List<WorkspaceSettingsUpdate<WorkspaceWindowLayoutDto>> Writes { get; } = [];
        public TaskCompletionSource<WorkspaceSettingsSnapshot<WorkspaceWindowLayoutDto>> Reply = new();
        public Task<WorkspaceSettingsSnapshot<WorkspaceWindowLayoutDto>> GetAsync(string url, string token,
            Guid workspace, CancellationToken ct = default)
        {
            Reads.Add(new());
            return Reads[^1].Task;
        }

        public Task<WorkspaceSettingsSnapshot<WorkspaceWindowLayoutDto>> SaveAsync(string url, string token,
            Guid workspace, WorkspaceSettingsUpdate<WorkspaceWindowLayoutDto> update, CancellationToken ct = default)
        {
            Writes.Add(update);
            return Reply.Task;
        }
    }

    private sealed class FailingLayoutClient(bool stall) : IWindowLayoutClient
    {
        public int SaveCalls { get; private set; }
        public Task<WorkspaceSettingsSnapshot<WorkspaceWindowLayoutDto>> GetAsync(string url, string token, Guid workspace, CancellationToken ct = default)
            => Task.FromResult(new WorkspaceSettingsSnapshot<WorkspaceWindowLayoutDto>(new([]), 0, null));
        public async Task<WorkspaceSettingsSnapshot<WorkspaceWindowLayoutDto>> SaveAsync(string url, string token, Guid workspace,
            WorkspaceSettingsUpdate<WorkspaceWindowLayoutDto> layouts, CancellationToken ct = default)
        {
            SaveCalls++;
            if (stall) await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("Layout save failed");
        }
    }
}

public class DisconnectSessionProxy : DispatchProxy
{
    public int LogoutCalls { get; private set; }
    private readonly WorkspaceDto _workspace = new(Guid.NewGuid(), Guid.NewGuid(), "test",
        WorkspaceState.Running, DateTimeOffset.UtcNow, null);
    private Guid _login = Guid.NewGuid();
    private readonly Guid _device = Guid.NewGuid();
    private EventHandler<AuthSessionStateChangedEventArgs>? _changed;
    public void ReplaceLogin()
    {
        _login = Guid.NewGuid();
        _changed?.Invoke(this, new AuthSessionStateChangedEventArgs(AuthSessionState.Authenticated));
    }
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method!.Name)
        {
            case "get_State": return AuthSessionState.Authenticated;
            case "get_EffectiveBaseUrl": return "http://localhost/";
            case "get_Tokens": return new AuthTokens("access", "refresh", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));
            case "get_CurrentWorkspace": return _workspace;
            case "get_ServiceId": return "test-service";
            case "get_CurrentSession": return new SessionDto(_login, _workspace.Id, _device, default, default,
                SessionStatus.Active, _workspace.UserId, "test", default);
            case "add_StateChanged": _changed += (EventHandler<AuthSessionStateChangedEventArgs>)args![0]!; return null;
            case "remove_StateChanged": _changed -= (EventHandler<AuthSessionStateChangedEventArgs>)args![0]!; return null;
            case "LogoutAsync": LogoutCalls++; return Task.CompletedTask;
            default: throw new NotSupportedException(method.Name);
        }
    }
}

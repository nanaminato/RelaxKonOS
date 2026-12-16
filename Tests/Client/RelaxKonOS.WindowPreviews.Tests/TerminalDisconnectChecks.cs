using System.Collections.Concurrent;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RelaxKonOS.App.Terminal;
using RelaxKonOS.Client.Apps.Terminal;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Protocol.Hubs;

internal static class TerminalDisconnectChecks
{
    public static void Run()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSignalR();
        var received = new ConcurrentQueue<(string Connection, string Text)>();
        builder.Services.AddSingleton(received);
        var registry = new Registry();
        builder.Services.AddSingleton(registry);
        var app = builder.Build();
        app.MapHub<LoopbackHub>("/hubs/terminals");
        var window = new Window { Width = 560, Height = 340 };
        try
        {
            Task.Run(() => app.StartAsync()).GetAwaiter().GetResult();
            var auth = DispatchProxy.Create<IAuthSession, LoopbackAuth>();
            ((LoopbackAuth)(object)auth).ServiceId = app.Urls.Single();
            var memory = new UsageMemoryStore(Path.Combine(AppContext.BaseDirectory, "preview-qa", "terminal-loopback.json"));
            var terminal = new ExternalTerminal(new ExternalServerConnection(memory.Capture(auth)),
                new SshDesktopSession(null!, new ShellSettings(null!)), null);
            var model = new TerminalViewModel(null, terminal);
            window.Content = new TerminalView { DataContext = model };
            window.Show();
            WaitFor(() => model.CanPaste, "start: " + model.StatusText);
            var first = (BuiltInTerminalSurface)model.Surface!;
            var menu = first.View.ContextMenu!;
            var paste = (MenuItem)menu.Items[1]!;
            if (!paste.IsEnabled) throw new Exception("Live paste is disabled.");
            var input = first.Control.TerminalSessionService;
            input.SendInput("disconnect");
            WaitFor(() => !model.CanPaste && !model.HasLiveSession, "disconnect");
            if (model.HasExited || paste.IsEnabled || received.Count(entry => entry.Text != "detached") != 1)
                throw new Exception("Transport loss did not disable paste and retain the disconnected tab.");
            input.SendInput("late");
            window.Content = null;
            Dispatcher.UIThread.RunJobs();
            window.Content = new TerminalView { DataContext = model };
            WaitFor(() => model.CanPaste, "replacement");
            var second = (BuiltInTerminalSurface)model.Surface!;
            if (registry.Starts != 1 || registry.Attachments != 1)
                throw new Exception("Reconnect spawned a replacement PTY instead of attaching.");
            if (ReferenceEquals(first, second)) throw new Exception("Reused the disconnected surface.");
            input.SendInput("stale");
            second.Control.TerminalSessionService.SendInput("current");
            WaitFor(() => received.Any(entry => entry.Text == "current"), "replacement input");
            var messages = received.Where(entry => entry.Text != "detached").ToArray();
            if (messages.Length != 2 || messages[0].Text != "disconnect" || messages[0].Connection == messages[1].Connection)
                throw new Exception("Input crossed connection boundaries.");
            var secondPaste = (MenuItem)second.View.ContextMenu!.Items[1]!;
            var session = (LoopbackAuth)(object)auth;
            session.ServiceId = "https://replacement.invalid";
            session.NotifyStateChanged();
            Dispatcher.UIThread.RunJobs();
            if (model.CanPaste || secondPaste.IsEnabled || model.HasLiveSession || model.HasExited)
                throw new Exception("Expired credentials left paste available on the connected terminal.");
            second.Control.TerminalSessionService.SendInput("expired");
            WaitFor(() => received.Any(entry => entry.Connection == messages[1].Connection && entry.Text == "detached"),
                "expired connection detach");
            if (received.Any(entry => entry.Text is "kill" or "expired"))
                throw new Exception("Invalidation sent input or terminated the remote session.");
            registry.Exists = false;
            var stale = new SignalRTransportOptions(app.Urls.Single() + "/hubs/terminals",
                new RoyalTerminal.Terminal.TerminalSessionDimensions(80, 24, 800, 480), sessionId: "previous");
            using var transport = new SignalRTerminalTransport(stale);
            var restore = Task.Run(async () => await transport.StartAsync(stale, default));
            WaitFor(() => restore.IsCompleted, "stale restore");
            if (restore.Exception?.GetBaseException().Message != "terminal.session_not_found"
                || registry.Starts != 1 || registry.Attachments != 1 || transport.IsRunning)
                throw new Exception("A missing PTY was silently replaced during restore.");
            Console.WriteLine("PASS: a disconnected tab restores the exact PTY and a missing PTY never starts a shell.");
            Console.WriteLine("PASS: invalidation disables paste and detaches without terminating the remote session.");
            Console.WriteLine("PASS: loopback SignalR disconnect disables paste and isolates delayed input from the new surface.");
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
            Task.Run(async () => await app.DisposeAsync()).GetAwaiter().GetResult();
        }
    }

    private static void WaitFor(Func<bool> ready, string stage)
    {
        var timeout = DateTime.UtcNow.AddSeconds(8);
        while (!ready() && DateTime.UtcNow < timeout) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        if (!ready()) throw new TimeoutException("Terminal loopback " + stage);
    }

    public class LoopbackAuth : EventAlertsAuthFixture
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method?.Name == nameof(IAuthSession.GetAccessTokenAsync) ? Task.FromResult<string?>(null) : base.Invoke(method, args);
    }

    public sealed class Registry
    {
        public int Starts, Attachments;
        public volatile bool Exists;
    }

    public sealed class LoopbackHub(ConcurrentQueue<(string Connection, string Text)> received, Registry registry) : Hub
    {
        public AttachTerminalResponse Start(StartTerminalRequest request, string? sessionId)
        {
            Interlocked.Increment(ref registry.Starts);
            registry.Exists = true;
            return new("previous", true);
        }
        public List<TerminalSessionInfo> ListSessions() =>
            registry.Exists ? [new("previous", DateTimeOffset.UtcNow, false, false)] : [];
        public AttachTerminalResponse AttachExisting(string id)
        {
            if (!registry.Exists || id != "previous") throw new HubException("terminal.session_not_found");
            Interlocked.Increment(ref registry.Attachments);
            return new(id, false);
        }
        public void Input(byte[] input)
        {
            var text = System.Text.Encoding.UTF8.GetString(input);
            received.Enqueue((Context.ConnectionId, text));
            if (text == "disconnect") Context.Abort();
        }
        public void Resize(int columns, int rows, int width, int height) { }
        public void CloseSession(string id) => received.Enqueue((Context.ConnectionId, "kill"));
        public override Task OnDisconnectedAsync(Exception? exception)
        {
            received.Enqueue((Context.ConnectionId, "detached"));
            return base.OnDisconnectedAsync(exception);
        }
    }
}

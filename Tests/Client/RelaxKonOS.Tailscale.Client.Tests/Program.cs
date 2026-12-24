using RelaxKonOS.Protocol.Common;
using RelaxKonOS.App.Tailscale;
using RelaxKonOS.App.Tailscale.Views;
using ITailscaleOperationReferences = RelaxKonOS.AppSDK.ITailscaleOperationReferences;
using HostSettingsConnection = RelaxKonOS.AppSDK.HostSettingsConnection;
using IServerTailscale = RelaxKonOS.AppSDK.IServerTailscale;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Client.Apps.Tailscale;

using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.HostSettings;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.Theming;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tailscale;

AppBuilder.Configure<TestApp>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
using var appearance = new AppearanceService(Application.Current!, new SystemStyleRegistry());
var settings = new ShellSettings(appearance) { Language = "en-US" };
var language = new LocalizationService(settings, new SshDesktopSession(null!, new ShellSettings(null!)));
using var services = new ServiceCollection().AddSingleton(language).BuildServiceProvider();
typeof(RelaxKonOS.Client.App).GetProperty(nameof(RelaxKonOS.Client.App.Services))!.SetValue(null, services);
SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext());
var work = RunChecksAsync();
var deadline = DateTime.UtcNow.AddSeconds(90);
while (!work.IsCompleted && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }
if (!work.IsCompleted) throw new TimeoutException("Tailscale desktop checks timed out");
work.GetAwaiter().GetResult();

async Task RunChecksAsync()
{
var checks = 0;
void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }
var text = new TailscaleText(language, (key, fallback) => TailscaleLocalization.Resolve(language, key, fallback));
await ScopedRecoveryChecks.RunAsync(text, Check);
await ScopedWorkspaceChecks.RunAsync(text, Check);
var emptyPreferences = new TailscalePreferences(true, false, false, null, false, false, false, false);
var emptyEditor = new TailscalePreferencesEditor(emptyPreferences, [], "linux", false, text);
Check(emptyEditor.NoCandidates && !emptyEditor.PeersRestricted, "authorized empty exit-node list is not a permission failure");
var restrictedEditor = new TailscalePreferencesEditor(emptyPreferences, [], "linux", true, text);
Check(!restrictedEditor.NoCandidates && restrictedEditor.PeersRestricted, "restricted exit-node list has a distinct explanation");
Check(new TailscalePackageApp().Manifest.IconPath?.EndsWith("/tailscale.png") == true, "Tailscale uses a packaged application icon");

var folder = Directory.CreateTempSubdirectory("relaxkonos-tailscale-client-");
try
{
    Check(new TailscalePackageApp().Manifest.Permissions.Contains(RelaxKonOS.Core.Applications.AppPermissions.ServerComponentsRead), "launch dependency inspection permission is declared");
    var client = new FakeClient();
    var broker = new Broker();
    var store = new TailscaleOperationReferences(Path.Combine(folder.FullName, "refs.json"));
    client.Broker = broker;
    var model = new TailscaleViewModel(client, language, text.Get);
    await model.ActivateAsync();
    Check(model.Peers.Count == 1 && client.StatusReads == 1 && broker.Calls == 0, "launch only observes status");
    var original = client.Connection;
    client.WithExitNodePeer = true;
    await model.AutoRefreshOnceAsync();
    Check(model.Peers.Count == 2 && model.Peers.Any(peer => peer.CanBeExitNode), "refresh includes exit candidates");
    model.SelectedPeer = model.Peers[0];
    client.Network = "changed.ts.net";
    await model.AutoRefreshOnceAsync();
    Check(!model.SelectedPeerVisible, "never keep a selection across network changes");
    client.StatusError = true;
    await model.AutoRefreshOnceAsync();
    Check(!model.HasStatus && model.Peers.Count == 0, "a failed observation clears node identities");
    client.StatusError = false;
    await model.RefreshAsync();
    client.SwitchHost();
    Dispatcher.UIThread.RunJobs();
    Check(model.Target == client.Connection.ServiceId && !model.SelectedPeerVisible, "new host discards prior selection");
    model.Deactivate();
    // Finite, de-duplicated references contain no operation results.
    for (var i = 0; i < 35; i++) store.Remember(original, Guid.NewGuid());
    Check(store.Read(original).Count == 30, "reference retention bounded");
    var last = store.Read(original)[0]; store.Remember(original, last);
    Check(store.Read(original).Count == 30 && store.Read(original)[0] == last, "reference duplicate does not grow history");
    Check(!File.ReadAllText(Path.Combine(folder.FullName, "refs.json")).Contains("Applied"), "outcomes never stored locally");

    // Device identities stay grant-gated, but the page grants itself only after an explicit action.
    var peersClient = new FakeClient { Restricted = true };
    var peersBroker = new Broker();
    peersClient.Broker = peersBroker;
    var peers = new TailscaleViewModel(peersClient, language, text.Get);
    await peers.ActivateAsync();
    Check(peers.PeersRestricted && peers.CanAuthorizePeers, "restricted device list offers explicit authorization");
    peersClient.Restricted = false;
    await peers.AuthorizePeersAsync();
    Check(peersBroker.GrantCalls == 1 && peersBroker.Capability == HostElevationCapability.HostNetworkChange
        && peersBroker.Target == TailscaleAccess.Resource && !peers.PeersRestricted
        && peers.StatusText == text.Get("tailscale.authorization_granted", ""), "authorization refreshes the device list");
    peers.PeerFilter = "no-such-device";
    Check(peers.FilteredPeers.Count == 0 && peers.NoMatchingPeers, "device filter hides non-matches");
    peers.PeerFilter = "host";
    Check(peers.FilteredPeers.Count == 1, "device filter matches the host name");
    peers.Deactivate();

    checks += await TransportChecks.RunAsync();
    // Render the actual workspace pages and fixed-footer dialogs in every shipped language.
    var output = Path.Combine(System.AppContext.BaseDirectory, "layout-qa"); Directory.CreateDirectory(output);
    foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
    {
        settings.Language = culture;
        Check(language.Get("application.relaxkonos.tailscale.display_name", "") == (culture switch { "zh-CN" => "Tailscale 管理器", "ja-JP" => "Tailscale マネージャー", _ => "Tailscale Manager" }), "localized launch guard application name");
        settings.Appearance = settings.Appearance with { Mode = RelaxKonOS.Protocol.Desktop.ThemeKind.Light }; Dispatcher.UIThread.RunJobs();
        var layoutClient = new FakeClient();
        var layout = new TailscaleViewModel(layoutClient, language, text.Get);
        var workspace = new TailscaleWorkspace(layout)
        {
            CreateNativeObservation = () =>
            {
                var capability = System.Reflection.DispatchProxy.Create<RelaxKonOS.AppSDK.IServerTailscaleObservation, ScopedWorkspaceChecks>();
                return new TailscaleObservationView { DataContext = new TailscaleObservationViewModel(capability, text,
                    layoutClient.Connection, store, store, () => true, _ => Task.FromResult(false),
                    (_, _, _) => Task.FromResult<TailscalePreferences?>(null)) };
            }
        };
        var window = new Window { Content = workspace, Width = 980, Height = 640 }; window.Show(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        var oldText = layout.StatusText; var oldPeer = layout.Peers[0].Status; var reads = layoutClient.StatusReads;
        layout.SelectedPeer = layout.Peers[0];
        settings.Language = culture == "en-US" ? "zh-CN" : "en-US"; Dispatcher.UIThread.RunJobs();
        Check(layout.StatusText != oldText && layout.Peers[0].Status != oldPeer && layoutClient.StatusReads == reads, "live language switch does not reload host");
        settings.Language = culture; Dispatcher.UIThread.RunJobs();
        foreach (var width in new[] { 980, 540 })
        foreach (var page in new[] { "Devices", "Native" })
        {
            window.Width = width;
            var button = workspace.FindControl<Button>(page)!;
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var content = workspace.FindControl<ContentControl>("Page")!;
            if (page == "Native")
                Check(content.Content is TailscaleObservationView { DataContext: TailscaleObservationViewModel review } &&
                    layout.IsConnected && review.State.Length > 0, "review and header share the same fresh node");
            Check(content.Bounds.Width > 200 && content.Bounds.Height > 200, "elastic page " + culture + width + page);
            Check(!workspace.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text?.Contains("[missing:") == true), "localized workspace " + culture + page);
            if (page == "Devices")
            {
                var grid = workspace.GetVisualDescendants().OfType<DataGrid>().Single();
                Check(grid.CanUserResizeColumns, "resizable device columns");
                grid.SelectedItem = layout.Peers[0];
                Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                Check(layout.SelectedPeerVisible, "selected device details are visible");
            }
            using var image = new RenderTargetBitmap(new PixelSize(width, 640)); image.Render(window);
            image.Save(Path.Combine(output, culture + "-" + width + "-" + page + ".png"), new PngBitmapEncoderOptions());
        }
        settings.Appearance = settings.Appearance with { Mode = RelaxKonOS.Protocol.Desktop.ThemeKind.Dark }; Dispatcher.UIThread.RunJobs();
        workspace.FindControl<Button>("Native")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
        Check(window.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark, "workspace follows dark theme");
        using (var dark = new RenderTargetBitmap(new PixelSize(540,640))) { dark.Render(window); dark.Save(Path.Combine(output, culture + "-dark-Control.png"), new PngBitmapEncoderOptions()); }
        window.Close(); Dispatcher.UIThread.RunJobs();
        var dialogIndex = 0;
        foreach (var dialog in new Control[] {
            new TailscalePreferencesDialog(layoutClient.Control.Preferences!, [], "windows", false, text, _ => { }),
            new TailscaleAboutDialog(new TailscaleAboutText(text, "0.2.0", "test-host", "1.test", "host", "example.ts.net", "owner@example.com"), () => { }),
        })
        {
            var host = new Window { Content = dialog, Width = 560, Height = 600 }; host.Show(); Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var buttons = dialog.GetVisualDescendants().OfType<Button>().ToArray();
            Check(buttons.All(button => button.TranslatePoint(default, dialog) is { } point && point.Y >= 0 && point.Y + button.Bounds.Height <= dialog.Bounds.Height + 1), "dialog buttons visible " + culture);
            using var image = new RenderTargetBitmap(new PixelSize(560,600)); image.Render(host); image.Save(Path.Combine(output, culture + "-" + dialog.GetType().Name + "-" + dialogIndex++ + ".png"), new PngBitmapEncoderOptions());
            host.Close(); Dispatcher.UIThread.RunJobs();
        }
    }
    Console.WriteLine($"{checks} Tailscale desktop behavior/transport/layout checks passed.");
    Console.WriteLine("Previews: " + output);
}
finally { folder.Delete(true); }

}

public sealed class TestApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://Avalonia.Controls.DataGrid/")) { Source = new Uri("avares://Avalonia.Controls.DataGrid/Themes/Fluent.xaml") });
        Styles.Add(new StyleInclude(new Uri("avares://RelaxKonOS.UI/")) { Source = new Uri("avares://RelaxKonOS.UI/Themes/RelaxKonOSTheme.axaml") });
    }
}
sealed class Broker : IHostElevationBroker
{
    public int Calls; public int GrantCalls; public bool GrantResult = true;
    public HostElevationCapability Capability; public string? Target;
    public Task<T> ExecuteAsync<T>(HostElevationCapability capability, string target, Func<Task<T>> operation, CancellationToken cancellationToken = default)
    { Calls++; Capability = capability; Target = target; return operation(); }
    public Task<bool> RequestGrantAsync(HostElevationCapability capability, string target, CancellationToken cancellationToken = default)
    { GrantCalls++; Capability = capability; Target = target; return Task.FromResult(GrantResult); }
}
sealed class BrokenReferences : ITailscaleOperationReferences
{
    public IReadOnlyList<Guid> Read(HostSettingsConnection connection) => [];
    public void Remember(HostSettingsConnection connection, Guid operationId) => throw new IOException("private local path");
}
sealed class FakeClient : RelaxKonOS.AppSDK.IExternalTailscale
{
    internal Broker Broker { get; set; } = new();
    public RelaxKonOS.AppSDK.ITailscaleOperationReferences OperationReferences => throw new NotSupportedException();
    public RelaxKonOS.AppSDK.ITailscaleOperationReferences LoginReferences => throw new NotSupportedException();
    public Task<bool> RequestPeerAccessAsync(HostSettingsConnection connection, CancellationToken ct) =>
        Broker.RequestGrantAsync(HostElevationCapability.HostNetworkChange, TailscaleAccess.Resource, ct);
    public event EventHandler? SessionChanged;
    public HostSettingsConnection Connection = new("test-host", Guid.NewGuid(), Guid.NewGuid());
    public TailscaleControlSnapshot Control = new(new('A',64), false, true, true,
        Preferences: new(true, false, false, null, false, false, false, false), Platform: "windows");
    public int StatusReads;
    public bool Restricted, StatusError, WithExitNodePeer, LoggedOut;
    public string Network = "example.ts.net";
    public string? Backend;
    public void SwitchHost() { Connection = Connection with { ServiceId = Guid.NewGuid().ToString(), SessionId = Guid.NewGuid() }; SessionChanged?.Invoke(this,EventArgs.Empty); }
    public HostSettingsConnection CaptureConnection() => Connection;
    public bool IsCurrent(HostSettingsConnection connection) => connection == Connection;
    public Task<Observation<TailscaleNodeItem>> GetStatusAsync(HostSettingsConnection connection, CancellationToken ct)
    {
        StatusReads++;
        if (StatusError) throw new HttpRequestException("tailscale.unavailable");
        var self = new TailscalePeerDto("node", "host", "host.example", ["100.64.0.1"], true, false,
            Os: "linux", Tags: ["server"], KeyExpiry: DateTimeOffset.UtcNow.AddDays(60), Owner: "owner@example.com");
        var peers = WithExitNodePeer
            ? new[] { new TailscalePeerDto("exit", "gateway", "gateway.example", ["100.64.0.9"], true, false,
                Os: "linux", ExitNodeOption: true, Tags: ["exit"], Owner: "owner@example.com") }
            : [];
        var state = Backend == "NeedsMachineAuth" ? TailscaleNodeState.NeedsMachineAuth :
            LoggedOut ? TailscaleNodeState.NeedsLogin : Control.Connected ? TailscaleNodeState.Connected : TailscaleNodeState.Offline;
        var details = !Restricted && state is TailscaleNodeState.Connected or TailscaleNodeState.Offline;
        var node = new TailscaleNodeItem(state, TailscaleServiceState.Running, Restricted, null, "1.test",
            details ? self : null, details ? Network : null, details ? new("owner@example.com", "Owner Name") : null,
            details ? peers : null);
        node.OnDeserialized();
        return Task.FromResult(new Observation<TailscaleNodeItem>(ObservationSummary.Create(DateTimeOffset.UtcNow,
            [new("tailscale.status", ObservationSourceStatus.Succeeded, [])]), [node]));
    }
}

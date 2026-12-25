using RelaxKonOS.App.Settings.Views;
using HostSettingsConnection = RelaxKonOS.AppSDK.HostSettingsConnection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using RelaxKonOS.Client.Apps.Settings.ViewModels;
using RelaxKonOS.Client.Apps.Settings.Views.Pages;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.HostSettings;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Settings;
using System.Reflection;
using RelaxKonOS.Settings.Contracts;
using RelaxKonOS.Client.Apps.Docker;
using RelaxKonOS.Protocol.Docker;

internal static class HostNetworkChecks
{
    public static void Run(ShellSettings settings, LocalizationService localization)
    {
        var originalLanguage = settings.Language;
        var service = new NetworkService();
        using var vm = new HostNetworkEditorViewModel(service, DispatchProxy.Create<IAuthSession, LanguageSessionStub>(), localization);
        vm.ReloadAsync().GetAwaiter().GetResult();
        Check(vm.Adapters.Count == 2 && vm.SelectedAdapter!.Name == "Ethernet 2", "Remote adapters rendered");
        service.NativeAddress = "192.168.20.11";
        vm.ReloadAsync().GetAwaiter().GetResult();
        Check(vm.Address == service.NativeAddress && !vm.CanApply, "Native network changes must be observed without drafting.");
        service.FailRead = true;
        vm.ReloadAsync().GetAwaiter().GetResult();
        Check(vm.HasProblem && !vm.CanEdit && vm.Adapters.Count == 0 && vm.Address == "" && vm.DnsServers == "" &&
            service.Writes == 0 && service.ConfirmId == Guid.Empty, "Failed reads must clear stale network values without writes.");
        service.FailRead = false;
        service.NativeAddress = "192.168.20.10";
        vm.ReloadAsync().GetAwaiter().GetResult();
        vm.Dhcp = false; vm.Address = "invalid";
        vm.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(vm.HasProblem && service.Writes == 0, "Invalid address cannot reach remote service");
        vm.Address = "192.168.20.20";
        vm.RequestAuthorizationAsync = _ => Task.FromResult(false);
        vm.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(service.Writes == 0 && !vm.HasPendingConfirmation, "Cancelled authorization preserves form");
        vm.RequestAuthorizationAsync = _ => Task.FromResult(true);
        vm.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(service.Writes == 1 && vm.HasPendingConfirmation && !vm.CanEdit, "Applied change awaits connectivity confirmation");
        var pendingAdapter = vm.SelectedAdapter;
        vm.ReloadAsync().GetAwaiter().GetResult();
        Check(!vm.ReloadCommand.CanExecute(null) && !vm.SelectAdapterForNavigation(vm.Adapters[1]) &&
            vm.SelectedAdapter == pendingAdapter && service.Writes == 1, "Pending change allowed adapter switching or refresh.");
        vm.ConfirmCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(service.ConfirmId == service.Request!.OperationId && !vm.HasPendingConfirmation && vm.CanEdit, "Confirm uses the submitted operation");
        service.FailWrite = true;
        vm.Dhcp = false; vm.Address = "192.168.20.30";
        vm.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(vm.HasPendingConfirmation && vm.HasProblem && !vm.ApplyCommand.CanExecute(null), "Lost response retains operation without replay");
        vm.ConfirmCommand.ExecuteAsync(null).GetAwaiter().GetResult();

        CheckOverview(vm, localization, settings);
        var opened = false;
        vm.RequestOpenAdapter = () => opened = true;
        vm.OpenAdapter(vm.Adapters[0]);
        Check(opened, "Adapter card did not request a detail route");
        var view = new HostNetworkView { DataContext = vm };
        var scroll = new ScrollViewer { Content = view, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var window = new Window { Content = scroll, Width = 900, Height = 850 };
        var output = Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings");
        Directory.CreateDirectory(output);
        window.Show();
        try
        {
            foreach (var culture in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.Language = culture;
                Check(localization.Get("common.apply", "missing") != "missing", "Missing translated Apply label");
                foreach (var size in new[] { new PixelSize(900, 850), new PixelSize(320, 480) })
                {
                    window.Width = size.Width; window.Height = size.Height; scroll.Offset = default;
                    Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs();
                    Check(scroll.Extent.Width <= scroll.Viewport.Width + 1, "Remote network page requires horizontal scrolling");
                    using var frame = window.CaptureRenderedFrame() ?? throw new Exception("Network page did not render");
                    frame.Save(Path.Combine(output, $"remote-network-{culture}-{size.Width}.png"), PngBitmapEncoderOptions.Default);
                    view.IsAdapterDetailPage = true;
                    Dispatcher.UIThread.RunJobs();
                    Check(scroll.Extent.Width <= scroll.Viewport.Width + 1, "Adapter detail requires horizontal scrolling");
                    using var detailFrame = window.CaptureRenderedFrame() ?? throw new Exception("Network details did not render");
                    detailFrame.Save(Path.Combine(output, $"remote-network-detail-{culture}-{size.Width}.png"), PngBitmapEncoderOptions.Default);
                    vm.Dhcp = false;
                    void Invalid(string field)
                    {
                        var writes = service.Writes;
                        vm.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                        Dispatcher.UIThread.RunJobs();
                        var message = view.FindControl<TextBlock>(field + "Error")!;
                        Check(service.Writes == writes && vm.InvalidField == field &&
                            view.FindControl<TextBox>(field + "Input")!.IsFocused && message.IsEffectivelyVisible &&
                            message.Text == vm.Problem && !vm.Problem.StartsWith("settings."), $"Invalid {field} lacked localized focus.");
                    }
                    vm.Address = "bad"; Invalid("Address");
                    vm.Address = "192.168.20.25"; vm.PrefixLength = "33"; Invalid("PrefixLength");
                    vm.PrefixLength = "24"; vm.Gateway = "bad"; Invalid("Gateway");
                    vm.Gateway = ""; vm.AutomaticDns = false; vm.DnsServers = ""; Invalid("DnsServers");
                    vm.DnsServers = "192.168.20.1";
                    Check(!vm.HasProblem, "Correcting input retained the validation warning.");
                    vm.Dhcp = vm.AutomaticDns = true;
                    view.IsAdapterDetailPage = false;
                }
            }
            view.IsAdapterDetailPage = true;
            vm.Dhcp = false;
            vm.Address = "192.168.20.26";
            scroll.Offset = default;
            Dispatcher.UIThread.RunJobs();
            service.FailWrite = false;
            vm.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            var panel = view.FindControl<Border>("Confirmation")!;
            var y = panel.TranslatePoint(default, window)!.Value.Y;
            Check(panel.IsEffectivelyVisible && y >= 0 && y + panel.Bounds.Height <= window.Bounds.Height + 1,
                $"Confirmation was outside the viewport at {y}, height {panel.Bounds.Height}.");
            vm.ConfirmCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        }
        finally { window.Close(); settings.Language = originalLanguage; }
        Console.WriteLine("PASS: Remote adapters, invalid input, authorization cancellation, confirmation, uncertain-write no replay and three-language network previews.");
    }
    public class ProxyFixture : DispatchProxy
    {
        public int Writes;
        public bool Fail;
        private DockerProxySettingsDto _settings = new(false, DockerProxySource.Custom, "", "", "", true, true, false, false);
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case "get_ProxySession": return "session";
                case "ReviewProxyAsync":
                    Reviewed = (DockerProxyChange)args![0]!;
                    Id = Guid.NewGuid();
                    return Task.FromResult(new DockerProxyReview(Id, new string('B', 64),
                        DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 300, new string('C', 64)));
                case "ApplyProxyAsync":
                    var commit = (DockerChangeCommit<DockerProxyChange>)args![0]!;
                    Check(commit.Confirmed && commit.Review.OperationId == Id && commit.Review.Change == Reviewed,
                        "A different proxy change was committed.");
                    Writes++;
                    if (Fail) throw new IOException("offline");
                    _settings = commit.Review.Change.Settings!;
                    return Task.FromResult(new DockerChangeReceipt(Id, "verified", true, ""));
                case "GetProxyOperationAsync":
                    Check((Guid)args![0]! == Id, "Queried an unrelated receipt.");
                    Reads++;
                    return Task.FromResult(new DockerChangeReceipt(Id, "refused", false, "docker.resources.refused"));
                case "GetProxyStatusAsync":
                    return Task.FromResult(new DockerProxyStatusDto(_settings, [], "", "", "", "", false, "test", new string('A', 64)));
                default: throw new InvalidOperationException(method.Name);
            }
        }
        public int Reads;
        public Guid Id;
        public DockerProxyChange? Reviewed;
    }

    public class OverviewFixture : DispatchProxy
    {
        private event EventHandler? Changed;
        public TaskCompletionSource<long?> Latency = new();
        public void Switch() => Changed?.Invoke(this, EventArgs.Empty);
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case "add_Changed": Changed += (EventHandler)args![0]!; return null;
                case "remove_Changed": Changed -= (EventHandler)args![0]!; return null;
                case "get_Snapshot": return new SettingsSessionSnapshot(SettingsConnectionState.Connected, "https://workspace.example",
                    new string('u', 50), new string('w', 50), null, null, null, null, null, null);
                case "MeasureConnectionLatencyAsync": return Latency.Task;
                default: throw new InvalidOperationException(method.Name);
            }
        }
    }

    private static void CheckOverview(HostNetworkEditorViewModel vm, LocalizationService localization, ShellSettings settings)
    {
        var client = DispatchProxy.Create<IRemoteDockerClient, ProxyFixture>();
        var fixture = (ProxyFixture)client;
        var proxy = new DockerProxyViewModel(client);
        Check(!proxy.CanEdit && !proxy.SaveCommand.CanExecute(null), "Proxy form allowed writes before load.");
        proxy.LoadAsync().GetAwaiter().GetResult();
        Check(proxy.CanEdit && !proxy.SaveCommand.CanExecute(null), "Unchanged proxy form offered save.");
        proxy.IsEnabled = true;
        proxy.HttpProxy = "http://proxy.example:8080";
        proxy.RequestConfirmationAsync = _ => Task.FromResult(false);
        proxy.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(proxy.IsEnabled && proxy.SaveCommand.CanExecute(null), "Cancelled refresh lost the draft.");
        var confirm = new TaskCompletionSource<bool>();
        proxy.RequestConfirmationAsync = _ => confirm.Task;
        var attempt = proxy.SaveCommand.ExecuteAsync(null);
        Check(fixture.Reviewed?.Settings?.HttpProxy == proxy.HttpProxy && !proxy.CanEdit && !proxy.SaveCommand.CanExecute(null) && !proxy.RefreshCommand.CanExecute(null),
            "Proxy confirmation did not lock the draft.");
        confirm.SetResult(false);
        Dispatcher.UIThread.RunJobs();
        Check(attempt.IsCompletedSuccessfully && fixture.Writes == 0 && proxy.CanEdit, "Cancellation submitted a proxy change.");
        proxy.RequestConfirmationAsync = _ => Task.FromResult(true);
        fixture.Fail = true;
        proxy.SaveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(proxy.StatusText.IsEmpty && !proxy.ProblemText.IsEmpty && !proxy.SaveCommand.CanExecute(null) && fixture.Writes == 1,
            "An uncertain proxy operation permitted a second submission.");
        proxy.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(fixture.Reads == 1 && fixture.Writes == 1 && proxy.CanEdit, "Refresh replayed a proxy change.");
        proxy.IsEnabled = true;
        proxy.HttpProxy = "http://proxy.example:8080";
        fixture.Fail = false;
        proxy.SaveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(fixture.Writes == 2 && !proxy.SaveCommand.CanExecute(null) && proxy.ProblemText.IsEmpty,
            "Proxy retry did not commit the draft once.");
        var session = DispatchProxy.Create<ISettingsSessionOverview, OverviewFixture>();
        var source = (OverviewFixture)session;
        using var overview = new SettingsPackagePresentation().CreateNetwork(session, localization, localization.Get, vm, proxy);
        overview.TestConnectionCommand.Execute(null);
        source.Switch();
        Dispatcher.UIThread.RunJobs();
        source.Latency.SetResult(123);
        Dispatcher.UIThread.RunJobs();
        Check(overview.LatencyText != "123 ms", "Previous session replaced the current latency.");
        source.Latency = new();
        overview.TestConnectionCommand.Execute(null);
        source.Latency.SetResult(34);
        Dispatcher.UIThread.RunJobs();
        Check(overview.LatencyText == "34 ms", "New connection latency was not displayed.");
        var view = new NetworkPageView { DataContext = overview };
        var scroll = new ScrollViewer { Content = view, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var window = new Window { Content = scroll, Width = 320, Height = 640 };
        var output = Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings");
        Directory.CreateDirectory(output);
        window.Show();
        try
        {
            foreach (var culture in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.Language = culture;
                Dispatcher.UIThread.RunJobs();
                Check(view.FindControl<TextBlock>("ProxyStatus")!.Text == localization.Get("docker.proxy.status.saved", "missing"),
                    $"Proxy save feedback did not update for {culture}.");
                scroll.ScrollToEnd();
                Dispatcher.UIThread.RunJobs();
                Check(scroll.Extent.Width <= scroll.Viewport.Width + 1, "Connection details require horizontal scrolling.");
                using var image = new RenderTargetBitmap(new PixelSize(320, 640));
                image.Render(window);
                image.Save(Path.Combine(output, $"connection-{culture}.png"), PngBitmapEncoderOptions.Default);
            }
        }
        finally { window.Close(); }
        proxy.UseManagedProxy = true;
        Check(proxy.HttpProxy == "" && proxy.HttpsProxy == "", "Managed proxy retained custom credentials.");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private sealed class NetworkService : IHostNetworkService
    {
        private readonly HostSettingsConnection _connection = new("remote-test", Guid.NewGuid(), Guid.NewGuid());
        public int Writes; public HostNetworkApplyRequest? Request; public Guid ConfirmId; public bool FailWrite;
        public HostSettingsConnection CaptureConnection() => _connection;
        public bool IsCurrent(HostSettingsConnection connection) => connection == _connection;
        public string NativeAddress = "192.168.20.10";
        public bool FailRead;
        public Task<HostNetworkSnapshot> ReadAsync(HostSettingsConnection connection, CancellationToken ct = default) =>
            FailRead ? Task.FromException<HostNetworkSnapshot>(new IOException("offline")) : Task.FromResult(new HostNetworkSnapshot([
            new(Guid.NewGuid().ToString(), 2, "Ethernet 2", "Remote Ethernet controller", "ethernet", true, 1_000_000_000, "00:11:22:33:44:55", true, true,
                [new(NativeAddress, 24), new("fe80::1234", 64)], ["192.168.20.1"], ["192.168.20.1"], "r1", true),
            new(Guid.NewGuid().ToString(), 3, "Wi-Fi", "Remote wireless controller", "wifi", false, 0, "00:11:22:33:44:66", true, true, [], [], [], "r1", false, "settings.network.read_only_platform")
        ], "remote-test"));
        public Task<HostNetworkApplyResult> ApplyAsync(HostSettingsConnection connection, HostNetworkApplyRequest request, CancellationToken ct = default)
        {
            Writes++; Request = request;
            return FailWrite ? Task.FromException<HostNetworkApplyResult>(new IOException("Response lost"))
                : Task.FromResult(new HostNetworkApplyResult(request.OperationId, DateTimeOffset.UtcNow.AddSeconds(90)));
        }
        public Task<HostNetworkConfirmed> ConfirmAsync(HostSettingsConnection connection, Guid operationId, CancellationToken ct = default)
        { ConfirmId = operationId; return Task.FromResult(new HostNetworkConfirmed(true)); }
        public Task<HostElevationResult> AuthorizeAsync(HostSettingsConnection connection, string? password = null, string? administratorUsername = null, CancellationToken ct = default)
            => Task.FromResult(new HostElevationResult(true));
    }
}

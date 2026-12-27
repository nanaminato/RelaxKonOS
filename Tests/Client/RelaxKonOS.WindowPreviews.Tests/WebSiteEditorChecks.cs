using RelaxKonOS.App.WebServers;
using RelaxKonOS.App.WebServers.Views;
using RelaxKonOS.Client.Services.Dialogs;
using RelaxKonOS.AppSDK;
using System.Net;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Automation;
using Avalonia.Threading;
using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using RelaxKonOS.Client.Apps.WebServers;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.WindowManager;
using WindowManagerService = RelaxKonOS.WindowManager.WindowManager;

internal static class WebSiteEditorChecks
{
    public static void Run()
    {
        var client = DispatchProxy.Create<IServerWebServers, SiteEditorClient>();
        var stub = (SiteEditorClient)(object)client;
        var session = DispatchProxy.Create<IAuthSession, SiteEditorSession>();
        var vm = new WebServerManagerViewModel(client, null!, new WebServerWindowConnection(session), session.CurrentServer?.Platform, new FirewallTestPermissions(),
            new WebServerAuthorization(DispatchProxy.Create<IHostElevationBroker, SiteEditorElevation>()), CurrentNginxChecks.Language);
        vm.ConfirmPublicationAsync = _ => Task.FromResult(true);
        vm.SelectedServer = new("first", "nginx", WebServerType.Nginx, WebServerManagementMode.Integrated,
            "/nginx", "/nginx.conf", "test", DateTimeOffset.UtcNow, new(true, true, true));
        vm.SiteName = "draft";
        vm.SiteRootPath = "/var/www";
        vm.SiteBindings.Add(new("example.test", 80));
        vm.SiteRoutes.Add(new("/api", "http://127.0.0.1:8080"));
        vm.ShowSiteSaveErrorAsync = _ => Task.CompletedTask;
        var manager = new WindowManagerService();
        var canvas = new Canvas { Width = 1000, Height = 700 };
        manager.Attach(canvas);
        var host = new Window { Width = 1000, Height = 700, Content = canvas };
        host.Show();
        var owner = manager.Create(new WindowCreateOptions(new("test.websites"), "Owner", new TextBlock(),
            new RelaxKonOS.Core.Primitives.Rect(0, 0, 800, 600)));
        ModalDialog<bool>? handle = null;
        var result = manager.ShowDialogAsync<bool>(owner, "Site", dialog =>
        {
            handle = dialog;
            return new WebServerSiteDialogView(vm, dialog, DraftDialogGuard.Attach);
        });
        var form = (WebServerSiteDialogView)handle!.Window!.View.Content!;
        void Layout() { Dispatcher.UIThread.RunJobs(); host.UpdateLayout(); }
        Layout();
        TextBox Field(string name) => form.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == name);
        var port = Field("PortInput");
        Check(port.Text == "80" && AutomationProperties.GetName(port) ==
            WebServerLocalization.Resolve(CurrentNginxChecks.Language, "webservers.site.dialog.port"),
            "Binding editor renders the localized port field.");
        port.Text = "70000";
        vm.SaveSiteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.Calls == 0 && vm.SiteStatusText.Resolve() == WebServerLocalization.Resolve(CurrentNginxChecks.Language, "webservers.site.invalid_port"),
            "Invalid port text cannot submit the prior port.");
        port.Text = "8081";
        Field("DomainInput").Text = "edited.test";
        Field("RoutePath").Text = "/v2";
        Field("UpstreamInput").Text = "http://localhost:9090";
        vm.SiteBindingsBatch = "2001:db8::1, [2001:db8::2]:8082, edited.test:8081";
        vm.GenerateSiteBindingsCommand.Execute(null);
        Check(vm.SiteBindings.Count == 3 && vm.SiteBindings[1] is { Domain: "2001:db8::1", Port: 80 } &&
            vm.SiteBindings[2] is { Domain: "2001:db8::2", Port: 8082 }, "Pasting IPv6 bindings preserves existing rows.");
        vm.AddSiteRouteCommand.Execute(null);
        Layout();
        void Remove(object item) => form.GetVisualDescendants().OfType<Button>().Single(b => ReferenceEquals(b.Tag, item))
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Remove(vm.SiteRoutes[1]);
        Remove(vm.SiteBindings[2]);
        Remove(vm.SiteBindings[1]);
        Layout();
        Check(vm.SiteRoutes.Count == 1 && vm.SiteBindings.Count == 1, "Remove buttons affect only their own row.");
        form.GetVisualDescendants().OfType<CheckBox>().Single(box => ReferenceEquals(box.DataContext, vm.SiteRoutes[0])).IsChecked = true;
        handle!.Cancel();
        Check(manager.Windows.Count == 3, "Editing a nested route requires discard confirmation.");
        Confirmation(manager).NoCommand.Execute(null);
        PumpUntil(() => manager.Windows.Count == 2);
        Check(!result.IsCompleted && vm.SiteRoutes[0].DisableBuffering, "Keeping changes retains nested route input.");

        vm.ConfirmPublicationAsync = _ => Task.FromResult(false);
        vm.SaveSiteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.Calls == 0 && !vm.IsSavingSite, "Declining publication review leaves the draft untouched.");
        vm.ConfirmPublicationAsync = _ => Task.FromResult(true);
        var saving = vm.SaveSiteCommand.ExecuteAsync(null);
        Check(vm.IsSavingSite && !vm.SaveSiteCommand.CanExecute(null), "Site submission has a visible exclusive busy state.");
        vm.SaveSiteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.Calls == 1, "Repeated site save cannot dispatch a second request.");
        manager.Close(handle.Window!);
        Check(!result.IsCompleted && manager.Windows.Count == 2, "Window close is blocked during site submission.");
        vm.SiteName = "later-input";
        Check(stub.Request is { Name: "draft", Bindings: [{ Domain: "edited.test", Port: 8081 }],
            Routes: [{ Path: "/v2", Upstream: "http://localhost:9090", DisableBuffering: true }] },
            "The request freezes the submitted scalar fields and nested routes.");
        stub.Pending.SetException(new WebServerApiException("webserver.site.invalid", HttpStatusCode.BadRequest));
        PumpUntil(() => saving.IsCompleted);
        saving.GetAwaiter().GetResult();
        Check(stub.ReceiptReads == 0, "An explicit client refusal must not start receipt recovery.");
        Check(!vm.IsSavingSite && !result.IsCompleted && vm.SiteName == "later-input" && vm.SiteRoutes[0].DisableBuffering,
            "A refused save unlocks the editor and retains the complete draft.");
        handle.Cancel();
        Confirmation(manager).YesCommand.Execute(null);
        PumpUntil(() => manager.Windows.Count == 1);
        Check(result.IsCompleted, "Confirmed site discard closes the editor.");
        manager.Close(owner);
        host.Close();
        var back = false;
        var error = new WebServerSiteSaveErrorDialogView(CurrentNginxChecks.Language, new string('x', 3000), () => back = true);
        var alert = new Window { Content = error, Width = 280, Height = 190 };
        alert.Show();
        Dispatcher.UIThread.RunJobs();
        var button = error.FindControl<Button>("Back")!;
        Check(button.IsFocused && button.Bounds.Bottom <= 190 && error.FindControl<SelectableTextBlock>("Message")!.Bounds.Height > 190,
            "Long save errors scroll independently of the focused return action.");
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Check(back, "Save error returns to the editor.");
        alert.Close();
        Console.WriteLine("Website editor checks passed.");
    }
    private static ConfirmDialogViewModel Confirmation(WindowManagerService manager)
        => (ConfirmDialogViewModel)((Control)manager.Windows.Last().View.Content!).DataContext!;
    private static void PumpUntil(Func<bool> condition)
    {
        if (!SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return condition(); }, 2000))
            throw new Exception("Site editor transition did not complete.");
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }
}

public class SiteEditorClient : DispatchProxy
{
    public TaskCompletionSource<WebServerSiteDto?> Pending = new();
    public UpsertWebServerSiteRequest? Request;
    public int Calls;
    public int ReceiptReads;
    public Guid SubmittedId;
    public Func<Guid, Task<NginxPublicationReceipt?>> Lookup = _ =>
        Task.FromException<NginxPublicationReceipt?>(new WebServerApiException("missing", HttpStatusCode.NotFound));
    private Task<NginxPublicationReceipt?> Receipt(Guid id)
    {
        ReceiptReads++;
        if (id != SubmittedId || id == Guid.Empty) throw new InvalidDataException();
        return Lookup(id);
    }
    public string CurrentServerId = "first";
    public Func<string, string, DeleteWebServerSiteRequest, Task> Delete = (_, _, _) => throw new InvalidOperationException();
    public Func<string, Task<IReadOnlyList<WebServerSiteDto>?>> ReadSites = _ => Task.FromResult<IReadOnlyList<WebServerSiteDto>?>([]);
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
    {
        "GetCurrentNginxAsync" => Task.FromResult(new CurrentNginxDto(CurrentServerId)),
        "GetStatusAsync" => Task.FromResult<WebServerStatusDto?>(null),
        "GetPublicationReceiptAsync" => Receipt((Guid)args![1]!),
        "ListPublicationsAsync" => Records((string)args![0]!),
        "PreviewPublicationAsync" => Review((NginxPublicationIntent)args![1]!),
        "CommitPublicationAsync" => Commit((string)args![0]!, (NginxPublicationCommit)args[1]!),
        _ => throw new NotSupportedException(method.Name)
    };
    private IReadOnlyList<WebServerSiteDto> _records = [];
    public string? Revision = new string('1', 64);
    private async Task<NginxPublicationRecords?> Records(string id)
    {
        var result = await ReadSites(id);
        _records = result ?? [];
        return result == null ? null : new(result, Revision);
    }
    private Task<NginxPublicationReview?> Review(NginxPublicationIntent intent)
    {
        var id = intent.Definition?.Id ?? intent.WithdrawId ?? "saved";
        if (intent.ExpectedRevision != Revision || Revision == null) throw new InvalidOperationException();
        return Task.FromResult<NginxPublicationReview?>(new(Guid.NewGuid(), new string('a', 64), DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(),
            Revision, id, intent.Definition?.Name ?? _records.Single(s => s.Id == id).Name,
            intent.WithdrawId != null, intent.Definition?.GrantNginxReadAccess == true));
    }
    private async Task<NginxPublicationResult?> Commit(string id, NginxPublicationCommit commit)
    {
        SubmittedId = commit.Review.OperationId;
        if (!commit.Confirmed || commit.Review.ReviewId != new string('a', 64)) throw new InvalidOperationException();
        if (commit.Intent.WithdrawId is { } site)
        {
            await Delete(id, site, new(commit.Intent.WithdrawUpdatedAt!.Value));
            return new(commit.Review.OperationId, site, null, true);
        }
        Request = commit.Intent.Definition!;
        Calls++;
        var result = await Pending.Task;
        return result == null ? null : new(commit.Review.OperationId, result.Id, result, false);
    }
}
public class SiteEditorElevation : DispatchProxy
{
    public Action<object?, object?>? BeforeDispatch { get; set; }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        BeforeDispatch?.Invoke(args![0], args[1]);
        return ((Delegate)args![2]!).DynamicInvoke();
    }
}

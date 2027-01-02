using System.Net;
using System.Net.Http.Json;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Protocol.Privileged;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Desktop;
using System.Reflection;
using Avalonia.Controls;
using RelaxKonOS.App.Certificates;
using RelaxKonOS.App.Certificates.Views;
using RelaxKonOS.Client.Apps.Certificates;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.App.Settings.Views;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Certificates;

internal static class CertificateCapabilityChecks
{
    internal static async Task RunAsync(ShellSettings settings, ISystemLanguage language)
    {
        var auth = DispatchProxy.Create<IAuthSession, DesktopDistributionAuth>();
        var session = (DesktopDistributionAuth)(object)auth;
        var client = DispatchProxy.Create<IServerCertificates, CertificateCapabilityClient>();
        var calls = (CertificateCapabilityClient)(object)client;
        var permissions = new Permission();
        var navigation = new PackageNavigationProbe(permissions) { Accept = true };
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "certificate-memory.json"));
        using var http = new HttpClient();
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        windows.Attach(new Canvas { Width = 1280, Height = 900 });
        ExternalAppContextFactory Factory(IServerCertificates certificates) => new(permissions, navigation, language, settings, null!, auth,
            null!, windows, null!, new ExplorerClient(http, auth, memory), new SshDesktopSession(null!, settings), null!, null!, null!,
            null!, navigation, memory, null!, null!, null!, null!, certificates: certificates);
        var factory = Factory(client);
        var capability = factory.Create(new ApplicationManifest(new AppId("relaxkonos.certificates"), "Certificates")).Certificates;

        await RejectAsync<UnauthorizedAccessException>(() => capability.ListAsync());
        permissions.Granted.Add(AppPermissions.ServerCertificatesRead);
        await capability.ListAsync();
        await RejectAsync<UnauthorizedAccessException>(() => capability.RenewAsync(Guid.NewGuid()));
        var transport = new HandoffTransport();
        await RejectAsync<UnauthorizedAccessException>(() => capability.ReviewUninstallAsync(transport.Review.CertificateId));
        await RejectAsync<UnauthorizedAccessException>(() => capability.AuthorizeUninstallAsync(new(transport.Review,true)));
        await RejectAsync<UnauthorizedAccessException>(() => capability.RevokeUninstallAsync(new(transport.Code)));
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetUninstallReceiptAsync(transport.Review.PlanId));
        if (calls.Count != 1) throw new InvalidOperationException("Denied certificate calls reached the client.");

        permissions.Granted.Add(AppPermissions.ServerCertificatesManage);
        await capability.RenewAsync(Guid.NewGuid());
        calls.BeforeResponse = () => session.ServiceId = "http://replacement.invalid";
        await RejectAsync<InvalidOperationException>(() => capability.ListAsync());
        await RejectAsync<InvalidOperationException>(() => capability.ListAsync());
        if (calls.Count != 3) throw new InvalidOperationException("The stale capability issued a certificate call.");
        Console.WriteLine("Certificate SDK read/manage grants and connection binding passed.");

        calls.BeforeResponse = null;
        session.ServiceId = "http://fixture.invalid";
        var entry = new CertificatePackageApp();
        CertificateLoginRequiredView Notice(string key, IExternalAppContext? context = null)
        {
            entry.ActivateAsync(context ?? factory.Create(entry.Manifest)).GetAwaiter().GetResult();
            var notice = (CertificateLoginRequiredView)windows.Windows.Single().View.Content!;
            if (notice.FindControl<TextBlock>("Notice")!.Text != CertificateLocalization.Resolve(language, "certificates." + key))
                throw new InvalidOperationException("Incorrect certificate access notice for " + key);
            return notice;
        }
        static void Click(Control view, string name)
        {
            view.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
        session.State = AuthSessionState.Unauthenticated;
        Click(Notice("login_required"), "RetryButton");
        if (windows.Windows.Count != 0 || navigation.Request?.Uri != RelaxKonOsActivationUris.LaunchApplication(entry.Manifest.Id))
            throw new InvalidOperationException("A sign-in retry must request a fresh certificate context.");
        session.State = AuthSessionState.Authenticated;
        session.Server = new ServerDescriptorDto(HostPlatformKind.Linux, []);
        Click(Notice("access.unsupported"), "CloseButton");
        session.Server = new ServerDescriptorDto(HostPlatformKind.Linux, [ServerCapabilities.Certificates]);
        var stale = factory.Create(entry.Manifest);
        session.ServiceId = "http://changed.invalid";
        Click(Notice("access.changed", stale), "CloseButton");
        session.ServiceId = "http://fixture.invalid";
        permissions.Granted.Clear();
        var denied = Notice("permission.read_required");
        var window = windows.Windows.Single();
        Click(denied, "SettingsButton");
        Click(denied, "RetryButton");
        if (navigation.SettingsApp != entry.Manifest.Id || window.View.Content != denied || calls.Count != 3)
            throw new InvalidOperationException("Denied certificate access must open scoped settings without reading the server.");
        permissions.Granted.Add(AppPermissions.ServerCertificatesRead);
        Click(denied, "RetryButton");
        if (windows.Windows.Single() != window || window.View.Content is not CertificateManagerWorkspace
            { DataContext: CertificateManagerViewModel { CanCreateCertificate: false } } || calls.Count != 4)
            throw new InvalidOperationException("Read access must resume the existing certificate window without enabling writes.");
        windows.ForceClose(window);
        permissions.Granted.Add(AppPermissions.ServerCertificatesManage);
        Console.WriteLine("PASS: Certificate access distinguishes sign-in, unsupported servers, stale connections and read-only resume.");

        using var handoffHttp = new HttpClient(transport);
        var login = WorkspaceRecoveryChecks.Login();
        var fixture = (WorkspaceLoginFixture)(object)login;
        IServerCertificates Bound(HttpClient sender) => new ServerCertificatesCapability(new AppId("relaxkonos.certificates"),
            permissions, new ExternalServerConnection(memory.Capture(login)), new RemoteCertificateClient(sender, login, transport));
        var handoff = Bound(handoffHttp);
        var review = await handoff.ReviewUninstallAsync(transport.Review.CertificateId);
        var grant = await handoff.AuthorizeUninstallAsync(new(review,true));
        if (grant.AuthorizationId != transport.Code || !await handoff.RevokeUninstallAsync(new(grant.AuthorizationId)) ||
            await handoff.RevokeUninstallAsync(new(grant.AuthorizationId)) ||
            await handoff.GetUninstallReceiptAsync(review.PlanId) != new CertificateUninstallReceipt(review.PlanId, review.CertificateId, 2) ||
            transport.Calls != 6) throw new InvalidOperationException("Certificate uninstall HTTP exchange failed.");
        Console.WriteLine("PASS certificate manager permissions, plan-specific elevation, revocation and receipt routes.");
        using var certificateHttp = new HttpClient(new CertificateReadTransport());
        var httpCapability = Bound(certificateHttp);
        fixture.Role = RelaxKonOS.Protocol.Workspace.DeviceRole.Observer;
        await RejectAsync<UnauthorizedAccessException>(() => handoff.CancelOperationAsync(Guid.NewGuid()));
        await RejectAsync<UnauthorizedAccessException>(() => handoff.GetUninstallReceiptAsync(review.PlanId));
        fixture.Role = RelaxKonOS.Protocol.Workspace.DeviceRole.Controller;
        fixture.OnToken = () => permissions.Revision++;
        await RejectAsync<UnauthorizedAccessException>(() => handoff.CancelOperationAsync(Guid.NewGuid()));
        if (transport.Calls != 6 || fixture.OnToken != null) throw new InvalidOperationException("Late cancellation reached HTTP.");
        var elevationTransport = new ElevationTransport(() => fixture.OnToken = () => permissions.Revision++);
        using var elevationHttp = new HttpClient(elevationTransport);
        var broker = new HostElevationBroker(elevationHttp, login, windows, memory);
        var elevated = new ServerCertificatesCapability(new AppId("relaxkonos.certificates"), permissions,
            new ExternalServerConnection(memory.Capture(login)), new RemoteCertificateClient(elevationHttp, login, broker));
        await RejectAsync<UnauthorizedAccessException>(() => elevated.RenewAsync(review.CertificateId, default));
        if (elevationTransport.Calls != 1 || fixture.OnToken != null) throw new InvalidOperationException("Revoked elevation dispatched.");
        Console.WriteLine("PASS certificate renewal grant revoked while acquiring the elevation bearer, no grant or retry sent.");
        using var guarded = new HttpClient(new AuthenticatedHttpHandler(login) { InnerHandler = new WrongReceipt() });
        var protectedClient = Bound(guarded);
        await RejectAsync<InvalidDataException>(() => protectedClient.GetOperationAsync(Guid.NewGuid()));
        await RejectAsync<InvalidDataException>(() => protectedClient.GetUninstallReceiptAsync(review.PlanId));
        await RejectAsync<CertificateApiException>(() => protectedClient.CancelOperationAsync(Guid.NewGuid()));
        Console.WriteLine("PASS certificate observer denial, bearer-time revocation, foreign operation and plan receipts and single cancellation.");

        if ((await httpCapability.ListAsync()).Count != 0)
            throw new InvalidOperationException("The certificate HTTP client did not decode the collection response.");
        try
        {
            await httpCapability.ListAsync();
            throw new InvalidOperationException("A missing certificate collection must fail.");
        }
        catch (CertificateApiException error) when (error.StatusCode == HttpStatusCode.NotFound
            && error.ProblemCode == "certificate.fixture_missing") { }
        Console.WriteLine("Certificate SDK used the authenticated HTTP collection route and preserved structured errors.");

        var certificateId = Guid.NewGuid();
        calls.Deployment = new(Guid.NewGuid(), certificateId, "deploy-kestrel", CertificateOperationState.Succeeded,
            "completed", null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var https = new ServerHttpsViewModel(factory.Create(entry.Manifest).Certificates,
            new SettingsCertificatePermissions(permissions.Granted), LocalizedText.Get);
        await https.StartAsync();
        https.SelectedCertificate = new(certificateId, "server.example.test", ["server.example.test"], "CN=server.example.test",
            "123", "123", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1), CertificateStatus.Active,
            CertificateChallengeType.Dns01, CertificateKeyAlgorithm.EcdsaP256, null, null, null, null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, FingerprintSha256: new string('A', 64));
        var valid = https.SelectedCertificate;
        calls.Items = [valid];
        https.Confirmed = true;
        calls.Offline = true;
        await https.RefreshCommand.ExecuteAsync(null);
        if (https.SelectedCertificate != valid || !https.RefreshFailed || https.Confirmed || https.CanConfirm)
            throw new InvalidOperationException("Failed refresh must preserve details and prevent stale deployment.");
        calls.Offline = false;
        await https.RefreshCommand.ExecuteAsync(null);
        if (!https.CanConfirm || https.SelectedCertificate != valid || https.Confirmed)
            throw new InvalidOperationException("Fresh details require a new confirmation.");
        if (https.DeployCommand.CanExecute(null)) throw new InvalidOperationException("HTTPS change skipped confirmation.");
        https.Confirmed = true;
        https.SelectedCertificate = valid with { Status = CertificateStatus.Revoked };
        if (https.Confirmed || https.CanConfirm) throw new InvalidOperationException("Invalid certificate retained approval.");
        https.SelectedCertificate = valid with { NotAfter = DateTimeOffset.UtcNow.AddDays(-1) };
        if (https.CanConfirm) throw new InvalidOperationException("Expired certificate allowed deployment.");
        https.SelectedCertificate = valid;
        https.Confirmed = true;
        permissions.Granted.Remove(AppPermissions.ServerCertificatesManage);
        if (https.DeployCommand.CanExecute(null))
            throw new InvalidOperationException("Settings must require certificate management permission before replacing HTTPS.");
        permissions.Granted.Add(AppPermissions.ServerCertificatesManage);
        await https.DeployCommand.ExecuteAsync(null);
        if (calls.DeployedCertificate != certificateId || string.IsNullOrWhiteSpace(https.OperationLog) || https.IsOperationRunning)
            throw new InvalidOperationException("Settings did not deploy the selected certificate and finish observation.");
        Console.WriteLine("Settings HTTPS replacement uses the selected certificate and requires management permission.");

        VerifyHttpsReceipts(valid, calls.Deployment, permissions.Granted);

        foreach (var change in new[] { "account", "connection", "owner" })
        {
            await entry.ActivateAsync(factory.Create(entry.Manifest));
            var main = windows.Windows.Single();
            var workspace = (CertificateManagerWorkspace)main.View.Content!;
            var model = (CertificateManagerViewModel)workspace.DataContext!;
            Click(workspace, "ListButton");
            model.SelectedCertificate = model.Certificates.Single();
            var list = (CertificateListView)workspace.FindControl<ContentControl>("ContentHost")!.Content!;
            list.GetLogicalDescendants().OfType<Button>().Single(button =>
                    button.Content as string == CertificateLocalization.Resolve(language, "certificates.renewal.title"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            session.NotifyStateChanged();
            Dispatcher.UIThread.RunJobs();
            if (windows.Windows.Count != 2 || !windows.Windows.Any(w => w.View.Content is CertificateRenewalHistoryView))
                throw new InvalidOperationException("An unchanged session must keep both certificate windows open.");
            var before = calls.Count;
            if (change == "account") session.UserId = Guid.NewGuid();
            if (change == "connection") session.ServiceId = "http://replacement.invalid";
            if (change == "owner") main.CloseCommand.Execute(null);
            else session.NotifyStateChanged();
            Dispatcher.UIThread.RunJobs();
            session.ServiceId = "http://fixture.invalid";
            session.UserId = null;
            await model.StartAsync();
            if (windows.Windows.Count != 0 || !model.WorkspaceLifetime.IsCancellationRequested || calls.Count != before)
                throw new InvalidOperationException("The old certificate workspace survived " + change);
            Console.WriteLine("PASS desktop certificate manager and history closed together after " + change);
        }
    }

    private static void VerifyHttpsReceipts(CertificateDto selected, CertificateOperationDto success, HashSet<string> grants)
    {
        var cases = new[] { "admission", "operation", "target", "action", "missing", "offline", "expired", "revoked", "success" };
        var running = cases.Select(reason =>
        {
            var client = DispatchProxy.Create<IServerCertificates, CertificateCapabilityClient>();
            var stub = (CertificateCapabilityClient)(object)client;
            stub.Items = [selected];
            stub.Deployment = reason == "admission" ? success with { CertificateId = Guid.NewGuid() }
                : success with { State = CertificateOperationState.Running, Stage = "running" };
            stub.Update = reason switch
            {
                "operation" => success with { OperationId = Guid.NewGuid() },
                "target" => success with { CertificateId = Guid.NewGuid() },
                "action" => success with { Kind = "renew" },
                "missing" => null,
                _ => success,
            };
            stub.Offline = reason == "offline";
            var rights = new HashSet<string>(grants);
            var lifetime = new CancellationTokenSource();
            var editor = new ServerHttpsViewModel(client, new SettingsCertificatePermissions(rights),
                LocalizedText.Get, lifetime.Token) { SelectedCertificate = selected, Confirmed = true };
            var task = editor.DeployCommand.ExecuteAsync(null);
            if (reason == "expired") lifetime.Cancel();
            if (reason == "revoked") rights.Remove(AppPermissions.ServerCertificatesManage);
            return (reason, editor, stub, task, lifetime);
        }).ToArray();
        if (!SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return running.All(row => row.task.IsCompleted); }, 8000))
            throw new InvalidOperationException("HTTPS deployment polling timed out.");
        foreach (var (reason, editor, stub, task, lifetime) in running)
        {
            using var scope = lifetime;
            task.GetAwaiter().GetResult();
            var polls = reason is "expired" or "revoked" or "admission" ? 0 : 1;
            var succeeded = reason == "success";
            if (stub.Count != 1 + polls + (succeeded ? 1 : 0) || stub.DeployedCertificate != selected.Id ||
                (polls == 1 && stub.Polled != success.OperationId) || editor.Confirmed || editor.IsOperationRunning ||
                editor.OperationLog.Contains("settings.server_https.") || editor.OperationLog.Contains("certificates."))
                throw new InvalidOperationException("Unexpected HTTPS deployment calls or labels after " + reason);
            var expected = succeeded
                ? string.Format(LocalizedText.Get("settings.server_https.operation.succeeded"), LocalizedText.Get("settings.server_https.operation.deploy"))
                : string.Format(LocalizedText.Get("settings.server_https.operation.observation_stopped"), success.OperationId);
            if (editor.StatusText != expected || editor.RefreshFailed == succeeded || editor.CanConfirm != succeeded)
                throw new InvalidOperationException("Unexpected HTTPS disposition after " + reason);
            Console.WriteLine("PASS desktop HTTPS deployment receipt and refresh guard for " + reason);
        }
    }

    private sealed class SettingsCertificatePermissions(HashSet<string> granted) : IAppPermissionScope
    {
        public bool IsGranted(string permissionId) => granted.Contains(permissionId);
        public AppPermissionStatus GetStatus(string permissionId) =>
            IsGranted(permissionId) ? AppPermissionStatus.Granted : AppPermissionStatus.Denied;
        public Task<AppPermissionStatus> RequestAsync(string permissionId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task OpenSettingsAsync() => throw new NotSupportedException();
    }

    private static async Task RejectAsync<T>(Func<Task> operation) where T : Exception
    {
        try { await operation(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private sealed class HandoffTransport : HttpMessageHandler, IHostElevationBroker
    {
        private readonly Guid _id = Guid.NewGuid();
        public CertificateUninstallReview Review => new("uplan-" + new string('a', 32), _id, "localhost", "AA:BB",
            new(new string('B',64), 2, true, true), 1900000000, new string('D',64));
        public string Code => $"crt-{_id:N}-{new string('e',64)}";
        public int Calls;
        private bool _granted;

        public Task<bool> RequestGrantAsync(HostElevationCapability capability, string target, CancellationToken token) =>
            throw new InvalidOperationException();

        public async Task<T> ExecuteAsync<T>(HostElevationCapability capability, string target, Func<Task<T>> operation, CancellationToken token)
        {
            if (capability != HostElevationCapability.CertificateDelete ||
                target != $"certificates/{_id:D}/uninstall/{Review.PlanId}/{Review.Material.Revision}") throw new InvalidOperationException();
            try { return await operation(); }
            catch (CertificateApiException e) when (HostElevationBroker.IsGrantRequired(e))
            {
                _granted = true;
                return await operation();
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (!request.Options.TryGetValue(RelaxKonOS.Client.Services.Diagnostics.NetworkDiagnosticsHandler.SkipRequestBodyCapture,
                    out var skip) || !skip) throw new InvalidOperationException("Certificate body exposed to diagnostics.");
            if (request.RequestUri?.Host != "fixture.invalid" || request.Headers.Contains("Idempotency-Key") ||
                request.Headers.Authorization is not { Scheme: "Bearer", Parameter: "fixture-token" }) throw new InvalidOperationException();
            var route = request.RequestUri.PathAndQuery;
            var root = "/api/v1.0/certificates";
            Calls++;
            if (request.Method == HttpMethod.Get && route == $"{root}/uninstall/receipts/{Review.PlanId}")
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new CertificateUninstallReceipt(Review.PlanId, _id, 2)) };
            if (request.Method != HttpMethod.Post) throw new InvalidOperationException();
            if (route == $"{root}/{_id:D}/uninstall/review" && request.Content == null)
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(Review) };
            if (route == $"{root}/{_id:D}/uninstall/authorize" &&
                await request.Content!.ReadFromJsonAsync<CertificateUninstallRequest>(token) == new CertificateUninstallRequest(Review,true))
                return _granted ? new(HttpStatusCode.OK) { Content = JsonContent.Create(new CertificateUninstallAuthorization(
                    Review.PlanId, _id, Code, DateTimeOffset.FromUnixTimeSeconds(Review.ExpiresUnixSeconds))) }
                    : new(HttpStatusCode.Forbidden) { Content = new StringContent("""{"problemCode":"elevation-required"}""") };
            if (route == $"{root}/uninstall/revoke" &&
                (await request.Content!.ReadFromJsonAsync<RevokeCertificateUninstallRequest>(token))?.AuthorizationId == Code)
                return new(Calls == 4 ? HttpStatusCode.NoContent : HttpStatusCode.NotFound);
            throw new InvalidOperationException("Unexpected certificate uninstall request.");
        }
    }

    private sealed class ElevationTransport(Action beforeGrant) : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (++Calls != 1 || !request.Headers.Contains("Idempotency-Key"))
                throw new InvalidOperationException("Unexpected elevation dispatch.");
            beforeGrant();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
                { Content = new StringContent("""{"problemCode":"elevation-required"}""") });
        }
    }

    private sealed class WrongReceipt : HttpMessageHandler
    {
        private int writes;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post)
            {
                if (++writes != 1) throw new InvalidOperationException("Cancellation replayed.");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }
            object receipt = request.RequestUri!.AbsolutePath.Contains("/uninstall/", StringComparison.Ordinal)
                ? new CertificateUninstallReceipt("uplan-" + new string('b', 32), Guid.NewGuid(), 1)
                : new CertificateOperationDto(Guid.NewGuid(), Guid.NewGuid(), "renew", CertificateOperationState.Running,
                    "running", "", null, null);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = JsonContent.Create(receipt, options: RelaxKonOsJsonOptions.Default) });
        }
    }

    private sealed class CertificateReadTransport : HttpMessageHandler
    {
        private int _requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get || request.RequestUri?.Host != "fixture.invalid"
                || request.RequestUri.AbsolutePath != CertificateApiRoutes.Certificates
                || request.Headers.Authorization is not { Scheme: "Bearer", Parameter: "fixture-token" })
                throw new InvalidOperationException("The certificate SDK used an unexpected HTTP request.");
            return Task.FromResult(++_requests == 1
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") }
                : new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = new StringContent("""{"problemCode":"certificate.fixture_missing"}"""),
                });
        }
    }

    internal sealed class Permission(string appId = "relaxkonos.certificates") : IAppPermissionManager, IAppPermissionRequestService
    {
        public HashSet<string> Granted { get; } = [];
        public bool IsGranted(AppId id, string permission) => id.Value == appId && Granted.Contains(permission);
        public long Revision { get; set; }
        public long GetRevision(AppId id, string permission) => Revision;
        public AppPermissionStatus GetUserDecision(AppId id, string permission) => AppPermissionStatus.Undecided;
        public AppPermissionStatus GetStatus(AppId id, string permission) =>
            IsGranted(id, permission) ? AppPermissionStatus.Granted : AppPermissionStatus.Denied;
        public void SetStatus(AppId id, string permission, AppPermissionStatus status) => throw new NotSupportedException();
        public void SetGranted(AppId id, string permission, bool granted) => throw new NotSupportedException();
        public void Clear(AppId id) => throw new NotSupportedException();
        public Task<AppPermissionStatus> RequestAsync(AppId id, string permission, CancellationToken token) => throw new NotSupportedException();
        public Task RequestUndecidedAsync(AppId id, CancellationToken token) => throw new NotSupportedException();
        public Task OpenSettingsAsync(AppId id) => throw new NotSupportedException();
    }
}

public class CertificateCapabilityClient : DispatchProxy
{
    public int Count { get; private set; }
    public Action? BeforeResponse { get; set; }
    public CertificateOperationDto? Deployment { get; set; }
    public Guid? DeployedCertificate { get; private set; }
    public Guid? Polled { get; private set; }
    public CertificateOperationDto? Update { get; set; }
    public bool Offline;
    public IReadOnlyList<CertificateDto> Items = [];

    protected override object Invoke(MethodInfo? method, object?[]? args)
    {
        Count++;
        BeforeResponse?.Invoke();
        if (method?.Name == nameof(IServerCertificates.GetOperationAsync))
        {
            Polled = (Guid)args![0]!;
            return Offline ? Task.FromException<CertificateOperationDto?>(new HttpRequestException()) : Task.FromResult(Update);
        }
        if (method?.Name == nameof(IServerCertificates.DeployKestrelAsync))
        {
            DeployedCertificate = (Guid)args![0]!;
            return Task.FromResult(Deployment!);
        }
        return method?.Name switch
        {
            nameof(IServerCertificates.GetRenewalHistoryAsync) => Task.FromResult<IReadOnlyList<CertificateRenewalAttemptDto>>([]),
            nameof(IServerCertificates.ListAsync) => Offline
                ? Task.FromException<IReadOnlyList<CertificateDto>>(new HttpRequestException())
                : Task.FromResult(Items),
            nameof(IServerCertificates.RenewAsync) => Task.FromResult<CertificateOperationDto>(null!),
            _ => throw new NotSupportedException(method?.Name),
        };
    }
}

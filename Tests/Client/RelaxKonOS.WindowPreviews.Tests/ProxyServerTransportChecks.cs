using Avalonia.Controls;
using Avalonia.Threading;
using RelaxKonOS.App.ProxyServer;
using RelaxKonOS.App.ProxyServer.Views;
using RelaxKonOS.WindowManager;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Core.Applications;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using RelaxKonOS.Client.Apps.ProxyServer;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Protocol.Workspace;

internal static class ProxyServerTransportChecks
{
    public static async Task RunAsync()
    {
        var session = WorkspaceRecoveryChecks.Login();
        var auth = (WorkspaceLoginFixture)(object)session;
        auth.AccessToken = "fixture-access";
        auth.Address = "https://fixture.invalid/";
        using var handler = new Handler();
        using var http = new HttpClient(handler);
        var client = new RemoteProxyServerClient(http, session);
        var id = Guid.NewGuid();
        await VerifyInboundHandoffAsync(session);
        await VerifyPrincipalHandoffAsync(session);
        await VerifySubscriptionHandoffAsync(session);
        await VerifyDraftHandoffAsync(session);
        await VerifyRetirementAsync(session);
        await client.SavePrincipalAsync(new(null, "New", null), "create", default);
        await client.SavePrincipalAsync(new(id, "Updated", null), "update", default);
        await client.RunLifecycleAsync(ProxyServerAction.Restart, "restart", default);
        await client.DeletePrincipalAsync(id, new(true, new string('A', 64)), "owner", default);
        await client.DeleteCredentialAsync(id, new(true, new string('A', 64)), "reviewed", default);
        await client.DeleteSubscriptionAsync(id, new(true, new string('A', 64)), "remove-subscription", default);
        if (!handler.Requests.SequenceEqual(new[]
        {
            (HttpMethod.Post, ProxyServerRoutes.Principals, "create"),
            (HttpMethod.Put, ProxyServerRoutes.Principals + "/" + id.ToString("D"), "update"),
            (HttpMethod.Post, ProxyServerRoutes.RuntimeActions + "/restart", "restart"),
            (HttpMethod.Delete, ProxyServerRoutes.Principals + "/" + id.ToString("D"), "owner"),
            (HttpMethod.Delete, ProxyServerRoutes.Credentials + "/" + id.ToString("D"), "reviewed"),
            (HttpMethod.Post, ProxyServerRoutes.Subscriptions + "/" + id.ToString("D") + "/removal/apply", "remove-subscription"),
        }))
            throw new InvalidOperationException("Typed Proxy Server operations must preserve verb, route, and idempotency keys.");

        await RejectAsync<ArgumentOutOfRangeException>(() => client.RunLifecycleAsync(ProxyServerAction.Install, "install", default));
        auth.OnToken = () => auth.Role = DeviceRole.Observer;
        await RejectAsync<InvalidOperationException>(() => client.DeletePrincipalAsync(id, new(true, new string('A', 64)), "lost", default));
        await RejectAsync<InvalidOperationException>(() => client.ExportFormatsAsync(id, default));
        await RejectAsync<InvalidOperationException>(() => client.ReadRetirementReceiptAsync("uplan-" + Guid.NewGuid().ToString("N"), default));
        auth.Role = DeviceRole.Controller;
        auth.ServiceId += "/other";
        await RejectAsync<InvalidOperationException>(() => client.StatusAsync(default));
        Console.WriteLine("PASS Proxy Server control lost at token acquisition, observer export and receipt, stale service blocked.");
        auth.ServiceId = "http://fixture.invalid";
        auth.Address = "https://replacement.invalid/";
        await RejectAsync<InvalidOperationException>(() => client.DeletePrincipalAsync(id, new(true, new string('A', 64)), "delete", default));
        if (handler.Requests.Count != 6)
            throw new InvalidOperationException("An unsupported action or replaced endpoint reached the transport.");
        Console.WriteLine("Proxy Server typed routes, idempotency, and endpoint binding passed.");

        using var exportHttp = new HttpClient(new ExportHandler(auth));
        var current = new RemoteProxyServerClient(exportHttp, session);
        await RejectAsync<HttpRequestException>(() => current.ExportAsync(id, "uri", default));
        await RejectAsync<HttpRequestException>(() => current.ExportAsync(id, "uri", default));
        await RejectAsync<InvalidOperationException>(() => current.ExportAsync(id, "uri", default));
        Console.WriteLine("Proxy Server rejected a redirect, a foreign export response and a replaced login endpoint.");
    }

    public static async Task VerifyScopeAsync()
    {
        var id = new AppId("relaxkonos.proxy-server");
        var permissions = new CertificateCapabilityChecks.Permission(id.Value);
        var session = DispatchProxy.Create<IAuthSession, ProxyServerScopeAuthFixture>();
        var auth = (ProxyServerScopeAuthFixture)(object)session;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "proxy-server-sdk-memory.json"));
        var transport = DispatchProxy.Create<IServerProxyServer, ProxyServerScopeTransport>();
        using var lifetime = new CancellationTokenSource();
        var scoped = new ServerProxyServerCapability(id, permissions, new ExternalServerConnection(memory.Capture(session)),
            () => { permissions.Revision++; return transport; }, lifetime.Token);
        var credential = Guid.NewGuid();

        permissions.Granted.Add(AppPermissions.ServerProxyRead);
        await RejectAsync<UnauthorizedAccessException>(() => scoped.ReadAsync(default));
        permissions.Granted.Add(AppPermissions.ServerProxyServerRead);
        await RejectAsync<UnauthorizedAccessException>(() => scoped.ReadAsync(default));
        await scoped.ReadAsync(default);
        Console.WriteLine("PASS Proxy Server revision change during client initialization invalidates original grant.");
        await RejectAsync<UnauthorizedAccessException>(() => scoped.ApplyAsync("key", default));
        await RejectAsync<UnauthorizedAccessException>(() => scoped.ExportAsync(credential, "uri", default));
        await RejectAsync<UnauthorizedAccessException>(() => scoped.ReviewRetirementAsync(default));
        await RejectAsync<UnauthorizedAccessException>(() => scoped.ReadRetirementReceiptAsync("test", default));
        await RejectAsync<UnauthorizedAccessException>(() => scoped.ReviewDraftUninstallAsync(credential, default));
        await RejectAsync<UnauthorizedAccessException>(() => scoped.RevokeDraftUninstallAsync(new("private"), default));
        await RejectAsync<UnauthorizedAccessException>(() => scoped.ReviewSubscriptionUninstallAsync(credential, default));
        await RejectAsync<UnauthorizedAccessException>(() => scoped.RevokeSubscriptionUninstallAsync(new("private"), default));
        await RejectAsync<UnauthorizedAccessException>(() => scoped.ReviewPrincipalUninstallAsync(credential, default));
        await RejectAsync<UnauthorizedAccessException>(() => scoped.RevokePrincipalUninstallAsync(new("private"), default));
        await RejectAsync<UnauthorizedAccessException>(() => scoped.ReviewCredentialUninstallAsync(credential, default));
        await RejectAsync<UnauthorizedAccessException>(() => scoped.RevokeCredentialUninstallAsync(new("private"), default));
        permissions.Granted.Add(AppPermissions.ServerProxyServerManage);
        await scoped.ApplyAsync("key", default);
        await RejectAsync<UnauthorizedAccessException>(() => scoped.ExportAsync(credential, "uri", default));
        permissions.Granted.Add(AppPermissions.ServerProxyServerExport);
        permissions.Granted.Remove(AppPermissions.ServerProxyServerManage);
        await scoped.ExportAsync(credential, "uri", default);
        auth.Role = DeviceRole.Observer;
        await RejectAsync<UnauthorizedAccessException>(() => scoped.ExportAsync(credential, "uri", default));

        using (var model = new ProxyServerViewModel(scoped, (key, _) => key)
        {
            CanRead = true,
            CanManage = true,
            ConfirmAsync = (_, _) => Task.FromResult(true),
        })
        {
            await model.ApplyCommand.ExecuteAsync(null);
            if (model.OutcomeText.Resolve() != "proxy_server.problem.permission_denied")
                throw new InvalidOperationException("A revoked grant must produce a workspace outcome instead of escaping the command.");
        }

        var pending = scoped.StatusAsync(default);
        auth.ServiceId = "https://replacement.invalid";
        auth.NotifyStateChanged();
        await RejectAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        await RejectAsync<InvalidOperationException>(() => scoped.ReadAsync(default));
        lifetime.Cancel();
        await RejectAsync<OperationCanceledException>(() => scoped.ReadAsync(default));
        Console.WriteLine("Proxy Server SDK read, management, export, and session scope passed.");
    }

    public static void VerifyLocalization()
    {
        var language = new PreviewLanguage();
        var transport = DispatchProxy.Create<IServerProxyServer, ProxyServerScopeTransport>();
        using var model = new ProxyServerViewModel(transport, (key, fallback) => ProxyServerLocalization.Resolve(language, key, fallback));
        language.LanguageChanged += (_, _) => model.RefreshLanguage();
        var view = new ProxyServerWorkspace(model);
        var header = view.FindControl<WorkspaceWindowHeader>("Header")
            ?? throw new InvalidOperationException("Proxy Server workspace header is missing.");

        foreach (var (culture, title, refresh) in new[]
        {
            ("zh-CN", "代理服务器", "刷新"),
            ("en-US", "Proxy Server", "Refresh"),
            ("ja-JP", "プロキシサーバー", "更新"),
        })
        {
            language.SetLanguage(culture);
            Dispatcher.UIThread.RunJobs();
            if (header.Title != title || model.Labels("proxy_server.refresh") != refresh
                || model.ServiceStateText.Resolve() == "proxy_server.state.unavailable")
                throw new InvalidOperationException($"Proxy Server did not refresh its {culture} window resources.");
        }
        Console.WriteLine("Proxy Server workspace and shared labels resolved in all three languages.");
        VerifyCredentialDraft(transport);
    }

    private static void VerifyCredentialDraft(IServerProxyServer transport)
    {
        using var model = new ProxyServerViewModel(transport, (key, _) =>
            key == "proxy_server.delete_subscription_warning" ? "{0} {1}" : key) { CanManage = true };
        var principal = new ProxyServerPrincipal(Guid.NewGuid(), "Team", null, 1, new string('A', 64));
        var other = principal with { Id = Guid.NewGuid(), DisplayName = "Other", CredentialCount = 0 };
        model.Principals.Add(principal);
        model.Principals.Add(other);
        model.SelectedPrincipal = other;
        model.ConfirmAsync = (_, _) =>
        {
            model.SelectedPrincipal = principal;
            return Task.FromResult(true);
        };
        model.DeletePrincipalCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        if (model.SelectedPrincipal != principal)
            throw new InvalidOperationException("Principal deletion must confirm the selected record.");
        model.SelectedPrincipal = other;
        var row = new ProxyServerSubscription(Guid.NewGuid(), Guid.NewGuid(), ["uri"], DateTimeOffset.UtcNow,
            null, true, new string('B', 64));
        model.SelectedSubscription = row;
        var shown = false;
        model.ConfirmAsync = (_, message) =>
        {
            shown = message.Resolve() == $"{row.Id} {row.CredentialId}";
            model.SelectedSubscription = null;
            return Task.FromResult(true);
        };
        model.DeleteSubscriptionCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        if (!shown || model.HasRevokedSubscription)
            throw new InvalidOperationException("Subscription deletion must confirm the selected subscription and credential.");
        var inbound = new ProxyServerInbound(Guid.NewGuid(), "A", ProxyServerProtocol.VlessReality,
            "0.0.0.0", 24443, "example.invalid", 24443, "example.invalid");
        model.Inbounds.Add(inbound);
        model.Inbounds.Add(inbound with { Id = Guid.NewGuid(), Protocol = ProxyServerProtocol.Trojan });
        var expires = new DateTimeOffset(2032, 1, 30, 18, 24, 51, 37, TimeSpan.Zero);
        var original = new ProxyServerCredential(Guid.NewGuid(), principal.Id, "Device", [inbound.Id], true, expires, true, new string('A', 64), 0);
        model.SelectedCredential = original;
        var prompted = false;
        model.ConfirmAsync = (_, _) =>
        {
            prompted = true;
            model.SelectedCredential = original with { Id = Guid.NewGuid() };
            return Task.FromResult(true);
        };
        // The transport fixture rejects any deletion if the command crosses the confirmation boundary.
        model.DeleteCredentialCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        if (!prompted || model.SelectedCredential == original)
            throw new InvalidOperationException("Changing the selection must invalidate a credential confirmation.");
        model.SelectedCredential = original;
        if (model.SelectedPrincipal != other || model.CredentialOwner != principal || !model.CanSaveCredential ||
            model.CredentialExpiresAt != expires.ToString("O") || model.HasUnsavedChanges)
            throw new InvalidOperationException("Selecting a credential changed the principal or draft.");
        model.SelectedPrincipal = principal;
        model.SelectedPrincipal = other;
        if (model.CredentialOwner != principal) throw new InvalidOperationException("List selection changed ownership.");
        model.CredentialGrants[1].IsSelected = true;
        if (!model.HasUnsavedChanges) throw new InvalidOperationException("Changing a grant did not mark the draft.");
        Expect("grants_hint");
        model.CredentialGrants[1].IsSelected = false;
        model.CredentialGrants[0].IsSelected = false;
        Expect("grants_required");
        model.CredentialGrants[0].IsSelected = true;
        model.CredentialExpiresAt = "2031-02-29";
        Expect("expiry_invalid");
        model.CredentialExpiresAt = "2032-02-29";
        if (!model.CanSaveCredential) throw new InvalidOperationException("Corrected date still blocked.");
        model.SelectedCredential = original with { PrincipalId = Guid.NewGuid() };
        Expect("principal_required");
        model.SelectedCredential = original with { InboundIds = [inbound.Id, Guid.NewGuid()] };
        Expect("grant_missing");
        Console.WriteLine("PASS: credential owner isolation, expiry and grant validation.");
        model.SelectedCredential = original;
        model.BeginEditor("CredentialEditor");
        model.CredentialOwner = other;
        model.CredentialName = "Unsaved";
        model.CredentialGrants[0].IsSelected = false;
        model.EndEditor();
        if (model.CredentialName != original.Name || !model.HasUnsavedChanges)
            throw new InvalidOperationException("Closing lost the draft or leaked it into other actions.");
        model.SelectedCredential = original with { Id = Guid.NewGuid(), Name = "Other" };
        model.BeginEditor("CredentialEditor");
        if (model.HasEditorChanges || model.CredentialName != "Other") throw new InvalidOperationException("Draft crossed records.");
        model.EndEditor();
        model.SelectedCredential = original;
        model.BeginEditor("CredentialEditor");
        if (model.CredentialGrants[0].IsSelected || model.CredentialOwner != other)
            throw new InvalidOperationException("Reopening lost the draft.");
        if (model.DiscardEditorAsync(() => Task.FromResult(false)).GetAwaiter().GetResult()
            || model.CredentialName != "Unsaved" || !model.HasUnsavedChanges)
            throw new InvalidOperationException("Cancelling discard lost the draft.");
        if (!model.DiscardEditorAsync(() => Task.FromResult(true)).GetAwaiter().GetResult()
            || model.CredentialName != original.Name || model.CredentialOwner != principal
            || !model.CredentialGrants[0].IsSelected || model.HasUnsavedChanges)
            throw new InvalidOperationException("Discard did not restore the credential and its grants.");
        model.EndEditor();
        model.NewInboundCommand.Execute(null);
        model.BeginEditor("InboundEditor");
        var port = model.ListenPort;
        model.ListenPort = "12345";
        model.ListenPort = port;
        if (model.HasUnsavedChanges || !model.DiscardEditorAsync(() => throw new InvalidOperationException("Unchanged form prompted.")).Result)
            throw new InvalidOperationException("Reverted edit should close immediately.");
        model.EndEditor();
        model.BeginEditor("BaseUrlEditor");
        model.SubscriptionBaseUrl = "https://example.invalid";
        var pending = new TaskCompletionSource<bool>();
        var previous = model.DiscardEditorAsync(() => pending.Task);
        model.EndEditor();
        model.BeginEditor("PrincipalEditor");
        model.PrincipalName = "New owner";
        pending.SetResult(true);
        if (previous.GetAwaiter().GetResult() || model.PrincipalName != "New owner" || !model.HasUnsavedChanges)
            throw new InvalidOperationException("A late discard affected a different form.");
        model.EndEditor();
        model.SubscriptionBaseUrl = "https://changed.invalid";
        model.BeginEditor("BaseUrlEditor");
        if (!model.HasEditorConflict || model.CanEdit || model.SubscriptionBaseUrl != "https://changed.invalid")
            throw new InvalidOperationException("Stale local URL overlaid a newer server value.");
        if (!model.DiscardEditorAsync(() => Task.FromResult(true)).GetAwaiter().GetResult()
            || model.HasEditorConflict || !model.CanEdit || !model.HasUnsavedChanges)
            throw new InvalidOperationException("Resolving a URL conflict affected the principal draft.");
        model.EndEditor();
        model.BeginEditor("PrincipalEditor");
        if (model.PrincipalName != "New owner") throw new InvalidOperationException("Unrelated draft disappeared.");
        model.EndEditor();
        Console.WriteLine("PASS: editor cancellation, discard, reverted edits, stale records and late confirmation.");

        void Expect(string error)
        {
            if (model.CanSaveCredential || model.CredentialFeedback.Resolve() != "proxy_server." + error)
                throw new InvalidOperationException($"Expected {error}, got {model.CredentialFeedback.Resolve()}.");
            model.SaveCredentialCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            if (model.OutcomeText.Resolve() != "proxy_server." + error)
                throw new InvalidOperationException($"Save did not report {error} before transport.");
        }
    }

    private sealed class PreviewLanguage : ISystemLanguage
    {
        public string CurrentLanguage { get; private set; } = "en-US";
        public event EventHandler<SystemLanguageChangedEventArgs>? LanguageChanged;

        public void SetLanguage(string language)
        {
            var previous = CurrentLanguage;
            CurrentLanguage = language;
            LanguageChanged?.Invoke(this, new(previous, language));
        }
    }

    private static async Task RejectAsync<T>(Func<Task> operation) where T : Exception
    {
        try { await operation(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private sealed class ExportHandler(WorkspaceLoginFixture auth) : HttpMessageHandler
    {
        private int calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri?.Host != "replacement.invalid" || request.Headers.Authorization?.Parameter != "fixture-access")
                throw new InvalidDataException("Unexpected export request.");
            var response = new HttpResponseMessage(++calls == 1 ? HttpStatusCode.TemporaryRedirect : HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new ProxyServerExport("uri", "fixture")),
            };
            if (calls == 1) response.Headers.Location = new Uri("https://other.invalid/export");
            if (calls == 2) response.RequestMessage = new HttpRequestMessage(HttpMethod.Post, "https://other.invalid/export");
            if (calls == 3) auth.Address = "https://other.invalid/";
            return Task.FromResult(response);
        }
    }

    private static async Task VerifyRetirementAsync(IAuthSession session)
    {
        foreach (var interruption in new[] { false, true })
        {
            using var handler = new RetirementHandler(interruption);
            using var http = new HttpClient(handler);
            var client = new RemoteProxyServerClient(http, session);
            await RejectAsync<ArgumentException>(() => client.ReadRetirementReceiptAsync("../invalid", default));
            using var model = new ProxyServerViewModel(client, (key, _) => key);
            // Package activation fetches the snapshot before it requests management access.
            await model.RefreshCommand.ExecuteAsync(null);
            if (model.CanEdit || model.ShowRetirement) throw new InvalidOperationException("Read-only ledger action.");
            var enabled = false;
            var visible = false;
            model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(model.CanEdit)) enabled = model.CanEdit;
                if (e.PropertyName == nameof(model.ShowRetirement)) visible = model.ShowRetirement;
            };
            model.CanManage = true;
            if (!enabled || !visible) throw new InvalidOperationException("Empty ledger action unavailable after permission grant.");
            model.ConfirmAsync = (_, _) => Task.FromResult(false);
            await model.RetireLedgerCommand.ExecuteAsync(null);
            model.ConfirmAsync = (_, _) => Task.FromResult(true);
            handler.Stale = true;
            await model.RetireLedgerCommand.ExecuteAsync(null);
            if (handler.Reviews != 2 || handler.Submissions != 0) throw new InvalidOperationException("Stale retirement.");
            handler.Stale = false;
            model.ConfirmAsync = (_, _) => { model.CanManage = false; return Task.FromResult(true); };
            await model.RetireLedgerCommand.ExecuteAsync(null);
            if (enabled || visible || handler.Submissions != 0) throw new InvalidOperationException("Lost controller retained ledger access.");
            model.CanManage = true;
            model.ConfirmAsync = (_, _) => Task.FromResult(true);
            await model.RetireLedgerCommand.ExecuteAsync(null);
            if (handler.Submissions != 1 || handler.Lookups != (interruption ? 1 : 0) ||
                model.Snapshot?.Configuration.Revision != 5 || model.ShowRetirement ||
                model.OutcomeText.Resolve() != "proxy_server.retire_done") throw new InvalidOperationException("Unverified retirement.");
        }
        Console.WriteLine("PASS desktop retirement checks cancellation, drift, revoked access and lost response recovery without resubmission.");
        using var offline = new RetirementHandler(false);
        using var connection = new HttpClient(offline);
        using var handoff = new ProxyServerViewModel(new RemoteProxyServerClient(connection, session), (key, _) => key)
        {
            CanManage = true
        };
        await handoff.RefreshCommand.ExecuteAsync(null);
        var shown = 0;
        var valid = false;
        handoff.ShowInboundCodeAsync = (code, current) =>
        {
            shown++;
            valid = current() && code.AuthorizationId == offline.Code && code.TitleKey == "proxy_server.retire_handoff"
                && code.PlanId == $"uplan-{code.RecordId:N}" && !code.ToString().Contains(offline.Code);
            handoff.CanManage = false;
            valid &= !current();
            return Task.CompletedTask;
        };
        handoff.ConfirmAsync = (_, _) => Task.FromResult(false);
        await handoff.AuthorizeRetirementUninstallCommand.ExecuteAsync(null);
        offline.Stale = true;
        handoff.ConfirmAsync = (_, _) => Task.FromResult(true);
        await handoff.AuthorizeRetirementUninstallCommand.ExecuteAsync(null);
        if (shown != 0 || offline.Grants != 0) throw new InvalidOperationException("Stale or cancelled retirement accepted.");
        offline.Stale = false;
        handoff.ConfirmAsync = (title, _) => Task.FromResult(title.Resolve() == "proxy_server.retire_handoff");
        await handoff.AuthorizeRetirementUninstallCommand.ExecuteAsync(null);
        if (shown != 1 || !valid || offline.Reviews != 3 || offline.Grants != 1 || offline.Revocations != 1 ||
            offline.Submissions != 0 || handoff.Snapshot?.Configuration.Revision != 4)
            throw new InvalidOperationException("Uninstall retirement escaped scope or changed the live ledger.");
        Console.WriteLine("PASS desktop stage six empty ledger handoff checks plan binding, cancellation, drift, access loss and close revocation.");
    }

    private sealed class RetirementHandler(bool interruption) : HttpMessageHandler
    {
        public bool Stale;
        public int Reviews, Submissions, Lookups, Grants, Revocations;
        public string Code = "";
        private bool _offline;
        private InboundRetirementReview? _review;
        private InboundRetirementReceipt? _receipt;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri?.Host != "fixture.invalid" || request.Headers.Authorization?.Parameter != "fixture-access" ||
                request.Headers.Contains("Idempotency-Key")) throw new InvalidOperationException();
            var path = request.RequestUri.PathAndQuery;
            if (request.Method == HttpMethod.Get && path == ProxyServerRoutes.Configuration)
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new ProxyServerSnapshot(new(_receipt == null ? 4 : 5, []), [], [], [],
                    new(true, true, true, false, "fixture", null, true, null),
                    new(true, "linux", "x64", "fixture", [], false, false, true, true, true, true), null, null)) };
            if (request.Method == HttpMethod.Post && path is ProxyServerRoutes.RetirementReview or ProxyServerRoutes.RetirementUninstallReview &&
                request.Content == null)
            {
                _offline = path == ProxyServerRoutes.RetirementUninstallReview;
                Reviews++;
                _review = new($"uplan-{Guid.NewGuid():N}", Stale ? 3 : 4, 7, new string('A', 64),
                    DateTimeOffset.UtcNow.AddMinutes(3).ToUnixTimeSeconds(), new string('B', 64));
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(_review) };
            }
            if (request.Method == HttpMethod.Post && path == ProxyServerRoutes.RetirementUninstallAuthorize && _offline &&
                _review != null && request.Content != null &&
                await request.Content.ReadFromJsonAsync<ConfirmInboundRetirement>(ct) == new ConfirmInboundRetirement(_review, true))
            {
                Grants++;
                Code = "inr-" + _review.PlanId[6..] + "-" + new string('a', 64);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new InboundRetirementAuthorization(
                    _review.PlanId, Code, DateTimeOffset.UtcNow.AddMinutes(2))) };
            }
            if (request.Method == HttpMethod.Post && path == ProxyServerRoutes.RetirementUninstallRevoke && _offline &&
                request.Content != null && await request.Content.ReadFromJsonAsync<RevokeInboundRetirement>(ct) == new RevokeInboundRetirement(Code))
            {
                Revocations++;
                return new(HttpStatusCode.NoContent);
            }
            if (request.Method == HttpMethod.Post && path == ProxyServerRoutes.RetirementConfirm && !_offline && _review != null &&
                request.Content != null && await request.Content.ReadFromJsonAsync<ConfirmInboundRetirement>(ct) == new ConfirmInboundRetirement(_review, true))
            {
                Submissions++;
                _receipt = new(_review.PlanId, 5, 7);
                if (interruption) throw new HttpRequestException("Disconnected after commit.");
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(_receipt) };
            }
            if (_receipt != null && request.Method == HttpMethod.Get &&
                path == ProxyServerRoutes.Retirement + "/receipts/" + _receipt.PlanId)
            {
                Lookups++;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(_receipt) };
            }
            throw new InvalidOperationException();
        }
    }

    private static async Task VerifyDraftHandoffAsync(IAuthSession session)
    {
        var item = new ProxyServerInbound(Guid.NewGuid(), "Old", ProxyServerProtocol.Trojan,
            "127.0.0.1", 25443, "a.example.com", 443, "a.example.com", Guid.NewGuid(), Enabled: false);
        using var handler = new DraftHandoffHandler(item);
        using var http = new HttpClient(handler);
        using var model = new ProxyServerViewModel(new RemoteProxyServerClient(http, session), (key, _) => key)
        {
            CanManage = true
        };
        await model.RefreshCommand.ExecuteAsync(null);
        model.SelectedInbound = model.Inbounds.Single();
        var shown = 0;
        var valid = false;
        model.ShowInboundCodeAsync = (grant, allowed) =>
        {
            shown++;
            valid = allowed() && grant.AuthorizationId == handler.Code && grant.RecordId == item.Id &&
                grant.TitleKey == "proxy_server.draft_handoff" && !grant.ToString().Contains(handler.Code);
            model.SelectedInbound = null;
            valid &= !allowed();
            return Task.CompletedTask;
        };
        model.ConfirmAsync = (_, _) => Task.FromResult(false);
        await model.AuthorizeDraftUninstallCommand.ExecuteAsync(null);
        model.ConfirmAsync = (_, _) => Task.FromResult(true);
        handler.WrongRevision = true;
        await model.AuthorizeDraftUninstallCommand.ExecuteAsync(null);
        model.SelectedInbound = item with { Enabled = true };
        await model.AuthorizeDraftUninstallCommand.ExecuteAsync(null);
        if (handler.Reviews != 2 || handler.Authorizations != 0 || shown != 0 || model.CanHandOffDraft)
            throw new InvalidOperationException("Draft authorization ignored consent, revision binding, or enabled state.");
        model.SelectedInbound = item;
        handler.WrongRevision = false;
        await model.AuthorizeDraftUninstallCommand.ExecuteAsync(null);
        if (handler.Authorizations != 1 || handler.Revocations != 1 || shown != 1 || !valid ||
            model.OutcomeText.Resolve() != "proxy_server.uninstall_closed")
            throw new InvalidOperationException("Unused draft approval was not revoked.");
        Console.WriteLine("PASS draft HTTPS routing, configuration revision binding, cancellation, selection loss and revoke.");
    }

    private sealed class DraftHandoffHandler(ProxyServerInbound item) : HttpMessageHandler
    {
        public readonly string Code = $"ind-{item.Id:N}-" + new string('a', 64);
        public int Reviews, Authorizations, Revocations;
        public bool WrongRevision;
        private InboundDraftReview? _review;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get && request.RequestUri?.PathAndQuery == ProxyServerRoutes.Configuration)
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new ProxyServerSnapshot(new(2, [item]), [], [], [],
                    new(true, true, true, false, "fixture", null, true, null),
                    new(true, "linux", "x64", "fixture", [], false, false, true, true, true, true), null, null)) };
            if (request.Method != HttpMethod.Post || request.RequestUri?.Host != "fixture.invalid" ||
                request.Headers.Authorization?.Parameter != "fixture-access" || request.Headers.Contains("Idempotency-Key"))
                throw new InvalidOperationException();
            var path = request.RequestUri.PathAndQuery;
            var root = ProxyServerRoutes.Drafts + $"/{item.Id:D}/uninstall/";
            if (path == root + "review" && request.Content == null)
            {
                Reviews++;
                _review = new($"uplan-{Guid.NewGuid():N}", item.Id, item.Name, WrongRevision ? 3 : 2, item.CertificateId, false, new string('A', 64),
                    DateTimeOffset.UtcNow.AddMinutes(3).ToUnixTimeSeconds(), new string('F', 64));
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(_review) };
            }
            if (path == root + "authorize" && _review != null && request.Content != null &&
                await request.Content.ReadFromJsonAsync<AuthorizeInboundDraft>(ct) == new AuthorizeInboundDraft(_review, true))
            {
                Authorizations++;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new InboundDraftAuthorization(
                    _review.PlanId, item.Id, Code, DateTimeOffset.UtcNow.AddMinutes(2))) };
            }
            if (path == ProxyServerRoutes.Drafts + "/uninstall/revoke" && request.Content != null &&
                await request.Content.ReadFromJsonAsync<RevokeInboundDraft>(ct) == new RevokeInboundDraft(Code))
            {
                Revocations++;
                return new(HttpStatusCode.NoContent);
            }
            throw new InvalidOperationException();
        }
    }

    private static async Task VerifySubscriptionHandoffAsync(IAuthSession session)
    {
        var item = new ProxyServerSubscription(Guid.NewGuid(), Guid.NewGuid(), ["uri"], DateTimeOffset.UtcNow, null, true, new string('A', 64));
        using var handler = new SubscriptionHandoffHandler(item);
        using var http = new HttpClient(handler);
        using var model = new ProxyServerViewModel(new RemoteProxyServerClient(http, session), (key, _) => key)
        {
            CanManage = true, SelectedSubscription = item
        };
        var shown = 0;
        var valid = false;
        model.ShowInboundCodeAsync = (grant, allowed) =>
        {
            shown++;
            valid = allowed() && grant.AuthorizationId == handler.Code && grant.RecordId == item.Id &&
                grant.TitleKey == "proxy_server.subscription_handoff" && !grant.ToString().Contains(handler.Code);
            model.SelectedSubscription = null;
            valid &= !allowed();
            return Task.CompletedTask;
        };
        model.ConfirmAsync = (_, _) => Task.FromResult(false);
        await model.AuthorizeSubscriptionUninstallCommand.ExecuteAsync(null);
        model.ConfirmAsync = (_, _) => Task.FromResult(true);
        handler.WrongCredential = true;
        await model.AuthorizeSubscriptionUninstallCommand.ExecuteAsync(null);
        model.SelectedSubscription = item with { Revoked = false };
        await model.AuthorizeSubscriptionUninstallCommand.ExecuteAsync(null);
        if (handler.Reviews != 2 || handler.Authorizations != 0 || shown != 0 || model.CanHandOffSubscription)
            throw new InvalidOperationException("Subscription authorization ignored consent, credential binding, or revocation.");
        model.SelectedSubscription = item;
        handler.WrongCredential = false;
        await model.AuthorizeSubscriptionUninstallCommand.ExecuteAsync(null);
        if (handler.Authorizations != 1 || handler.Revocations != 1 || shown != 1 || !valid ||
            model.OutcomeText.Resolve() != "proxy_server.uninstall_closed")
            throw new InvalidOperationException("Unused subscription approval was not revoked.");
        Console.WriteLine("PASS subscription HTTPS routing, credential binding, cancellation, selection loss and revoke.");
    }

    private sealed class SubscriptionHandoffHandler(ProxyServerSubscription item) : HttpMessageHandler
    {
        public readonly string Code = $"ins-{item.Id:N}-" + new string('a', 64);
        public int Reviews, Authorizations, Revocations;
        public bool WrongCredential;
        private InboundSubscriptionReview? _review;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method != HttpMethod.Post || request.RequestUri?.Host != "fixture.invalid" ||
                request.Headers.Authorization?.Parameter != "fixture-access" || request.Headers.Contains("Idempotency-Key"))
                throw new InvalidOperationException();
            var path = request.RequestUri.PathAndQuery;
            var root = ProxyServerRoutes.Subscriptions + $"/{item.Id:D}/uninstall/";
            if (path == root + "review" && request.Content == null)
            {
                Reviews++;
                _review = new($"uplan-{Guid.NewGuid():N}", item.Id, WrongCredential ? Guid.NewGuid() : item.CredentialId, item.RemovalRevision,
                    DateTimeOffset.UtcNow.AddMinutes(3).ToUnixTimeSeconds(), new string('F', 64));
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(_review) };
            }
            if (path == root + "authorize" && _review != null && request.Content != null &&
                await request.Content.ReadFromJsonAsync<AuthorizeInboundSubscription>(ct) == new AuthorizeInboundSubscription(_review, true))
            {
                Authorizations++;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new InboundSubscriptionAuthorization(
                    _review.PlanId, item.Id, Code, DateTimeOffset.UtcNow.AddMinutes(2))) };
            }
            if (path == ProxyServerRoutes.Subscriptions + "/uninstall/revoke" && request.Content != null &&
                await request.Content.ReadFromJsonAsync<RevokeInboundSubscription>(ct) == new RevokeInboundSubscription(Code))
            {
                Revocations++;
                return new(HttpStatusCode.NoContent);
            }
            throw new InvalidOperationException();
        }
    }

    private static async Task VerifyPrincipalHandoffAsync(IAuthSession session)
    {
        var item = new ProxyServerPrincipal(Guid.NewGuid(), "Team", "linked", 0, new string('A', 64));
        using var handler = new PrincipalHandler(item);
        using var http = new HttpClient(handler);
        using var model = new ProxyServerViewModel(new RemoteProxyServerClient(http, session), (key, _) => key)
        {
            CanManage = true, SelectedPrincipal = item
        };
        var shown = 0;
        var valid = false;
        model.ShowInboundCodeAsync = (grant, allowed) =>
        {
            shown++;
            valid = allowed() && grant.AuthorizationId == handler.Code && grant.RecordId == item.Id &&
                grant.TitleKey == "proxy_server.principal_handoff" && !grant.ToString().Contains(handler.Code);
            model.SelectedPrincipal = null;
            valid &= !allowed();
            return Task.CompletedTask;
        };
        model.ConfirmAsync = (_, _) => Task.FromResult(false);
        await model.AuthorizePrincipalUninstallCommand.ExecuteAsync(null);
        model.ConfirmAsync = (_, _) => Task.FromResult(true);
        handler.WrongAccount = true;
        await model.AuthorizePrincipalUninstallCommand.ExecuteAsync(null);
        model.SelectedPrincipal = item with { CredentialCount = 1 };
        await model.AuthorizePrincipalUninstallCommand.ExecuteAsync(null);
        if (handler.Reviews != 2 || handler.Authorizations != 0 || shown != 0 || model.CanHandOffPrincipal)
            throw new InvalidOperationException("Principal authorization ignored consent, ownership, or credentials.");
        model.SelectedPrincipal = item;
        handler.WrongAccount = false;
        await model.AuthorizePrincipalUninstallCommand.ExecuteAsync(null);
        if (handler.Authorizations != 1 || handler.Revocations != 1 || shown != 1 || !valid ||
            model.OutcomeText.Resolve() != "proxy_server.uninstall_closed")
            throw new InvalidOperationException("Unused principal approval was not revoked.");
        Console.WriteLine("PASS principal HTTPS routing, account binding, cancellation, selection loss and revoke.");
    }

    private sealed class PrincipalHandler(ProxyServerPrincipal item) : HttpMessageHandler
    {
        public readonly string Code = $"inp-{item.Id:N}-" + new string('a', 64);
        public int Reviews, Authorizations, Revocations;
        public bool WrongAccount;
        private InboundPrincipalReview? _review;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method != HttpMethod.Post || request.RequestUri?.Host != "fixture.invalid" ||
                request.Headers.Authorization?.Parameter != "fixture-access" || request.Headers.Contains("Idempotency-Key"))
                throw new InvalidOperationException();
            var path = request.RequestUri.PathAndQuery;
            var root = ProxyServerRoutes.Principals + $"/{item.Id:D}/uninstall/";
            if (path == root + "review" && request.Content == null)
            {
                Reviews++;
                _review = new($"uplan-{Guid.NewGuid():N}", item.Id, item.DisplayName, WrongAccount ? null : item.RelaxKonOSUserId, item.RemovalRevision,
                    DateTimeOffset.UtcNow.AddMinutes(3).ToUnixTimeSeconds(), new string('F', 64));
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(_review) };
            }
            if (path == root + "authorize" && _review != null && request.Content != null &&
                await request.Content.ReadFromJsonAsync<AuthorizeInboundPrincipal>(ct) == new AuthorizeInboundPrincipal(_review, true))
            {
                Authorizations++;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new InboundPrincipalAuthorization(
                    _review.PlanId, item.Id, Code, DateTimeOffset.UtcNow.AddMinutes(2))) };
            }
            if (path == ProxyServerRoutes.Principals + "/uninstall/revoke" && request.Content != null &&
                await request.Content.ReadFromJsonAsync<RevokeInboundPrincipal>(ct) == new RevokeInboundPrincipal(Code))
            {
                Revocations++;
                return new(HttpStatusCode.NoContent);
            }
            throw new InvalidOperationException();
        }
    }

    private static async Task VerifyInboundHandoffAsync(IAuthSession session)
    {
        var item = new ProxyServerCredential(Guid.NewGuid(), Guid.NewGuid(), "Device", [], false, null, false, new string('B', 64), 0);
        using var handler = new InboundHandler(item);
        using var http = new HttpClient(handler);
        using var model = new ProxyServerViewModel(new RemoteProxyServerClient(http, session), (key, _) => key)
        {
            CanManage = true, SelectedCredential = item
        };
        var shown = 0;
        var valid = false;
        model.ShowInboundCodeAsync = (grant, allowed) =>
        {
            shown++;
            valid = allowed() && grant.AuthorizationId == handler.Code;
            model.SelectedCredential = item with { Id = Guid.NewGuid() };
            valid &= !allowed();
            return Task.CompletedTask;
        };
        model.ConfirmAsync = (_, _) => Task.FromResult(false);
        await model.AuthorizeCredentialUninstallCommand.ExecuteAsync(null);
        model.ConfirmAsync = (_, _) =>
        {
            model.SelectedCredential = item with { Id = Guid.NewGuid() };
            return Task.FromResult(true);
        };
        await model.AuthorizeCredentialUninstallCommand.ExecuteAsync(null);
        model.SelectedCredential = item with { Enabled = true };
        await model.AuthorizeCredentialUninstallCommand.ExecuteAsync(null);
        if (handler.Reviews != 2 || handler.Authorizations != 0 || shown != 0 || model.CanHandOffCredential)
            throw new InvalidOperationException("Cancelled, changed or enabled target reached handoff.");
        model.SelectedCredential = item;
        model.ConfirmAsync = (_, _) => Task.FromResult(true);
        await model.AuthorizeCredentialUninstallCommand.ExecuteAsync(null);
        if (handler.Authorizations != 1 || handler.Revocations != 1 || shown != 1 || !valid ||
            model.OutcomeText.Resolve() != "proxy_server.uninstall_closed")
            throw new InvalidOperationException("An unused handoff must be hidden and revoked exactly once.");
        handler.WrongPlan = true;
        model.SelectedCredential = item;
        await model.AuthorizeCredentialUninstallCommand.ExecuteAsync(null);
        if (handler.Authorizations != 2 || handler.Revocations != 2 || shown != 1)
            throw new InvalidOperationException("A substituted plan was displayed or left unrevoked.");
        Console.WriteLine("PASS inbound credential HTTPS routing, cancellation, late selection, hidden grant and revoke.");
    }

    private sealed class InboundHandler(ProxyServerCredential item) : HttpMessageHandler
    {
        public readonly string Code = $"inc-{item.Id:N}-" + new string('a', 64);
        public int Reviews, Authorizations, Revocations;
        public bool WrongPlan;
        private InboundCredentialReview? _review;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method != HttpMethod.Post || request.RequestUri?.Host != "fixture.invalid" ||
                request.Headers.Authorization?.Parameter != "fixture-access" || request.Headers.Contains("Idempotency-Key"))
                throw new InvalidOperationException();
            var path = request.RequestUri.PathAndQuery;
            var root = ProxyServerRoutes.Credentials + $"/{item.Id:D}/uninstall/";
            if (path == root + "review" && request.Content == null)
            {
                Reviews++;
                _review = new($"uplan-{Guid.NewGuid():N}", item.Id, item.Name, item.RemovalRevision,
                    DateTimeOffset.UtcNow.AddMinutes(3).ToUnixTimeSeconds(), new string('F', 64));
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(_review) };
            }
            if (path == root + "authorize" && _review != null && request.Content != null &&
                await request.Content.ReadFromJsonAsync<AuthorizeInboundCredential>(ct) == new AuthorizeInboundCredential(_review, true))
            {
                Authorizations++;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new InboundCredentialAuthorization(
                    WrongPlan ? $"uplan-{Guid.NewGuid():N}" : _review.PlanId, item.Id, Code, DateTimeOffset.UtcNow.AddMinutes(2))) };
            }
            if (path == ProxyServerRoutes.Credentials + "/uninstall/revoke" && request.Content != null &&
                await request.Content.ReadFromJsonAsync<RevokeInboundCredential>(ct) == new RevokeInboundCredential(Code))
            {
                Revocations++;
                return new(HttpStatusCode.NoContent);
            }
            throw new InvalidOperationException();
        }
    }

    private sealed class Handler : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string Key)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.Host != "fixture.invalid" || request.Headers.Authorization?.Parameter != "fixture-access")
                throw new InvalidOperationException("Proxy Server must use the captured server and its authenticated token.");
            if ((request.Method == HttpMethod.Delete || request.RequestUri.AbsolutePath.EndsWith("/removal/apply", StringComparison.Ordinal)) &&
                (request.Content is null ||
                await request.Content.ReadFromJsonAsync<DeleteProxyServerRecord>(RelaxKonOsJsonOptions.Default, cancellationToken)
                    != new DeleteProxyServerRecord(true, new string('A', 64))))
                throw new InvalidOperationException("Deletion must transmit the reviewed revision and confirmation.");
            Requests.Add((request.Method, request.RequestUri.AbsolutePath, request.Headers.GetValues("Idempotency-Key").Single()));
            return new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = JsonContent.Create(new ProxyOperationAcceptedDto(Guid.NewGuid()), options: RelaxKonOsJsonOptions.Default),
            };
        }
    }
}

public class ProxyServerScopeAuthFixture : EventAlertsAuthFixture
{
    public DeviceRole Role { get; set; } = DeviceRole.Controller;

    protected override object? Invoke(MethodInfo? method, object?[]? args) =>
        method?.Name == "get_AssignedRole" ? Role : base.Invoke(method, args);
}

public class ProxyServerScopeTransport : DispatchProxy
{
    protected override object Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        nameof(IServerProxyServer.ReadAsync) => Task.FromResult(new ProxyServerSnapshot(new(0, [], null), [], [], [],
            new(true, true, true, false, "fixture", null, true, null),
            new(true, "linux", "x64", "fixture", [], false, false, true, true, true, true), 0, null)),
        nameof(IServerProxyServer.ApplyAsync) => Task.FromResult(new ProxyOperationAcceptedDto(Guid.NewGuid())),
        nameof(IServerProxyServer.ExportAsync) => Task.FromResult(new ProxyServerExport("uri", "fixture")),
        nameof(IServerProxyServer.StatusAsync) => WaitForCancellationAsync((CancellationToken)args![0]!),
        _ => throw new NotSupportedException(method?.Name),
    };

    private static async Task<ProxyServerStatus> WaitForCancellationAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        throw new InvalidOperationException("The old request must be cancelled.");
    }
}

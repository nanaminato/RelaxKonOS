using RelaxKonOS.App.Registry;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using RelaxKonOS.Client.Apps.Registry;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Registry;
using RelaxKonOS.Protocol.Workspace;

internal static class ServerRuntimeClientChecks
{
    public static async Task RunAsync(RelaxKonOS.Client.Services.ShellSettings settings)
    {
        var instance = Guid.NewGuid(); var actor = Guid.NewGuid();
        var session = System.Reflection.DispatchProxy.Create<IAuthSession, RuntimeRecoverySessionProxy>();
        var state = (PresentationSessionProxy)(object)session;
        state.Values["State"] = AuthSessionState.Authenticated;
        state.Values["CurrentUser"] = new UserDto(actor, "administrator", HostPlatformKind.Windows, "administrator", DateTimeOffset.UtcNow, null);
        state.Values["Tokens"] = new AuthTokens("test-token", "test-refresh", DateTimeOffset.UtcNow.AddHours(1), DateTimeOffset.UtcNow.AddHours(2));
        state.Values["EffectiveBaseUrl"] = "https://runtime.test";
        state.Values["ServiceId"] = "https://runtime.test";
        using var handler = new Handler(instance);
        using var http = new HttpClient(handler);
        var client = new ServerRuntimeRegistryClient(http, session, new Grant(), instance);
        var fields = await client.ListValuesAsync(RegistryScope.Server, "Server\\Runtime");
        Check(fields.Count == 4 && fields.All(field => field.Address.OwnerUserId is null && field.Address.ScopeId == instance && !field.Schema.CanDelete && !field.Schema.CanRename),
            "Server fields must target the instance without a fictional user.");
        var sessionValid = fields.Single(field => field.Name == "sessionValid");
        Check(sessionValid.ValueType == RegistryValueType.Boolean && sessionValid.Schema.Editor == RegistryEditorKind.Boolean
            && sessionValid.DesiredValue.GetBoolean() && sessionValid.Schema.DefaultValue!.Value.GetBoolean(),
            "Session valid is a default-enabled boolean server setting.");
        var toggle = new RegistryValueDialogViewModel(RegistryEntryRow.From(sessionValid), client, _ => { }, _ => { });
        toggle.BooleanValue = false;
        await toggle.SaveCommand.ExecuteAsync(null);
        Check(toggle.Error is null && handler.Last is { Name: "sessionValid" } && !handler.Last.Value.GetBoolean(),
            "Session valid toggle saves a boolean through the authorized server route.");
        var row = RegistryEntryRow.From(fields.Single(field => field.Name == "registryFlushDelayMilliseconds"));
        var model = new RegistryValueDialogViewModel(row, client, _ => { }, _ => { });
        Check(!model.HasChanges, "The loaded value must be clean.");
        var before = handler.Last;
        await model.SaveCommand.ExecuteAsync(null);
        Check(ReferenceEquals(handler.Last, before), "Saving an unchanged value must not write a new revision.");
        model.NumberValue = 1200;
        await model.SaveCommand.ExecuteAsync(null);
        Check(model.Error is null && handler.Last is { InstanceId: var expected, Name: "registryFlushDelayMilliseconds", ExpectedRevision: 1 } && expected == instance && handler.Last.Value.GetInt32() == 1200,
            "The server editor must preserve instance identity and revision.");
        var window = new Window { Width = 600, Height = 320, Content = new RegistryValueDialogView { DataContext = model } };
        window.Show(); Dispatcher.UIThread.RunJobs();
        var output = Path.Combine(AppContext.BaseDirectory, "layout-qa"); Directory.CreateDirectory(output);
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(600, 320));
        bitmap.Render(window); bitmap.Save(Path.Combine(output, "server-runtime-editor.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        window.Close();
        using var recoveryHandler = new RecoveryHandler(instance);
        using var recoveryHttp = new HttpClient(recoveryHandler);
        var broker = new HostElevationBroker(recoveryHttp, session, null!, new RelaxKonOS.Client.Services.UsageMemoryStore(
            Path.Combine(output, "runtime-recovery-memory.json")));
        var recovery = new ServerRuntimeRegistryClient(recoveryHttp, session, broker, instance);
        var loaded = await recovery.ListValuesAsync(RegistryScope.Server, "Server\\Runtime");
        await recovery.SaveAsync(new(RegistryScope.Server, "Server\\Runtime", "sessionValid", RegistryValueType.Boolean,
            JsonSerializer.SerializeToElement(false), loaded[0].Revision));
        var reopened = await recovery.ListValuesAsync(RegistryScope.Server, "Server\\Runtime");
        Check(recoveryHandler.Grants == 1 && !reopened.Single(field => field.Name == "sessionValid").DesiredValue.GetBoolean(),
            "Reopening after disabling sessionValid uses the real elevation broker and reloads the settings.");
        await recovery.SaveAsync(new(RegistryScope.Server, "Server\\Runtime", "sessionValid", RegistryValueType.Boolean,
            JsonSerializer.SerializeToElement(true), reopened[0].Revision));
        Check((await recovery.ListValuesAsync(RegistryScope.Server, "Server\\Runtime")).Single(field => field.Name == "sessionValid").DesiredValue.GetBoolean(),
            "A disabled sessionValid switch can be enabled again after administrator verification.");
        var localizedRow = RegistryEntryRow.From(sessionValid, (RelaxKonOS.AppSDK.ISystemLanguage)RelaxKonOS.Client.App.Services.GetService(typeof(RelaxKonOS.Client.Services.LocalizationService))!);
        var languageBefore = settings.Language;
        var labelChanges = 0;
        localizedRow.Labels.PropertyChanged += (_, _) => labelChanges++;
        try
        {
            foreach (var (language, label, type, on) in new[]
            {
                ("zh-CN", "记住当前令牌的管理员验证", "布尔值", "开启"),
                ("en-US", "Remember administrator verification for this token", "Boolean", "On"),
                ("ja-JP", "現在のトークンの管理者確認を記憶", "真偽値", "オン")
            })
            {
                settings.Language = language;
                Dispatcher.UIThread.RunJobs();
                Check(localizedRow.Name == "sessionValid" && localizedRow.Labels.Name == label
                    && localizedRow.Labels.Type == type && localizedRow.Labels.Data == on,
                    "Runtime labels localize while the protocol identity stays fixed: " + language);
                var localizedDialog = new RegistryValueDialogViewModel(localizedRow, client, _ => { }, _ => { });
                Check(localizedDialog.DisplayName == label && localizedDialog.ValueTypeText == type, "Runtime editor localizes: " + language);
                var localizedWindow = new Window { Width = 760, Height = 420,
                    Content = new RegistryValueDialogView { DataContext = localizedDialog } };
                localizedWindow.Show(); Dispatcher.UIThread.RunJobs(); localizedWindow.UpdateLayout();
                using var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(760, 420));
                frame.Render(localizedWindow); frame.Save(Path.Combine(output, "session-valid-" + language + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                localizedWindow.Close();
            }
            Check(labelChanges > 0, "Open registry rows notify bindings when the language changes.");
        }
        finally { settings.Language = languageBefore; }
        await CheckLoginBoundaryAsync(session, state, actor, sessionValid, client);
        Console.WriteLine("PASS: dedicated server route, management capability, ownerless instance address and versioned server editor.");
    }
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static async Task CheckLoginBoundaryAsync(IAuthSession session, PresentationSessionProxy state,
        Guid actor, RegistryEntryDto template, ServerRuntimeRegistryClient server)
    {
        var now = DateTimeOffset.UtcNow;
        var login = new SessionDto(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), now, now, SessionStatus.Active, actor, "password", now);
        state.Values["CurrentSession"] = login;
        var changes = new RelaxKonOS.Client.Services.PresentationSettingsChanges();
        var published = 0;
        changes.RegistrySaved += _ => published++;
        var other = Guid.NewGuid();
        var value = template with { Scope = RegistryScope.User, Path = "fixture",
            Address = new("server", other, RegistryScope.User, other, "fixture") };
        using var sink = new RegistryReply(value);
        using var http = new HttpClient(sink);
        var broker = new RegistryGrant();
        var registry = new RegistryClient(http, session, broker, changes);
        Check(!await registry.CheckElevationAsync(new(true, [other], false)) && broker.Attempts == 0,
            "Negative registry observations must not enter the grant broker.");
        var save = new PutRegistryEntryRequest(value.Scope, value.Path, value.Name, value.ValueType, value.DesiredValue, 1);
        await registry.ForUser(other).SaveAsync(save);
        Check(published == 0, "A foreign registry save must not publish a local preference event.");
        sink.Value = value with { Address = value.Address with { OwnerUserId = actor, ScopeId = actor } };
        var own = registry.ForUser(actor);
        await own.SaveAsync(save);
        Check(published == 1, "An own registry save publishes exactly once.");
        async Task Reject(Func<Task> operation)
        {
            try { await operation(); }
            catch (InvalidOperationException error) when (error.Message.Contains("registry session changed")) { return; }
            throw new Exception("Stale registry operation was accepted");
        }
        sink.AfterSend = () => state.Values["CurrentSession"] = login with { };
        await Reject(() => own.SaveAsync(save));
        await Reject(() => own.ListKeysAsync(RegistryScope.User, "fixture"));
        await Reject(() => server.ListValuesAsync(RegistryScope.Server, @"Server\Runtime"));
        Check(published == 1 && sink.Calls == 3, "Same-owner relogin rejects stale receipts and prevents further requests.");
        sink.AfterSend = () => state.Values["CurrentDevice"] = new DeviceDto(login.DeviceId, "fixture", "desktop", "test", null);
        await Reject(() => registry.ListUsersAsync());
        sink.AfterSend = () => state.Values["CurrentWorkspace"] = new WorkspaceDto(login.WorkspaceId, actor, "fixture", default, now, null);
        await Reject(() => registry.GetContextAsync());
        Console.WriteLine("PASS: Registry login, workspace, device and foreign-save isolation.");
    }

    private sealed class RegistryGrant : IHostElevationBroker
    {
        public int Attempts;
        public Task<T> ExecuteAsync<T>(HostElevationCapability capability, string target, Func<Task<T>> action, CancellationToken ct = default)
        {
            Attempts++;
            Check(capability == HostElevationCapability.RegistryManage, "Foreign registry access requires registry management.");
            return action();
        }
        public Task<bool> RequestGrantAsync(HostElevationCapability capability, string target, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class RegistryReply(RegistryEntryDto value) : HttpMessageHandler
    {
        public RegistryEntryDto Value = value;
        public Action? AfterSend;
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri?.AbsolutePath == RegistryApiRoutes.CheckElevation)
            {
                Check(request.Method == HttpMethod.Post && request.Headers.Authorization?.Scheme == "Bearer",
                    "The registry access check must be an authenticated POST.");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(false) });
            }
            Calls++;
            AfterSend?.Invoke();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = JsonContent.Create(Value, options: RelaxKonOsJsonOptions.Default) });
        }
    }

    private sealed class RecoveryHandler(Guid instance) : HttpMessageHandler
    {
        private bool _enabled = true, _authorized = true;
        private long _revision = 1;
        public int Grants;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath == PrivilegedApiRoutes.Elevation)
            {
                var grant = await request.Content!.ReadFromJsonAsync<HostElevationRequest>(RelaxKonOsJsonOptions.Default, ct);
                Check(grant is { Capability: HostElevationCapability.ServerRuntimeConfigure, Target: ServerRuntimeRoutes.ElevationTarget },
                    "Reentry requests the exact runtime settings authorization.");
                Grants++; _authorized = true;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new HostElevationResult(true), options: RelaxKonOsJsonOptions.Default) };
            }
            if (!_authorized)
                return new(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new ProblemDetails(
                    "https://relaxkonos.app/problems/elevation-required", "elevation-required", 403, null, null), options: RelaxKonOsJsonOptions.Default) };
            if (request.Method == HttpMethod.Put)
            {
                var update = (await request.Content!.ReadFromJsonAsync<PutServerRuntimeFieldRequest>(RelaxKonOsJsonOptions.Default, ct))!;
                Check(update.ExpectedRevision == _revision, "Reentry keeps the current settings revision.");
                _enabled = update.Value.GetBoolean(); _revision++;
                if (!_enabled) _authorized = false;
            }
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new ServerRuntimeSnapshot(instance, _revision,
                ServerRuntimeSettings.Default with { SessionValid = _enabled }, null, DateTimeOffset.UtcNow), options: RelaxKonOsJsonOptions.Default) };
        }
    }
    private sealed class Grant : IHostElevationBroker
    {
        public Task<T> ExecuteAsync<T>(HostElevationCapability capability, string target, Func<Task<T>> action, CancellationToken ct = default)
        {
            Check(capability == HostElevationCapability.ServerRuntimeConfigure && target == ServerRuntimeRoutes.ElevationTarget,
                "Server configuration must use a dedicated management capability.");
            return action();
        }
        public Task<bool> RequestGrantAsync(HostElevationCapability capability, string target, CancellationToken ct = default)
        { throw new NotSupportedException("Server runtime settings never request a read-only grant."); }
    }
    private sealed class Handler(Guid instance) : HttpMessageHandler
    {
        private long _revision = 1;
        public PutServerRuntimeFieldRequest? Last;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Check(request.RequestUri!.AbsolutePath == ServerRuntimeRoutes.Settings && !request.RequestUri.AbsolutePath.Contains("/users/", StringComparison.Ordinal),
                "Server runtime settings must not be sent through a user registry route.");
            if (request.Method == HttpMethod.Put)
            {
                Last = await request.Content!.ReadFromJsonAsync<PutServerRuntimeFieldRequest>(RelaxKonOsJsonOptions.Default, ct);
                ++_revision;
            }
            var value = new ServerRuntimeSnapshot(instance, _revision, ServerRuntimeSettings.Default with { RegistryFlushDelayMilliseconds = 1000 }, null, DateTimeOffset.UtcNow);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: RelaxKonOsJsonOptions.Default) };
        }
    }
}

public class RuntimeRecoverySessionProxy : PresentationSessionProxy
{
    protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) => method?.Name == "GetAccessTokenAsync"
        ? Task.FromResult((Values.GetValueOrDefault("Tokens") as AuthTokens)?.AccessToken) : base.Invoke(method, args);
}

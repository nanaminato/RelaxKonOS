using System.Reflection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Registry;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Registry;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Workspace;

internal static class RegistryCapabilityChecks
{
    public static async Task RunAsync()
    {
        var login = DispatchProxy.Create<IAuthSession, RegistryLoginFixture>();
        var fixture = (RegistryLoginFixture)(object)login;
        fixture.Role = DeviceRole.Controller;
        fixture.Login = new SessionDto(Guid.NewGuid(), login.CurrentWorkspace!.Id, fixture.Hardware.Id,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SessionStatus.Active, login.CurrentUser!.Id, "fixture", DateTimeOffset.UtcNow);
        var rights = new Permission { Read = true, Write = true };
        var handler = new RegistryHandler();
        using var http = new HttpClient(new AuthenticatedHttpHandler(login) { InnerHandler = handler });
        var store = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"registry-{Guid.NewGuid():N}.json"));
        var sdk = new ServerRegistryCapability(new AppId("relaxkonos.registry"), rights,
            new ExternalServerConnection(store.Capture(login)), new RegistryClient(http, login, null!, new PresentationSettingsChanges()));
        var owner = sdk.ForUser(login.CurrentUser.Id);
        var create = new CreateRegistryKeyRequest(RegistryScope.User, "fixture");
        fixture.OnToken = () => rights.Revision++;
        await RejectAsync<UnauthorizedAccessException>(() => owner.CreateKeyAsync(create));
        Check(handler.Count == 0, "Registry grant changed before dispatch.");
        await RejectAsync<RegistryRequestException>(() => owner.CreateKeyAsync(create));
        Check(handler.Count == 1, "Registry write replayed after 401.");
        var key = new RegistryKeyDto(RegistryScope.Workspace, @"Workspace\fixture")
        {
            Address = new RegistryAddress("fixture", login.CurrentUser.Id, RegistryScope.Workspace, login.CurrentWorkspace.Id, @"Workspace\fixture")
        };
        var workspaceKey = new CreateRegistryKeyRequest(key.Scope, key.Path);
        handler.Response = key;
        await owner.CreateKeyAsync(workspaceKey);
        handler.Response = key with { Address = key.Address with { OwnerUserId = Guid.NewGuid() } };
        await RejectAsync<InvalidDataException>(() => owner.CreateKeyAsync(workspaceKey));
        handler.Response = key with { Address = key.Address with { ScopeId = Guid.NewGuid() } };
        await RejectAsync<InvalidDataException>(() => owner.CreateKeyAsync(workspaceKey));
        handler.Response = new[] { key, key };
        await RejectAsync<InvalidDataException>(() => owner.ListKeysAsync(key.Scope, "Workspace"));
        handler.Response = new[] { key };
        await RejectAsync<InvalidDataException>(() => owner.ListKeysAsync(key.Scope, "Other"));
        await owner.ListKeysAsync(key.Scope, "Workspace");
        Console.WriteLine("PASS Registry key receipt owner, workspace, child path and duplicates.");
        Console.WriteLine("PASS registry owner-bound grant revision at bearer acquisition, body privacy and single 401 write.");

        var auth = DispatchProxy.Create<IAuthSession, EventAlertsAuthFixture>();
        var session = (EventAlertsAuthFixture)(object)auth;
        session.Device = new DeviceDto(Guid.NewGuid(), "fixture", "windows", "test", null);
        var client = DispatchProxy.Create<IServerRegistry, RegistryCapabilityTransport>();
        var transport = (RegistryCapabilityTransport)(object)client;
        var permissions = new Permission();
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "registry-capability-memory.json"));
        var connection = new ExternalServerConnection(memory.Capture(auth));
        IServerRegistry registry = new ServerRegistryCapability(new AppId("relaxkonos.registry"), permissions,
            connection, client);
        using var preferences = new ClientPresentationPreferences(client, auth, new PresentationSettingsChanges());
        IRegistryAppearancePreferences appearance = new ExternalRegistryAppearance(preferences, connection);
        var originalDevice = session.Device;
        session.Device = new DeviceDto(Guid.NewGuid(), "replacement", "windows", "test", null);
        await RejectAsync<InvalidOperationException>(() => appearance.SaveSidebarWidthAsync(320));
        Check(appearance.Registry == RegistryAppearanceSettings.Default && transport.Requests == 0,
            "The old Registry appearance context must not read or write settings for another device.");
        session.Device = originalDevice;
        var target = Guid.NewGuid();
        var scoped = registry.ForUser(target);
        var request = new CreateRegistryKeyRequest(RegistryScope.User, "fixture");

        await RejectAsync<UnauthorizedAccessException>(() => registry.GetContextAsync());
        await RejectAsync<UnauthorizedAccessException>(() => registry.CheckElevationAsync(new(true, [target], false)));
        await RejectAsync<UnauthorizedAccessException>(() => scoped.CreateKeyAsync(request));
        permissions.Read = true;
        await RejectAsync<UnauthorizedAccessException>(() => scoped.CreateKeyAsync(request));
        Check(transport.Requests == 0 && transport.Target == target, "Owner scoping must preserve registry permissions.");
        permissions.Write = true;
        Check((await scoped.CreateKeyAsync(request)).Path == request.Path && transport.Requests == 1,
            "The authorized write must reach the bound registry transport.");
        transport.Conflict = true;
        try
        {
            await scoped.CreateKeyAsync(request);
            throw new InvalidOperationException("Expected a registry conflict.");
        }
        catch (RegistryRequestException error)
        {
            Check(error.Status == 409 && error.Message == "Revision changed", "The SDK preserves registry conflict details.");
        }
        transport.Conflict = false;

        var pending = registry.GetContextAsync();
        session.ServiceId = "https://replacement.invalid";
        transport.Context.SetResult(new RegistryContextDto("fixture", target, "fixture", null, false, null, Guid.NewGuid()));
        await RejectAsync<InvalidOperationException>(() => pending);
        await RejectAsync<InvalidOperationException>(() => scoped.CreateKeyAsync(request));
        Check(transport.Requests == 3, "The previous registry context must not contact the new server.");
        Console.WriteLine("Registry read/write grants, owner scoping and connection isolation passed.");
    }

    private static async Task RejectAsync<T>(Func<Task> operation) where T : Exception
    {
        try { await operation(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class RegistryHandler : HttpMessageHandler
    {
        public int Count;
        public object? Response;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            Check(request.Options.TryGetValue(RelaxKonOS.Client.Services.Diagnostics.NetworkDiagnosticsHandler.SkipRequestBodyCapture,
                out var skip) && skip, "Registry request body exposed to diagnostics.");
            if (Response != null)
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = System.Net.Http.Json.JsonContent.Create(Response, options: RelaxKonOsJsonOptions.Default)
                });
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized)
            {
                Content = System.Net.Http.Json.JsonContent.Create(new ProblemDetails("about:blank", "Unauthorized", 401, null, null))
            });
        }
    }

    private sealed class Permission : IAppPermissionManager
    {
        public bool Read { get; set; }
        public bool Write { get; set; }
        public bool IsGranted(AppId id, string permission) => id.Value == "relaxkonos.registry"
            && (permission == AppPermissions.ServerRegistryRead && Read || permission == AppPermissions.ServerRegistryWrite && Write);
        public long Revision;
        public long GetRevision(AppId id, string permission) => Revision;
        public AppPermissionStatus GetUserDecision(AppId id, string permission) => AppPermissionStatus.Undecided;
        public AppPermissionStatus GetStatus(AppId id, string permission) =>
            IsGranted(id, permission) ? AppPermissionStatus.Granted : AppPermissionStatus.Denied;
        public void SetStatus(AppId id, string permission, AppPermissionStatus status) => throw new NotSupportedException();
        public void SetGranted(AppId id, string permission, bool granted) => throw new NotSupportedException();
        public void Clear(AppId id) => throw new NotSupportedException();
    }
}

public class RegistryLoginFixture : WorkspaceLoginFixture
{
    protected override object? Invoke(MethodInfo? method, object?[]? args) =>
        method?.Name == "get_Tokens"
            ? new RelaxKonOS.Protocol.Identity.AuthTokens("fixture-token", "fixture-refresh", DateTimeOffset.MaxValue, DateTimeOffset.MaxValue)
            : base.Invoke(method, args);
}

public class RegistryCapabilityTransport : DispatchProxy
{
    internal int Requests { get; private set; }
    internal Guid Target { get; private set; }
    internal bool Conflict { get; set; }
    internal TaskCompletionSource<RegistryContextDto> Context { get; } = new();

    protected override object Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name == nameof(IServerRegistry.ForUser))
        {
            Target = (Guid)args![0]!;
            return this;
        }
        Requests++;
        if (method?.Name == nameof(IServerRegistry.GetContextAsync)) return Context.Task;
        if (method?.Name == nameof(IServerRegistry.CreateKeyAsync) && args?[0] is CreateRegistryKeyRequest request)
        {
            if (Conflict)
                throw new RelaxKonOsAuthException(new ProblemDetails("fixture-conflict", "Conflict", 409, "Revision changed", null));
            return Task.FromResult(new RegistryKeyDto(request.Scope, request.Path));
        }
        throw new NotSupportedException(method?.Name);
    }
}

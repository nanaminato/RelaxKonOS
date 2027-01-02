using System.Net;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Protocol.Files;
using System.Net.Http.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Capabilities;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Workspace;

internal sealed class FileCapabilitySessionChecks : HttpMessageHandler
{
    private int _calls;
    private Action? _during;
    private HttpStatusCode _status = HttpStatusCode.OK;
    private DateTimeOffset _expiry = DateTimeOffset.UtcNow.AddMinutes(2);
    private const string Package = "fixture.files";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.RequestUri!.AbsolutePath.StartsWith(FileApiRoutes.Operations, StringComparison.Ordinal))
        {
            if (request.RequestUri.Host != "fixture.invalid" || request.Headers.Authorization?.Parameter != "fixture-token")
                throw new Exception("Unexpected file task destination.");
            _calls++;
            _during?.Invoke();
            _during = null;
            return request.Method == HttpMethod.Get
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<FileOperationDto>()) }
                : new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }
        var body = await request.Content!.ReadFromJsonAsync<IssueFileCapabilityRequest>(RelaxKonOsJsonOptions.Default, ct);
        if (request.RequestUri!.Host != "fixture.invalid" || request.RequestUri.AbsolutePath != AppCapabilityRoutes.FileToken ||
            request.Method != HttpMethod.Post || request.Headers.Authorization?.Parameter != "fixture-token" ||
            body?.AppId != Package || !body.Scopes.SequenceEqual([FileCapabilityScopes.List, FileCapabilityScopes.Read]))
            throw new Exception("Unexpected capability destination, credentials or scopes.");
        _calls++;
        _during?.Invoke();
        _during = null;
        return new HttpResponseMessage(_status)
        {
            Content = JsonContent.Create(new FileCapabilityTokenDto("fixture-file", _expiry))
        };
    }

    internal static async Task RunAsync()
    {
        var auth = WorkspaceRecoveryChecks.Login();
        var session = (WorkspaceLoginFixture)(object)auth;
        session.Role = DeviceRole.Observer;
        var transport = new FileCapabilitySessionChecks();
        using var http = new HttpClient(new AuthenticatedHttpHandler(auth) { InnerHandler = transport });
        var grant = new CertificateCapabilityChecks.Permission(Package);
        var access = new ExternalAppContextFactory.ExternalFileApiAccess(new AppId(Package), grant, auth, new AppCapabilityClient(http, auth));
        async Task Expect(AppCapabilityResult status, int calls)
        {
            var result = await access.GetAccessAsync();
            var ok = status == AppCapabilityResult.Succeeded;
            if (result.Status != status || calls != transport._calls ||
                (ok ? result.AccessToken != "fixture-file" || result.ServerUri?.Host != "fixture.invalid" || result.ExpiresAt != transport._expiry
                    : result.AccessToken != null || result.ServerUri != null || result.ExpiresAt != null))
                throw new Exception($"Expected {status} after {calls}, got {result.Status} after {transport._calls}.");
        }
        await Expect(AppCapabilityResult.PermissionDenied, 0);
        grant.Granted.Add(AppPermissions.ServerFilesWrite);
        await Expect(AppCapabilityResult.PermissionDenied, 0);
        grant.Granted.Add(AppPermissions.ServerFilesRead);
        await Expect(AppCapabilityResult.Succeeded, 1);
        session.OnToken = () => grant.Revision++;
        await Expect(AppCapabilityResult.PermissionDenied, 1);
        transport._during = () => grant.Revision++;
        await Expect(AppCapabilityResult.PermissionDenied, 2);
        transport._during = () => session.Address = "https://replacement.invalid";
        await Expect(AppCapabilityResult.Unavailable, 3);
        session.Address = session.ServiceId;
        transport._status = HttpStatusCode.Unauthorized;
        await Expect(AppCapabilityResult.Unavailable, 4);
        transport._status = HttpStatusCode.OK;
        transport._expiry = DateTimeOffset.UtcNow.AddMinutes(-1);
        await Expect(AppCapabilityResult.Unavailable, 5);
        transport._expiry = DateTimeOffset.UtcNow.AddMinutes(2);
        transport._during = () => session.Login = session.Login! with { Id = Guid.NewGuid() };
        await Expect(AppCapabilityResult.Unavailable, 6);
        await Expect(AppCapabilityResult.Unavailable, 6);
        var explorer = new ExplorerClient(http, auth, null!);
        var id = Guid.NewGuid();
        async Task Deny(Func<Task> call, int expected)
        {
            try { await call(); throw new Exception("Stale file operation was accepted."); }
            catch (InvalidOperationException) { }
            if (transport._calls != expected) throw new Exception("Unexpected file job dispatch count.");
        }
        await explorer.ListOperationsAsync();
        await Deny(() => explorer.CancelOperationAsync(id), 7);
        session.Role = DeviceRole.Controller;
        session.OnToken = () => session.Role = DeviceRole.Observer;
        await Deny(() => explorer.DecideOperationAsync(id, new(Guid.NewGuid(), FileOperationDecision.Replace)), 7);
        session.Role = DeviceRole.Controller;
        try
        {
            await explorer.StartOperationAsync(new(id, FileOperationKind.Copy, [new("source", "destination")]));
            throw new Exception("Expected task submission rejection.");
        }
        catch (RelaxKonOsAuthException ex) when (ex.Status == 401) { }
        if (transport._calls != 8) throw new Exception("File job submission replayed.");
        transport._during = () => session.Login = session.Login! with { Id = Guid.NewGuid() };
        await Deny(() => explorer.ListOperationsAsync(), 9);
        Console.WriteLine("PASS Explorer observer listing, cancellation denial, handoff during decision refresh, single POST on 401, stale list withheld.");
        Console.WriteLine("PASS file SDK observer scope, permission revision before send and during response, changed host, 401 single send, expiration and login replacement.");
    }
}

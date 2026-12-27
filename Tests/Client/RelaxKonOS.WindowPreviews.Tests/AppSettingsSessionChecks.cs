using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using RelaxKonOS.Client.Services.AppSettings;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.AppSettings;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Workspace;

internal static class AppSettingsSessionChecks
{
    public static async Task RunAsync()
    {
        var auth = DispatchProxy.Create<IAuthSession, WorkspaceLoginFixture>();
        var session = (WorkspaceLoginFixture)(object)auth;
        session.Login = new SessionDto(Guid.NewGuid(), auth.CurrentWorkspace!.Id, session.Hardware.Id,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SessionStatus.Active, auth.CurrentUser!.Id,
            "fixture", DateTimeOffset.UtcNow);
        var wire = new Wire();
        using var http = new HttpClient(new AuthenticatedHttpHandler(auth) { InnerHandler = wire });
        var client = new AppSettingsClient(http, auth);
        const string app = "test.app";
        const AppSettingsScope scope = AppSettingsScope.Workspace;
        Task<AppSettingsDocumentDto> Save() => client.SaveAsync(app, scope, "layout",
            JsonSerializer.SerializeToElement(true), expectedRevision: 7);
        session.Role = DeviceRole.Observer;
        wire.Next = HttpStatusCode.NotFound;
        if (await client.GetAsync(app, scope, "layout") != null) throw new Exception("Expected missing settings.");
        await Reject(Save);
        await Reject(() => client.ClearAsync(app));
        if (wire.Requests != 1) throw new Exception("Observer write reached transport.");

        session.Role = DeviceRole.Controller;
        session.OnToken = () => session.Address = "https://replacement.invalid";
        await Reject(Save);
        if (wire.Requests != 1) throw new Exception("Settings followed a changed address.");
        session.Address = session.ServiceId;
        wire.Next = HttpStatusCode.Unauthorized;
        session.OnRefresh = () => session.Role = DeviceRole.Observer;
        await Reject(() => client.ClearAsync(app));
        if (wire.Requests != 2) throw new Exception("Delete replayed after loss of control.");

        session.Role = DeviceRole.Controller;
        wire.OnSend = () => session.Login = session.Login! with { Id = Guid.NewGuid() };
        wire.Next = HttpStatusCode.NotFound;
        await Reject(() => client.GetAsync(app, scope, "layout"));
        if ((await Save()).Revision != 8) throw new Exception("New session could not save.");
        await client.ClearAsync(app);
        if (wire.Requests != 5) throw new Exception("Unexpected settings requests.");
        Console.WriteLine("PASS app settings observer, address change, 401 downgrade, stale 404, conditional write and clear.");
    }

    private static async Task Reject(Func<Task> operation)
    {
        try { await operation(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Settings accepted an invalid session.");
    }

    private sealed class Wire : HttpMessageHandler
    {
        internal int Requests;
        internal Action? OnSend;
        internal HttpStatusCode Next = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var suffix = request.Method == HttpMethod.Delete ? "/test.app" : "/test.app/workspace/layout";
            if (request.RequestUri!.Host != "fixture.invalid" || request.Headers.Authorization?.Parameter != "fixture-token" ||
                !request.RequestUri.AbsolutePath.EndsWith("/app-settings" + suffix, StringComparison.Ordinal))
                throw new Exception("Unexpected settings transport.");
            Requests++;
            var status = Next;
            Next = HttpStatusCode.OK;
            OnSend?.Invoke();
            OnSend = null;
            if (status != HttpStatusCode.OK) return new HttpResponseMessage(status);
            if (request.Method == HttpMethod.Delete) return new HttpResponseMessage(HttpStatusCode.NoContent);
            var document = await request.Content!.ReadFromJsonAsync<PutAppSettingsRequest>(RelaxKonOsJsonOptions.Default, ct);
            if (request.Method != HttpMethod.Put || request.Headers.IfMatch.Single().Tag != "\"7\"" ||
                document?.Value.GetBoolean() != true) throw new Exception("Lost settings write conditions.");
            return new HttpResponseMessage(status)
            {
                Content = JsonContent.Create(new AppSettingsDocumentDto(AppSettingsScope.Workspace, "layout",
                    document.Value, 1, 8, null), options: RelaxKonOsJsonOptions.Default)
            };
        }
    }
}

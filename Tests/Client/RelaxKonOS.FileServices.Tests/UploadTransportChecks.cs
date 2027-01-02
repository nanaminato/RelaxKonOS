using System.Net;
using System.Reflection;
using RelaxKonOS.Client.Apps.Explorer.Uploads;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.Workspace;

internal static class UploadTransportChecks
{
    public static async Task RunAsync()
    {
        var session = DispatchProxy.Create<IAuthSession, Login>();
        var login = (Login)(object)session;
        var sink = new Sink();
        using var http = new HttpClient(new UploadAuthenticationHandler(session) { InnerHandler = sink });
        var channel = new ExplorerUploadChannel(http, session);
        using var source = new MemoryStream([1, 2, 3]);
        Task<long> Send() => channel.SendChunkAsync("session", 0, 3, source, null);

        foreach (var change in new Action[]
        {
            () => login.Address = "https://other.invalid/",
            () => login.Service = "other",
            () => login.Role = DeviceRole.Observer,
            () => login.Session = login.Session with { },
            () => login.User = login.User with { Id = Guid.NewGuid() },
            () => login.Workspace = login.Workspace with { Id = Guid.NewGuid() },
            () => login.Device = login.Device with { Id = Guid.NewGuid() }
        })
        {
            login.Reset();
            var pending = Send();
            if (pending.IsCompleted) throw new Exception("Expected pending token refresh");
            change();
            login.Token.SetResult("replacement");
            await RejectAsync(pending);
        }
        if (sink.Calls != 0) throw new Exception("An old upload received the new login token");
        login.Reset();
        login.Token.SetResult("current");
        sink.AfterSend = () => login.Session = login.Session with { };
        await RejectAsync(Send());
        sink.AfterSend = null;
        foreach (var offsets in new string[][] { [], ["3", "3"], ["-1"], ["bad"] })
        {
            sink.Offsets = offsets;
            try { await Send(); throw new Exception("Unconfirmed progress was accepted"); }
            catch (UploadChannelException error) when (error.IsTransport && error.AuthoritativeOffset is null) { }
        }
        sink.Offsets = ["3"];
        if (await Send() != 3 || sink.Calls != 6) throw new Exception("Valid chunk acknowledgement was lost");
        sink.AfterSend = () => login.Role = DeviceRole.Observer;
        await RejectAsync(Send());
        await RejectAsync(Send());
        if (sink.Calls != 7) throw new Exception("Lost controller dispatched another chunk.");
        Console.WriteLine("PASS upload transport: login, host, workspace, device, controller handoff at refresh and acknowledgement, late reply and authoritative offset");
    }

    private static async Task RejectAsync(Task<long> pending)
    {
        try { await pending; }
        catch (UnauthorizedAccessException) { return; }
        throw new Exception("A stale upload was accepted");
    }

    public class Login : DispatchProxy
    {
        public DeviceRole Role;
        public string Address = "";
        public string Service = "";
        public TaskCompletionSource<string?> Token = null!;
        public UserDto User = null!;
        public WorkspaceDto Workspace = null!;
        public SessionDto Session = null!;
        public DeviceDto Device = null!;

        public void Reset()
        {
            Role = DeviceRole.Controller;
            Address = "https://upload.invalid/";
            Service = "host";
            Token = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var now = DateTimeOffset.UtcNow;
            User = new(Guid.NewGuid(), "operator", HostPlatformKind.Linux, "operator", now, null);
            Workspace = new(Guid.NewGuid(), User.Id, "workspace", default, now, null);
            Device = new(Guid.NewGuid(), "device", "desktop", "fixture", null);
            Session = new(Guid.NewGuid(), Workspace.Id, Device.Id, now, now, SessionStatus.Active, User.Id, "password", now);
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            "get_AssignedRole" => Role,
            "get_State" => AuthSessionState.Authenticated,
            "get_ServiceId" => Service,
            "get_EffectiveBaseUrl" => Address,
            "get_CurrentUser" => User,
            "get_CurrentSession" => Session,
            "get_CurrentWorkspace" => Workspace,
            "get_CurrentDevice" => Device,
            "GetAccessTokenAsync" => Token.Task,
            _ => throw new NotSupportedException(method.Name)
        };
    }

    private sealed class Sink : HttpMessageHandler
    {
        public int Calls;
        public Action? AfterSend;
        public string[] Offsets = ["3"];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (request.RequestUri?.Host != "upload.invalid" || request.Headers.Authorization?.Parameter != "current")
                throw new Exception("Unexpected upload target or authorization");
            await request.Content!.CopyToAsync(Stream.Null, ct);
            AfterSend?.Invoke();
            var response = new HttpResponseMessage(HttpStatusCode.NoContent);
            if (Offsets.Length > 0) response.Headers.TryAddWithoutValidation(FileUploadProtocol.OffsetHeader, Offsets);
            return response;
        }
    }
}

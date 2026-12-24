using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using RelaxKonOS.Client.Apps.Tailscale;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Protocol.Workspace;

internal static class TransportChecks
{
    internal static async Task<int> RunAsync()
    {
        var count=0;
        void Check(bool condition) { if(!condition) throw new Exception("Tailscale transport assertion " + count); count++; }
        var session=DispatchProxy.Create<IAuthSession,Session>(); var state=(Session)(object)session;
        var mode="normal"; var requests=0; var paths=new List<string>();
        using var http=new HttpClient(new Handler(async request=>
        {
            requests++; paths.Add(request.RequestUri!.AbsolutePath);
            Check(request.Headers.Authorization?.Scheme=="Bearer" && request.Headers.Authorization.Parameter=="test-token");
            if(mode=="switch") state.Service="different-host";
            if(mode=="denied") return new(HttpStatusCode.Forbidden) { Content=JsonContent.Create(new ProblemDetails("https://relaxkonos.app/problems/elevation-required","tailscale.elevation_required",403,null,null)) };
            Check(request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == TailscaleEndpoints.Status);
            return new(HttpStatusCode.OK) {Content=JsonContent.Create(new Observation<TailscaleNodeItem>(ObservationSummary.Create(DateTimeOffset.UtcNow,
                    [new("tailscale.status", ObservationSourceStatus.Succeeded, [])]),
                    [new(TailscaleNodeState.Connected, TailscaleServiceState.Running, true, null, "1.0", null, null, null, null)])) };
        }));
        var client=new RemoteTailscaleClient(http,session);
        var connection=client.CaptureConnection();
        Check((await client.GetStatusAsync(connection,default)).Items.Single().State==TailscaleNodeState.Connected);
        mode="denied";
        try { await client.GetStatusAsync(connection,default); throw new Exception("Denied request accepted"); }
        catch(RelaxKonOsAuthException ex) { Check(ex.Status==403 && ex.Type.EndsWith("/elevation-required")); }
        mode="switch";
        try { await client.GetStatusAsync(connection,default); throw new Exception("Stale response accepted"); }
        catch(RelaxKonOsAuthException ex) { Check(ex.Type.EndsWith("/settings.connection_changed")); }
        var before=requests;
        try { await client.GetStatusAsync(connection,default); throw new Exception("Stale read accepted"); }
        catch(RelaxKonOsAuthException) { Check(requests==before); }
        return count;
    }
    private sealed class Handler(Func<HttpRequestMessage,Task<HttpResponseMessage>> handle):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>handle(request);
    }
    public class Session:DispatchProxy
    {
        internal string Service="test-host";
        private readonly Guid userId=Guid.NewGuid();
        private readonly SessionDto login=new(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,SessionStatus.Active,Guid.NewGuid(),"test",DateTimeOffset.UtcNow);
        protected override object? Invoke(MethodInfo? method,object?[]? args)=>method!.Name switch
        {
            "get_State"=>AuthSessionState.Authenticated,"get_ServiceId"=>Service,"get_EffectiveBaseUrl"=>"http://test.invalid/",
            "get_CurrentSession"=>login,"get_CurrentUser"=>new UserDto(userId,"test",HostPlatformKind.Windows,"test",DateTimeOffset.UtcNow,null),
            "GetAccessTokenAsync"=>Task.FromResult<string?>("test-token"),
            "add_StateChanged" or "remove_StateChanged"=>null,
            _=>throw new NotSupportedException(method.Name)
        };
    }
}

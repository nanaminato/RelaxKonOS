using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Tunnels;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Tunnels;

internal static class TunnelHandoffChecks
{
    internal static async Task<int> RunAsync(HttpClient http, AuthSession session, CancellationToken ct)
    {
        var app = new AppId("relaxkonos.tunnels");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        permissions.Granted.Add(AppPermissions.ServerTunnelsRead);
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"tunnel-{Guid.NewGuid():N}.json"));
        using var authenticated = new HttpClient(new AuthenticatedHttpHandler(session)
        {
            InnerHandler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }
        });
        var transport = new RemoteTunnelClient(authenticated, session, new HostElevationBroker(http, session, null!, memory));
        IServerTunnels sdk = new ServerTunnelsCapability(app, permissions,
            new ExternalServerConnection(memory.Capture(session)), transport, ct);
        if ((await sdk.ListProfilesAsync(ct)).Count != 0) return 71;
        permissions.Granted.Add(AppPermissions.ServerTunnelsManage);
        var temporary = await sdk.CreateProfileAsync(new("desktop-profile", "127.0.0.1", 18088, TunnelAuthKind.Token,
            TunnelTlsMode.Default, TunnelRuntimeMode.Managed, null), ct);
        await sdk.SetProfileTokenAsync(temporary.Id, new(Guid.NewGuid().ToString("N"), temporary.Revision), ct);
        temporary = await sdk.GetProfileAsync(temporary.Id, ct) ?? throw new InvalidOperationException();
        if (temporary.Revision != 2) return 83;
        await sdk.RemoveRecordAsync(new(temporary.Id, temporary.Id, temporary.Revision, TunnelRemovalReview.Profile),
            TunnelRemovalReview.Profile, ct);
        if ((await sdk.ListProfilesAsync(ct)).Count != 0) return 82;
        var created = await sdk.CreateProfileAsync(new("handoff", "127.0.0.1", 18085, TunnelAuthKind.Token,
            TunnelTlsMode.Default, TunnelRuntimeMode.Managed, null), ct);
        var value = Guid.NewGuid().ToString("N");
        await sdk.SetProfileTokenAsync(created.Id, new(value, created.Revision), ct);
        try
        {
            await sdk.SetProfileTokenAsync(created.Id, new(Guid.NewGuid().ToString("N"), created.Revision), ct);
            return 84;
        }
        catch (TunnelRequestException error) when (error.ProblemCode == "tunnel.revision_conflict") { }
        if (await sdk.GetProfileAsync(created.Id, ct) is not { Revision: 2, Token: var stored } || stored != value) return 72;
        permissions.Granted.Remove(AppPermissions.ServerTunnelsManage);
        if ((await sdk.ListProfilesAsync(ct)).Single() is not { Token: null, TokenConfigured: true }) return 73;
        try { await sdk.GetProfileAsync(created.Id, ct); return 74; }
        catch (UnauthorizedAccessException) { }
        permissions.Granted.Add(AppPermissions.ServerTunnelsManage);
        Task<TunnelDefinitionDto> Draft(string name, int port) => sdk.CreateTunnelAsync(
            new(created.Id, name, TunnelProtocol.Tcp, "127.0.0.1", 22, port, null, true, true, false), ct);
        var first = await Draft("desktop", 18086);
        var second = await Draft("android", 18087);
        await sdk.RemoveRecordAsync(new(first.Id, created.Id, first.Revision, TunnelRemovalReview.Definition), TunnelRemovalReview.Definition, ct);
        if ((await sdk.ListAsync(ct)).Single().Id != second.Id) return 79;
        Console.WriteLine($"verified {created.Id:D}");
        Console.Out.Flush();
        if (await Console.In.ReadLineAsync(ct) != "handoff") return 75;
        var after = (await sdk.ListProfilesAsync(ct)).Single();
        if (after.Id != created.Id || after is not { Port: 18084, Revision: 4, Token: null, TokenConfigured: true }) return 76;
        if ((await transport.ListProfilesAsync(ct)).Single().Token != null) return 77;
        try { await sdk.GetProfileAsync(created.Id, ct); return 78; }
        catch (TunnelRequestException error) when (error.ProblemCode == "tunnel.http_403") { }
        if ((await sdk.ListAsync(ct)).Count != 0) return 80;
        try
        {
            await sdk.SetProfileTokenAsync(after.Id, new(Guid.NewGuid().ToString("N"), after.Revision), ct);
            return 85;
        }
        catch (TunnelRequestException error) when (error.ProblemCode == "tunnel.http_403") { }
        try
        {
            await sdk.RemoveRecordAsync(new(second.Id, created.Id, second.Revision, TunnelRemovalReview.Definition), TunnelRemovalReview.Definition, ct);
            return 81;
        }
        catch (TunnelRequestException error) when (error.ProblemCode == "tunnel.http_403") { }
        await session.LogoutAsync(ct);
        Console.WriteLine("PASS desktop observed Android revision and removal, delegated reads and former control denial");
        return 0;
    }
}

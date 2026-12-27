using System.Net;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.ProxyServer;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.ProxyServer;

internal static class ProxyServerHandoffChecks
{
    internal static async Task<int> RunAsync(HttpClient http, AuthSession session, CancellationToken ct)
    {
        var app = new AppId("relaxkonos.proxy-server");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        permissions.Granted.Add(AppPermissions.ServerProxyServerRead);
        permissions.Granted.Add(AppPermissions.ServerProxyServerManage);
        permissions.Granted.Add(AppPermissions.ServerProxyServerExport);
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"proxy-{Guid.NewGuid():N}.json"));
        var transport = new RemoteProxyServerClient(http, session);
        var sdk = new ServerProxyServerCapability(app, permissions, new ExternalServerConnection(memory.Capture(session)),
            () => transport, ct);
        var snapshot = await sdk.ReadAsync(ct);
        if (snapshot.Credentials.Count != 3) return 81;
        var live = snapshot.Credentials.Single(c => c.Applied);
        if (!(await sdk.ExportAsync(live.Id, "uri", ct)).Content.StartsWith("vless://", StringComparison.Ordinal)) return 82;
        foreach (var old in snapshot.Credentials.Where(c => !c.Applied))
        {
            try { await sdk.ExportAsync(old.Id, "uri", ct); return 83; }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.BadRequest &&
                ex.Message == "proxy_server.credential_unavailable") { }
        }
        var restart = await sdk.RunLifecycleAsync(ProxyServerAction.Restart, Guid.NewGuid().ToString("N"), ct);
        var receipt = await sdk.OperationAsync(restart.OperationId, ct);
        while (receipt.State is ProxyOperationState.Queued or ProxyOperationState.Running)
        {
            await Task.Delay(300, ct);
            receipt = await sdk.OperationAsync(restart.OperationId, ct);
        }
        if (receipt.State != ProxyOperationState.Succeeded) return 84;
        Console.WriteLine($"verified {receipt.OperationId:D}");
        Console.Out.Flush();
        if (!Guid.TryParseExact(await Console.In.ReadLineAsync(ct), "D", out var other) || other == receipt.OperationId)
            return 85;
        if (await sdk.OperationAsync(other, ct) is not { State: ProxyOperationState.Succeeded,
            Kind: "proxy_server.runtime.action.restart" }) return 86;
        try { await transport.ExportAsync(live.Id, "uri", ct); return 87; }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Forbidden) { }
        try { await transport.RunLifecycleAsync(ProxyServerAction.Restart, Guid.NewGuid().ToString("N"), ct); return 88; }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Forbidden) { }
        await session.LogoutAsync(ct);
        Console.WriteLine("PASS desktop observed Android restart receipt and lost both export and restart access");
        return 0;
    }
}

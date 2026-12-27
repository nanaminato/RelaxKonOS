using System.Net;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Proxy;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;

internal static class ProfileHandoffChecks
{
    internal static async Task<int> RunAsync(HttpClient http, AuthSession session, CancellationToken ct)
    {
        var app = new AppId("relaxkonos.proxy");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        permissions.Granted.Add(AppPermissions.ServerProxyRead);
        permissions.Granted.Add(AppPermissions.ServerProxyManage);
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"subscription-{Guid.NewGuid():N}.json"));
        IServerProxy sdk = new ServerProxyCapability(app, permissions, new ExternalServerConnection(memory.Capture(session)),
            () => new RemoteProxyRepository(http, session, new HostElevationBroker(http, session, null!, memory)), ct);
        if ((await sdk.ListProfilesAsync(ct)).Count != 0 || (await sdk.ListSubscriptionsAsync(ct)).Count != 0)
            return 110;
        var row = await sdk.CreateProfileAsync("Handoff", "mihomo", ct);
        var plan = await sdk.ReviewProfileRemovalAsync(row.Id, ct);
        if (row.IsActive || row.Revision != 1 || plan.ProfileId != row.Id || plan.Name != row.Name ||
            plan.Revision != row.Revision) return 111;
        Console.WriteLine($"verified {row.Id:D}");
        Console.Out.Flush();
        if (await Console.In.ReadLineAsync(ct) is not { Length: 38 } removed ||
            !removed.StartsWith("uplan-", StringComparison.Ordinal) || !Guid.TryParseExact(removed[6..], "N", out _)) return 103;
        static async Task<bool> Forbidden(Func<Task> execute)
        {
            try { await execute(); return false; }
            catch (ProxyRequestException error) when (error.StatusCode == HttpStatusCode.Forbidden) { return true; }
        }
        if (!await Forbidden(() => sdk.RemoveProfileAsync(row.Id, new(plan, row.Id), ct))) return 112;
        if (!await Forbidden(() => sdk.ReviewProfileRemovalAsync(row.Id, ct))) return 113;
        if (!await Forbidden(() => sdk.GetProfileRemovalReceiptAsync(removed, ct))) return 114;
        if ((await sdk.ListProfilesAsync(ct)).Count != 0) return 115;
        await session.LogoutAsync(ct);
        Console.WriteLine("PASS desktop observed Android profile removal. Old approval, review and receipt access forbidden.");
        return 0;
    }
}

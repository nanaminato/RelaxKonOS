using System.Net;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Proxy;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;

internal static class SubscriptionHandoffChecks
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
        var row = (await sdk.ListSubscriptionsAsync(ct)).Single();
        if (row.IsActive || (await sdk.ListOrphanedSubscriptionsAsync(ct)).Count != 0) return 101;
        var plan = await sdk.ReviewSubscriptionRemovalAsync(row.Id, ct);
        if (plan.SubscriptionId != row.Id || plan.ProfileId != row.ProfileId || plan.ProfileMissing) return 102;
        Console.WriteLine($"verified {row.Id:D}");
        Console.Out.Flush();
        if (await Console.In.ReadLineAsync(ct) is not { Length: 38 } removed ||
            !removed.StartsWith("uplan-", StringComparison.Ordinal) || !Guid.TryParseExact(removed[6..], "N", out _)) return 103;
        static async Task<bool> Forbidden(Func<Task> execute)
        {
            try { await execute(); return false; }
            catch (ProxyRequestException error) when (error.StatusCode == HttpStatusCode.Forbidden) { return true; }
        }
        if (!await Forbidden(() => sdk.RemoveSubscriptionAsync(row.Id, new(plan, row.Id), ct))) return 104;
        if (!await Forbidden(() => sdk.ReviewSubscriptionRemovalAsync(row.Id, ct))) return 105;
        if (!await Forbidden(() => sdk.GetSubscriptionRemovalReceiptAsync(removed, ct))) return 106;
        if ((await sdk.ListSubscriptionsAsync(ct)).Count != 0 ||
            !(await sdk.ListProfilesAsync(ct)).Any(p => p.Id == row.ProfileId && !p.IsActive)) return 107;
        await session.LogoutAsync(ct);
        Console.WriteLine("PASS desktop observed Android subscription removal and retained profile. Apply, review and receipt access forbidden.");
        return 0;
    }
}

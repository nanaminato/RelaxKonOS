using System.Net;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;

internal static class FirewallHandoffChecks
{
    internal static async Task<int> RunAsync(HttpClient http, AuthSession session, CancellationToken ct)
    {
        var app = new AppId("relaxkonos.firewall");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        permissions.Granted.Add(AppPermissions.ServerFirewallRead);
        permissions.Granted.Add(AppPermissions.ServerFirewallManage);
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"firewall-{Guid.NewGuid():N}.json"));
        IServerFirewallObservation sdk = new ServerFirewallObservationCapability(app, permissions,
            new ExternalServerConnection(memory.Capture(session)), http, new HostElevationBroker(http, session, null!, memory), ct);
        var initial = await sdk.ObserveRulesAsync(ct);
        var policy = await sdk.ObservePolicyAsync(ct);
        if (!policy.CanReview || policy.Revision != initial.RuleSetRevision ||
            initial.Rules.Items.Any(row => row.Value.Ufw?.Port == "18185")) return 121;
        var change = new FirewallRuleChange(FirewallRuleChangeKind.Create, initial.RuleSetRevision, null, null,
            new("allow", "in", "tcp", "192.0.2.2", "any", "18185"));
        var stale = await sdk.PreviewRuleChangeAsync(change, ct);
        var review = await sdk.PreviewRuleChangeAsync(change, ct);
        if (review.ReviewId == null || stale.ReviewId == null) return 122;
        var id = Guid.NewGuid();
        var receipt = await sdk.ApplyRuleChangeAsync(id, review, ct);
        if (receipt.Phase != FirewallOperationPhase.Verified || await sdk.GetOperationAsync(id, ct) != receipt) return 123;
        var current = await sdk.ObserveRulesAsync(ct);
        if (current.Rules.Items.Single(row => row.Value.Ufw?.Port == "18185").Value.EditableSpec() != change.Desired)
            return 124;
        Console.WriteLine($"verified {id:D}");
        Console.Out.Flush();
        if (await Console.In.ReadLineAsync(ct) != "handoff") return 125;

        // The same native rule set is back. Loss of the controller role must still win.
        var observed = await sdk.ObserveRulesAsync(ct);
        if (observed.Create.Availability != ActionAvailability.Denied ||
            observed.Rules.Items.Any(row => row.Value.Ufw?.Port == "18185")) return 126;
        async Task ExpectRevoked(Func<Task> request)
        {
            try { await request(); }
            catch (UnauthorizedAccessException) { return; }
            catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Forbidden) { return; }
            throw new InvalidOperationException("Old controller retained firewall rights");
        }
        await ExpectRevoked(() => sdk.GetOperationAsync(id, ct));
        await ExpectRevoked(() => sdk.PreviewRuleChangeAsync(change, ct));
        await ExpectRevoked(() => sdk.ApplyRuleChangeAsync(Guid.NewGuid(), stale, ct));
        await session.LogoutAsync(ct);
        Console.WriteLine("PASS desktop observed Android removal, lost receipt, preview and pending approval access");
        return 0;
    }
}

using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.Protocol.Identity;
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
        var sdk = CreateSdk(http, session, ct);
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
        await ExpectRevoked(() => sdk.GetOperationAsync(id, ct));
        await ExpectRevoked(() => sdk.PreviewRuleChangeAsync(change, ct));
        await ExpectRevoked(() => sdk.ApplyRuleChangeAsync(Guid.NewGuid(), stale, ct));
        await session.LogoutAsync(ct);
        Console.WriteLine("PASS desktop observed Android removal, lost receipt, preview and pending approval access");
        return 0;
    }

    internal static async Task<int> DefaultsAsync(HttpClient http, AuthSession session, bool incoming, bool reject, CancellationToken ct)
    {
        var sdk = CreateSdk(http, session, ct);
        var initial = await sdk.ObservePolicyAsync(ct);
        var original = new FirewallPolicyProfile("ufw", true, "deny", "allow");
        if (!initial.CanReview || initial.Revision == null || initial.Profiles.Single() != original ||
            (await sdk.ObserveRulesAsync(ct)).RuleSetRevision != initial.Revision) return 140;
        var desired = incoming ? original with { Incoming = reject ? "reject" : "allow" }
            : original with { Outgoing = reject ? "reject" : "deny" };
        var change = new FirewallPolicyIntent(FirewallPolicyAction.SetDefaults, initial.Revision,
            Incoming: desired.Incoming, Outgoing: desired.Outgoing);
        var stale = await sdk.PreviewPolicyAsync(change, ct);
        var review = await sdk.PreviewPolicyAsync(change, ct);
        if (review.ReviewId == null || stale.ReviewId == null || review.Before.Single() != original) return 141;
        var id = Guid.NewGuid();
        var receipt = await sdk.ApplyPolicyAsync(id, review, ct);
        if (receipt.Phase != FirewallOperationPhase.Verified || await sdk.GetPolicyOperationAsync(id, ct) != receipt) return 142;
        var applied = await sdk.ObservePolicyAsync(ct);
        if (!applied.CanReview || applied.Profiles.Single() != desired || applied.Revision == initial.Revision ||
            (await sdk.ObserveRulesAsync(ct)).RuleSetRevision != applied.Revision) return 143;
        Console.WriteLine($"verified {id:D}");
        Console.Out.Flush();
        if (await Console.In.ReadLineAsync(ct) != "handoff") return 144;

        // Android restored the original UFW defaults. The old controller
        // can still observe them, but even a matching revision is insufficient.
        var observed = await sdk.ObservePolicyAsync(ct);
        if (observed.CanReview || observed.Profiles.Single() != original || observed.Revision != initial.Revision) return 145;
        await ExpectRevoked(() => sdk.GetPolicyOperationAsync(id, ct));
        await ExpectRevoked(() => sdk.PreviewPolicyAsync(change, ct));
        await ExpectRevoked(() => sdk.ApplyPolicyAsync(Guid.NewGuid(), stale, ct));
        await session.LogoutAsync(ct);
        Console.WriteLine("PASS desktop observed restored defaults at original revision, receipt, preview and prior approval revoked");
        return 0;
    }

    private static IServerFirewallObservation CreateSdk(HttpClient http, AuthSession session, CancellationToken ct)
    {
        var app = new AppId("relaxkonos.firewall");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        permissions.Granted.Add(AppPermissions.ServerFirewallRead);
        permissions.Granted.Add(AppPermissions.ServerFirewallManage);
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"firewall-{Guid.NewGuid():N}.json"));
        return new ServerFirewallObservationCapability(app, permissions,
            new ExternalServerConnection(memory.Capture(session)), http, new HostElevationBroker(http, session, null!, memory), ct);
    }

    private static async Task ExpectRevoked(Func<Task> request)
    {
        try { await request(); }
        catch (UnauthorizedAccessException) { return; }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Forbidden) { return; }
        throw new InvalidOperationException("Old controller retained firewall rights");
    }

    internal static async Task<int> WindowsAsync(Uri uri, bool guarded, CancellationToken ct)
    {
        if (uri.Scheme != "https" || !IPAddress.TryParse(uri.Host, out _) || uri.UserInfo.Length != 0 ||
            uri.PathAndQuery != "/" || uri.Fragment.Length != 0 || uri.Port < 1024 || !Console.IsInputRedirected) return 64;
        var pin = await Console.In.ReadLineAsync(ct);
        var account = await Console.In.ReadLineAsync(ct);
        var secret = await Console.In.ReadLineAsync(ct);
        if (pin is not { Length: 64 } || !pin.All(char.IsAsciiHexDigitUpper) ||
            account is not { Length: 17 } || !account.StartsWith("rksmb", StringComparison.Ordinal) ||
            !account.Skip(5).All(char.IsAsciiHexDigitLower) || secret is not { Length: 60 }) return 64;
        using var http = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false, UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, cert, _, errors) =>
                errors == System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors &&
                cert != null && cert.NotBefore <= DateTime.Now && DateTime.Now <= cert.NotAfter &&
                cert.GetCertHashString(HashAlgorithmName.SHA256) == pin
        });
        var session = new AuthSession(new RelaxKonOsClient(http), null!, null!);
        var identity = ServerConnectionIdentityRules.Direct(uri.GetLeftPart(UriPartial.Authority));
        var credentials = new LoginRequest(account, secret, ClientPlatformKind.Windows, "firewall-desktop", "1.0");
        await session.LoginAsync(identity, credentials, false, false, ct);
        try
        {
            var sdk = CreateSdk(http, session, ct);
            if (guarded) return await WindowsWritesAsync(http, session, sdk, identity, credentials, ct);
            var set = await sdk.ObserveRulesAsync(ct);
            var policy = await sdk.ObservePolicyAsync(ct);
            if (set.RuleSetRevision == null || set.Rules.Items.Count == 0 ||
                set.Create.Availability != ActionAvailability.RequiresConfirmation ||
                policy is not { CanReview: false, Revision: null, Profiles.Count: 3 }) return 130;
            var change = new FirewallRuleChange(FirewallRuleChangeKind.Create, set.RuleSetRevision, null, null,
                new("deny", "in", "tcp", "192.0.2.1", "any", "49251"));
            var intent = new FirewallPolicyIntent(FirewallPolicyAction.SetEnabled, set.RuleSetRevision, true);
            var ruleReview = await sdk.PreviewRuleChangeAsync(change, ct);
            var policyReview = await sdk.PreviewPolicyAsync(intent, ct);
            if (ruleReview.ReviewId != null || !ruleReview.Blockers.Contains("evidence_unavailable") ||
                policyReview.ReviewId != null || !policyReview.Blockers.Contains("unsupported_profile")) return 131;
            var digest = WindowsDigest(set);
            Console.WriteLine($"READY {set.RuleSetRevision} {digest} {set.Rules.Items.Count}");
            Console.Out.Flush();
            if (await Console.In.ReadLineAsync(ct) != "handoff") return 132;
            var observed = await sdk.ObserveRulesAsync(ct);
            if (observed.Create.Availability != ActionAvailability.Denied || WindowsDigest(observed) != digest ||
                observed.Rules.Items.Any(r => r.Actions.Any(a => a.Availability != ActionAvailability.Denied))) return 133;
            await ExpectRevoked(() => sdk.PreviewRuleChangeAsync(change, ct));
            await ExpectRevoked(() => sdk.PreviewPolicyAsync(intent, ct));
            Console.WriteLine("PASS desktop retains matching read-only ranges after Android takeover, both reviews denied");
            await session.LogoutAsync(ct);
            await session.LoginAsync(identity, credentials, false, false, ct);
            var next = CreateSdk(http, session, ct);
            var fresh = await next.ObserveRulesAsync(ct);
            if (fresh.RuleSetRevision == null || fresh.RuleSetRevision == set.RuleSetRevision ||
                fresh.Create.Availability != ActionAvailability.RequiresConfirmation || WindowsDigest(fresh) != digest) return 134;
            try { await sdk.ObserveRulesAsync(ct); return 135; }
            catch (InvalidOperationException error) when (error.Message == "Firewall connection changed.") { }
            var rechecked = await next.PreviewRuleChangeAsync(change with { ExpectedRuleSetRevision = fresh.RuleSetRevision }, ct);
            if (!rechecked.Blockers.Contains("evidence_unavailable") || rechecked.ReviewId != null) return 136;
            Console.WriteLine("PASS desktop regained control with new revision and retired old SDK");
            Console.Out.Flush();
            return await Console.In.ReadLineAsync(ct) == "complete" ? 0 : 137;
        }
        finally { await session.LogoutAsync(ct); }
    }

    private static async Task<int> WindowsWritesAsync(HttpClient http, AuthSession session, IServerFirewallObservation sdk,
        ServerConnectionIdentity identity, LoginRequest credentials, CancellationToken ct)
    {
        const string name = "RelaxKonOS TCP 48585";
        var source = await Console.In.ReadLineAsync(ct);
        if (!IPAddress.TryParse(source, out var ip) || ip.ToString() != source ||
            ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return 64;
        var initial = await sdk.ObserveRulesAsync(ct);
        if (initial.RuleSetRevision == null || initial.Rules.Items.Any(r => r.Value.DisplayName == name)) return 150;
        var desired = new FirewallRuleSpec("allow", "in", "tcp", source, "any", "48585");
        var change = new FirewallRuleChange(FirewallRuleChangeKind.Create, initial.RuleSetRevision, null, null, desired);
        var stale = await sdk.PreviewRuleChangeAsync(change, ct);
        var review = await sdk.PreviewRuleChangeAsync(change, ct);
        if (stale.ReviewId == null || review.ReviewId == null) return 151;
        var created = Guid.NewGuid();
        var receipt = await sdk.ApplyRuleChangeAsync(created, review, ct);
        if (receipt.Phase != FirewallOperationPhase.Verified || await sdk.GetOperationAsync(created, ct) != receipt) return 152;
        var applied = await sdk.ObserveRulesAsync(ct);
        var allowed = applied.Rules.Items.Single(r => r.Value.DisplayName == name);
        if (allowed.Value.EditableSpec() != desired || applied.RuleSetRevision == initial.RuleSetRevision) return 153;
        Console.WriteLine($"CREATED {created:D} {applied.RuleSetRevision} {WindowsDigest(applied)} {applied.Rules.Items.Count}");
        Console.Out.Flush();
        var handoff = (await Console.In.ReadLineAsync(ct))?.Split(' ');
        if (handoff is not [var rawId, var digest] || !Guid.TryParseExact(rawId, "D", out var updated) ||
            updated == Guid.Empty || updated == created) return 154;
        var observed = await sdk.ObserveRulesAsync(ct);
        if (observed.Create.Availability != ActionAvailability.Denied || WindowsDigest(observed) != digest ||
            observed.Rules.Items.Any(r => r.Actions.Any(a => a.Availability != ActionAvailability.Denied))) return 155;
        await ExpectRevoked(() => sdk.GetOperationAsync(created, ct));
        await ExpectRevoked(() => sdk.PreviewRuleChangeAsync(change, ct));
        await ExpectRevoked(() => sdk.ApplyRuleChangeAsync(Guid.NewGuid(), stale, ct));
        Console.WriteLine("REVOKED");
        Console.Out.Flush();

        await session.LogoutAsync(ct);
        await session.LoginAsync(identity, credentials, false, false, ct);
        var next = CreateSdk(http, session, ct);
        var fresh = await next.ObserveRulesAsync(ct);
        if (fresh.RuleSetRevision == null || fresh.RuleSetRevision == observed.RuleSetRevision ||
            WindowsDigest(fresh) != digest) return 156;
        try { await sdk.ObserveRulesAsync(ct); return 157; }
        catch (InvalidOperationException error) when (error.Message == "Firewall connection changed.") { }
        await ExpectRevoked(() => next.GetOperationAsync(updated, ct));
        var denied = fresh.Rules.Items.Single(r => r.Value.DisplayName == name);
        if (denied.Value.EditableSpec() != (desired with { Action = "deny" }) ||
            denied.ResourceKey == allowed.ResourceKey || denied.Revision == allowed.Revision) return 158;
        var remove = new FirewallRuleChange(FirewallRuleChangeKind.Remove, fresh.RuleSetRevision,
            denied.ResourceKey, denied.Revision, null);
        var removal = await next.PreviewRuleChangeAsync(remove, ct);
        if (removal.ReviewId == null) return 159;
        var id = Guid.NewGuid();
        var result = await next.ApplyRuleChangeAsync(id, removal, ct);
        var final = await next.ObserveRulesAsync(ct);
        if (result.Phase != FirewallOperationPhase.Verified || await next.GetOperationAsync(id, ct) != result ||
            final.Rules.Items.Any(r => r.Value.DisplayName == name) || WindowsDigest(final) != WindowsDigest(initial)) return 160;
        Console.WriteLine($"REMOVED {id:D} {WindowsDigest(final)}");
        Console.Out.Flush();
        return await Console.In.ReadLineAsync(ct) == "complete" ? 0 : 161;
    }

    // Both clients hash only public, ordered values. Session-scoped identifiers are compared separately.
    private static string WindowsDigest(FirewallRuleSet set)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Field(string value) => hash.AppendData(Encoding.UTF8.GetBytes(value + "\0"));
        void Range(string[] values, bool? negated)
        {
            Field(negated switch { null => "?", true => "-", false => "+" });
            foreach (var value in values) Field(value);
            Field("");
        }
        foreach (var row in set.Rules.Items)
        {
            var w = row.Value.Windows ?? throw new InvalidDataException();
            Field(row.Value.Action);
            Field(row.Value.Direction);
            Field(w.Ports!.Protocol!.ToLowerInvariant());
            Range(w.Addresses!.Local!, w.Addresses.Negated);
            Range(w.Addresses.Remote!, w.Addresses.Negated);
            Range(w.Ports.Local!, w.Ports.Negated);
            Range(w.Ports.Remote!, w.Ports.Negated);
            Range(w.Interfaces!.Aliases!, w.Interfaces.Negated);
            foreach (var filter in new[] { w.Application!, w.Service! })
                Range([filter.Restricted ? "restricted" : "any"], filter.Negated);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

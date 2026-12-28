using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Privileged;

namespace RelaxKonOS.Server.Firewall;

internal sealed class FirewallGuardHost(IPrivilegedOperationTransport transport, FirewallReferenceLedger ledger,
    bool rules, bool defaults, bool windows) : IFirewallSafetyAuthority
{
    private sealed record Proposal(string Source, string Port, string Before, string After,
        string Selector, string Native, string Expected, string References, string Management,
        string Console, string Recovery, DateTimeOffset Expires, Guid? WindowsId = null)
    {
        public FirewallRuleSpec? Rule(string action) => action == "absent"
            ? null : new(action, "in", "tcp", Source, "any", Port);
    }

    private async Task<T> SendAsync<T>(FirewallGuardRequest command, CancellationToken ct) where T : class
    {
        var result = await transport.ExecuteAsync(new(windows ? PrivilegedOperationKind.FirewallWindowsGuard :
            PrivilegedOperationKind.FirewallUfwGuard, FirewallGuard: command), ct);
        if (!result.Success || result.OutputBase64 is not { Length: > 0 and <= 5464 } encoded)
            throw new IOException("Firewall guard unavailable");
        try
        {
            return JsonSerializer.Deserialize<T>(Convert.FromBase64String(encoded), JsonSerializerOptions.Web)
                ?? throw new InvalidDataException();
        }
        catch (Exception e) when (e is FormatException or JsonException)
        {
            throw new InvalidDataException("Invalid firewall guard response", e);
        }
    }

    private sealed record DefaultsProposal(string BeforeIncoming, string BeforeOutgoing, string Incoming, string Outgoing,
        string Native, string Expected, string References, string Management, string Console, string Recovery,
        string AllowProbe, string DenyProbe, DateTimeOffset Expires)
    {
        private static bool Supported(string action) => action is "allow" or "deny" or "reject";

        public bool Matches(FirewallPolicyIntent change) =>
            change.Action == FirewallPolicyAction.SetDefaults && change.Enabled == null &&
            Supported(BeforeIncoming) && Supported(BeforeOutgoing) &&
            Supported(Incoming) && Supported(Outgoing) &&
            (Incoming == BeforeIncoming) != (Outgoing == BeforeOutgoing) &&
            Incoming == change.Incoming && Outgoing == change.Outgoing && Native != Expected &&
            new[] { Native, Expected, References, Management, Console, Recovery, AllowProbe, DenyProbe }
                .All(hash => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit));
    }

    public async Task<FirewallPolicyEvidence?> InspectPolicyAsync(FirewallReadGrant grant, FirewallPolicyIntent change,
        CancellationToken ct)
    {
        if (!defaults || grant.Platform != HostPlatformKind.Linux || change.Action != FirewallPolicyAction.SetDefaults ||
            await ledger.HasResponsibilitiesAsync(ct)) return null;
        DefaultsProposal p;
        try { p = await SendAsync<DefaultsProposal>(new("inspect-defaults"), ct); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException) { return null; }
        if (!p.Matches(change)) return null;
        return new(change.ExpectedRevision, p.Native, true, true, p.Management, p.Console, p.Recovery,
            p.AllowProbe, p.DenyProbe, p.Expires) { RequiredIncoming = p.BeforeIncoming, RequiredOutgoing = p.BeforeOutgoing };
    }

    public async Task<FirewallInspection?> InspectAsync(FirewallReadGrant grant, FirewallRuleChange change, CancellationToken ct)
    {
        if (!rules || grant.Platform != (windows ? HostPlatformKind.Windows : HostPlatformKind.Linux) ||
            change.ExpectedRuleSetRevision == null) return null;
        Proposal p;
        try { p = await SendAsync<Proposal>(new("inspect"), ct); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException) { return null; }
        bool Supported(string action) => action is "absent" or "deny" or "allow" || !windows && action == "reject";
        if (!Supported(p.Before) || !Supported(p.After) ||
            p.Before == p.After || (change.Kind == FirewallRuleChangeKind.Create) != (p.Before == "absent") ||
            p.Rule(p.After) != change.Desired || p.Expected == p.Native ||
            new[] { p.Selector, p.Native, p.Expected, p.References, p.Management, p.Console, p.Recovery }
                .Any(hash => hash is not { Length: 64 } || !hash.All(char.IsAsciiHexDigit))) return null;

        if (windows)
        {
            if (p.WindowsId is not Guid id || id == Guid.Empty ||
                change.Kind != FirewallRuleChangeKind.Create && change.RuleRef !=
                    FirewallRuleObservation.WindowsLocalRef(grant, "RelaxKonOS-Rule-" + id.ToString("N"))) return null;
        }
        else if (p.WindowsId != null) return null;
        var binding = new FirewallBinding(grant.Scope.HostId, grant.Platform, windows ? "PersistentStore" : "ufw", p.Selector);
        var before = p.Rule(p.Before);
        var current = before == null ? null : new FirewallNativeState(binding, p.Native, before, null);
        return new(new FirewallChangeEvidence(change.ExpectedRuleSetRevision, null, p.Native, p.References,
            false, false, true, true, p.Management, p.Console, p.Recovery, p.Expires) { RequiredBefore = before },
            [new(change.RuleRef, binding, current)]);
    }

    internal IConditionalFirewallHost<VerifiedFirewallChange> Rules => new Executor<VerifiedFirewallChange>(this, PrepareAsync);
    internal IConditionalFirewallHost<VerifiedFirewallPolicy> Defaults => new Executor<VerifiedFirewallPolicy>(this, PrepareAsync);

    private async Task<FirewallRecoveryPlan<VerifiedFirewallPolicy>> PrepareAsync(Guid id, VerifiedFirewallPolicy approved,
        CancellationToken ct)
    {
        var p = await SendAsync<DefaultsProposal>(new("inspect-defaults"), ct);
        if (!p.Matches(approved.Change) || p.Recovery != approved.RecoveryRevision ||
            p.Native != approved.NativeRevision || p.Expires < approved.ExpiresAt ||
            p.BeforeIncoming != approved.Evidence.RequiredIncoming || p.BeforeOutgoing != approved.Evidence.RequiredOutgoing)
            throw new FirewallReviewException("firewall.review_conflict", 409);
        return new(id, approved, p.Expected, p.Recovery);
    }

    private async Task<FirewallRecoveryPlan<VerifiedFirewallChange>> PrepareAsync(Guid id, VerifiedFirewallChange approved,
        CancellationToken ct)
    {
        var p = await SendAsync<Proposal>(new("inspect"), ct);
        if (p.Recovery != approved.RecoveryRevision || p.Native != approved.NativeRevision ||
            p.Expires < approved.ExpiresAt || p.Rule(p.After) != approved.Change.Desired)
            throw new FirewallReviewException("firewall.review_conflict", 409);
        return new(id, approved, p.Expected, p.Recovery);
    }

    private sealed class Executor<T>(FirewallGuardHost host,
        Func<Guid, T, CancellationToken, Task<FirewallRecoveryPlan<T>>> prepare) : IConditionalFirewallHost<T>
        where T : IVerifiedFirewallChange
    {
        public Task<FirewallRecoveryPlan<T>> PrepareAsync(Guid id, T approved, CancellationToken ct) =>
            prepare(id, approved, ct);

        public Task<FirewallNativeReceipt> ApplyIfCurrentAsync(FirewallRecoveryPlan<T> plan, CancellationToken ct) =>
            host.SendAsync<FirewallNativeReceipt>(new("apply", plan.OperationId, plan.ProtectedOriginal,
                plan.Approved.ExpiresAt.ToUnixTimeMilliseconds()), ct);

        public async Task<FirewallNativeReceipt?> ReadReceiptAsync(FirewallRecoveryPlan<T> plan, CancellationToken ct)
        {
            try { return await host.SendAsync<FirewallNativeReceipt>(new("receipt", plan.OperationId, plan.ProtectedOriginal), ct); }
            catch (IOException) { return null; }
        }

        public Task<FirewallChecks> CheckAsync(FirewallRecoveryPlan<T> plan, bool original, CancellationToken ct) =>
            host.SendAsync<FirewallChecks>(new("check", plan.OperationId, plan.ProtectedOriginal), ct);

        public Task<FirewallNativeReceipt> RestoreIfCurrentAsync(FirewallRecoveryPlan<T> plan, CancellationToken ct) =>
            host.SendAsync<FirewallNativeReceipt>(new("restore", plan.OperationId, plan.ProtectedOriginal), ct);
    }
}

using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Privileged;

namespace RelaxKonOS.Server.Firewall;

internal sealed class UfwGuardHost(IPrivilegedOperationTransport transport) :
    IFirewallSafetyAuthority, IConditionalFirewallHost<VerifiedFirewallChange>
{
    private sealed record Proposal(string Source, string Port, string Before, string After,
        string Selector, string Native, string Expected, string References, string Management,
        string Console, string Recovery, DateTimeOffset Expires)
    {
        public FirewallRuleSpec? Rule(string action) => action == "absent"
            ? null : new(action, "in", "tcp", Source, "any", Port);
    }

    private async Task<T> SendAsync<T>(UfwGuardRequest command, CancellationToken ct) where T : class
    {
        var result = await transport.ExecuteAsync(new(PrivilegedOperationKind.FirewallUfwGuard, FirewallGuard: command), ct);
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

    public Task<FirewallPolicyEvidence?> InspectPolicyAsync(FirewallReadGrant grant, FirewallPolicyIntent change,
        CancellationToken ct) => Task.FromResult<FirewallPolicyEvidence?>(null);

    public async Task<FirewallInspection?> InspectAsync(FirewallReadGrant grant, FirewallRuleChange change, CancellationToken ct)
    {
        if (grant.Platform != HostPlatformKind.Linux || change.ExpectedRuleSetRevision == null) return null;
        Proposal p;
        try { p = await SendAsync<Proposal>(new("inspect"), ct); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException) { return null; }
        if (p.Before is not ("absent" or "deny" or "allow") || p.After is not ("absent" or "deny" or "allow") ||
            p.Before == p.After || (change.Kind == FirewallRuleChangeKind.Create) != (p.Before == "absent") ||
            p.Rule(p.After) != change.Desired || p.Expected == p.Native ||
            new[] { p.Selector, p.Native, p.Expected, p.References, p.Management, p.Console, p.Recovery }
                .Any(hash => hash is not { Length: 64 } || !hash.All(char.IsAsciiHexDigit))) return null;

        var binding = new FirewallBinding(grant.Scope.HostId, grant.Platform, "ufw", p.Selector);
        var before = p.Rule(p.Before);
        var current = before == null ? null : new FirewallNativeState(binding, p.Native, before, null);
        return new(new FirewallChangeEvidence(change.ExpectedRuleSetRevision, null, p.Native, p.References,
            false, false, true, true, p.Management, p.Console, p.Recovery, p.Expires) { RequiredBefore = before },
            [new(change.RuleRef, binding, current)]);
    }

    public async Task<FirewallRecoveryPlan<VerifiedFirewallChange>> PrepareAsync(Guid id, VerifiedFirewallChange approved,
        CancellationToken ct)
    {
        var p = await SendAsync<Proposal>(new("inspect"), ct);
        if (p.Recovery != approved.RecoveryRevision || p.Native != approved.NativeRevision ||
            p.Expires < approved.ExpiresAt || p.Rule(p.After) != approved.Change.Desired)
            throw new FirewallReviewException("firewall.review_conflict", 409);
        return new(id, approved, p.Expected, p.Recovery);
    }

    public Task<FirewallNativeReceipt> ApplyIfCurrentAsync(FirewallRecoveryPlan<VerifiedFirewallChange> plan, CancellationToken ct) =>
        SendAsync<FirewallNativeReceipt>(new("apply", plan.OperationId, plan.ProtectedOriginal,
            plan.Approved.ExpiresAt.ToUnixTimeMilliseconds()), ct);

    public async Task<FirewallNativeReceipt?> ReadReceiptAsync(FirewallRecoveryPlan<VerifiedFirewallChange> plan, CancellationToken ct)
    {
        try { return await SendAsync<FirewallNativeReceipt>(new("receipt", plan.OperationId, plan.ProtectedOriginal), ct); }
        catch (IOException) { return null; }
    }

    public Task<FirewallChecks> CheckAsync(FirewallRecoveryPlan<VerifiedFirewallChange> plan, bool original, CancellationToken ct) =>
        SendAsync<FirewallChecks>(new("check", plan.OperationId, plan.ProtectedOriginal), ct);

    public Task<FirewallNativeReceipt> RestoreIfCurrentAsync(FirewallRecoveryPlan<VerifiedFirewallChange> plan, CancellationToken ct) =>
        SendAsync<FirewallNativeReceipt>(new("restore", plan.OperationId, plan.ProtectedOriginal), ct);
}

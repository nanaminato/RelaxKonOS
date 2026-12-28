using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;

namespace RelaxKonOS.Server.Firewall;

// Host only. Raw CIM profile identities and recovery evidence never enter the public rule response.
internal sealed record FirewallPolicyState(bool? Enabled, string? Incoming, string? Outgoing,
    WindowsPolicyProfile[]? Profiles)
{
    private static string Name(string id) => id.ToLowerInvariant() switch
    {
        "domain" => "domain", "public" => "public", "private" => "private", _ => "unknown"
    };

    // Profile Enabled is a GPO boolean (0 false, 1 true, 2 not configured), unlike rule Enabled.
    internal bool Supported => Profiles == null
        ? Enabled == true && Incoming is "allow" or "deny" or "reject" && Outgoing is "allow" or "deny" or "reject"
        : Profiles.Length == 3 && Profiles.Select(p => Name(p.Id)).ToHashSet().SetEquals(["domain", "public", "private"]) &&
            Profiles.All(p => p.Enabled is 0 or 1 && p.Incoming is 2 or 4 && p.Outgoing is 2 or 4 &&
                p.AllowLocalRules == 1 && p.AllowInboundRules == 1 && p.ExcludedInterfaces is { Length: 0 });

    internal FirewallPolicyProfile[] Project()
    {
        static string? Action(ushort? value) => value switch { 2 => "allow", 4 => "deny", _ => null };
        static string? Default(string? value) => value is "allow" or "deny" or "reject" ? value : null;
        if (Profiles == null) return Enabled == null ? [] : [new("ufw", Enabled, Default(Incoming), Default(Outgoing))];
        return Profiles.Select(p => new FirewallPolicyProfile(Name(p.Id),
            p.Enabled switch { 1 => true, 0 => false, _ => null }, Action(p.Incoming), Action(p.Outgoing))).ToArray();
    }
}

internal sealed record VerifiedFirewallPolicy(FirewallPolicyIntent Change, FirewallPolicyEvidence Evidence)
    : IVerifiedFirewallChange
{
    public string NativeRevision => Evidence.NativeRevision;
    public string RecoveryRevision => Evidence.RecoveryRevision;
    public DateTimeOffset ExpiresAt => Evidence.ValidUntil;
}

internal sealed record FirewallPolicyEvidence(string RuleSetRevision, string NativeRevision, bool CanConditionallyApply,
    bool LocalAuthority, string ManagementPath, string IndependentConsole, string RecoveryRevision,
    string AllowProbe, string DenyProbe, DateTimeOffset ValidUntil)
{
    public string? RequiredIncoming { get; init; }
    public string? RequiredOutgoing { get; init; }
}
internal sealed record FirewallPolicyPreview(FirewallPolicyState Before, FirewallPolicyIntent Change,
    string[] Blockers, string? ReviewId = null, DateTimeOffset? ExpiresAt = null);

internal sealed class FirewallPolicyReview(FirewallRuleObservation observer, TimeProvider clock,
    Func<FirewallReadGrant, FirewallPolicyAction, CancellationToken, Task<bool>> authorized,
    Func<FirewallReadGrant, FirewallPolicyIntent, CancellationToken, Task<FirewallPolicyEvidence?>> inspect)
{
    private static readonly IDataProtector Protector = new EphemeralDataProtectionProvider()
        .CreateProtector("RelaxKonOS.Firewall.PolicyReview.v1");
    private sealed record Ticket(string Digest, DateTimeOffset Until);
    private static FirewallReviewException Conflict() => new("firewall.policy_conflict", 409);

    private static string Digest(FirewallReadGrant grant, FirewallPolicyIntent intent, FirewallPolicyEvidence proof) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            grant.Generation, grant.Platform, intent, Evidence = proof with { ValidUntil = default }
        })));

    internal async Task<FirewallPolicyPreview> PreviewAsync(FirewallReadGrant grant, FirewallPolicyIntent intent,
        CancellationToken ct)
    {
        var (preview, proof) = await EvaluateAsync(grant, intent, ct);
        if (proof == null || preview.Blockers.Length != 0) return preview;
        var until = clock.GetUtcNow().AddMinutes(2);
        if (proof.ValidUntil < until) until = proof.ValidUntil;
        if (until <= clock.GetUtcNow()) throw Conflict();
        var ticket = new Ticket(Digest(grant, intent, proof), until);
        return preview with { ReviewId = Protector.Protect(JsonSerializer.Serialize(ticket)), ExpiresAt = until };
    }

    // Under the host mutation lock, after separate action-specific elevation.
    internal async Task<FirewallPolicyEvidence> RevalidateAsync(FirewallReadGrant grant, FirewallPolicyIntent intent,
        string reviewId, CancellationToken ct)
    {
        await CheckAsync(grant, intent.Action, ct);
        if (reviewId is not { Length: > 0 and <= 4096 }) throw Conflict();
        Ticket ticket;
        try { ticket = JsonSerializer.Deserialize<Ticket>(Protector.Unprotect(reviewId)) ?? throw Conflict(); }
        catch (Exception e) when (e is CryptographicException or FormatException or JsonException) { throw Conflict(); }
        if (ticket.Until <= clock.GetUtcNow()) throw Conflict();
        var (preview, proof) = await EvaluateAsync(grant, intent, ct);
        if (proof == null || preview.Blockers.Length != 0 || ticket.Until <= clock.GetUtcNow() ||
            ticket.Until > proof.ValidUntil || ticket.Digest != Digest(grant, intent, proof)) throw Conflict();
        return proof with { ValidUntil = ticket.Until };
    }

    private async Task CheckAsync(FirewallReadGrant grant, FirewallPolicyAction action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!await authorized(grant, action, ct)) throw new UnauthorizedAccessException();
        ct.ThrowIfCancellationRequested();
    }

    private async Task<(FirewallPolicyPreview, FirewallPolicyEvidence?)> EvaluateAsync(
        FirewallReadGrant grant, FirewallPolicyIntent intent, CancellationToken ct)
    {
        await CheckAsync(grant, intent.Action, ct);
        bool Policy(string? value) => value is "allow" or "deny" ||
            value == "reject" && grant.Platform == HostPlatformKind.Linux;
        if (intent.Action switch
        {
            FirewallPolicyAction.SetEnabled => intent.Enabled == null || intent.Incoming != null || intent.Outgoing != null,
            FirewallPolicyAction.SetDefaults => intent.Enabled != null || !Policy(intent.Incoming) || !Policy(intent.Outgoing),
            _ => true
        }) throw new FirewallReviewException("firewall.invalid_policy", 400);

        var (set, state) = await observer.ObserveAsync(grant, ct);
        await CheckAsync(grant, intent.Action, ct);
        var blockers = new List<string>();
        FirewallPolicyPreview Result() => new(state, intent, blockers.ToArray());
        if (set.RuleSetRevision == null)
        {
            blockers.Add("incomplete_policy");
            return (Result(), null);
        }
        if (string.IsNullOrWhiteSpace(intent.ExpectedRevision))
            throw new FirewallReviewException("firewall.revision_required", 428);
        if (intent.ExpectedRevision != set.RuleSetRevision) throw Conflict();
        if (grant.Platform == HostPlatformKind.Linux)
        {
            if (!Policy(state.Incoming) || !Policy(state.Outgoing)) blockers.Add("unknown_defaults");
            if (intent.Enabled == state.Enabled || intent.Incoming == state.Incoming && intent.Outgoing == state.Outgoing)
                blockers.Add("unchanged");
        }
        else if (!state.Supported || state.Profiles is not { } profiles) blockers.Add("unsupported_profile");
        else if (profiles.All(p => intent.Enabled is { } enabled ? enabled == (p.Enabled == 1) :
            intent.Incoming == (p.Incoming == 2 ? "allow" : "deny") &&
            intent.Outgoing == (p.Outgoing == 2 ? "allow" : "deny"))) blockers.Add("unchanged");
        if (blockers.Count != 0) return (Result(), null);

        var proof = await inspect(grant, intent, ct);
        await CheckAsync(grant, intent.Action, ct);
        if (proof == null) { blockers.Add("evidence_unavailable"); return (Result(), null); }
        if (proof.RuleSetRevision != set.RuleSetRevision ||
            proof.RequiredIncoming != null && proof.RequiredIncoming != state.Incoming ||
            proof.RequiredOutgoing != null && proof.RequiredOutgoing != state.Outgoing) throw Conflict();
        if (!proof.CanConditionallyApply || string.IsNullOrWhiteSpace(proof.NativeRevision))
            blockers.Add("conditional_write_unavailable");
        if (!proof.LocalAuthority) blockers.Add("managed_policy");
        if (string.IsNullOrWhiteSpace(proof.ManagementPath)) blockers.Add("management_unverified");
        if (string.IsNullOrWhiteSpace(proof.IndependentConsole) || proof.IndependentConsole == proof.ManagementPath)
            blockers.Add("independent_console_required");
        if (string.IsNullOrWhiteSpace(proof.RecoveryRevision)) blockers.Add("recovery_required");
        if (string.IsNullOrWhiteSpace(proof.AllowProbe) || string.IsNullOrWhiteSpace(proof.DenyProbe) ||
            proof.AllowProbe == proof.DenyProbe) blockers.Add("verification_required");
        if ((await observer.ReadAsync(grant, ct)).RuleSetRevision != set.RuleSetRevision) throw Conflict();
        await CheckAsync(grant, intent.Action, ct);
        if (proof.ValidUntil <= clock.GetUtcNow()) blockers.Add("evidence_unavailable");
        return (Result(), proof);
    }
}

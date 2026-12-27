using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;
using static RelaxKonOS.Protocol.Firewall.FirewallRuleChangeKind;

namespace RelaxKonOS.Server.Firewall;

internal sealed class FirewallReviewException(string code, int status) : Exception(code)
{
    internal string Code => code;
    internal int Status => status;
}

// Issued by the trusted host for this exact intent. No safety claim is accepted from the caller.
internal sealed record FirewallChangeEvidence(string RuleSetRevision, string? CompanionRef, string? NativeRevision,
    string? ReferenceRevision, bool Referenced, bool Collision, bool ConditionalWrite, bool CanRepresent,
    string? ManagementPath, string? IndependentConsole, string? RecoveryRevision, DateTimeOffset ValidUntil)
{
    internal FirewallRuleSpec? RequiredBefore { get; init; }
}

internal sealed record VerifiedFirewallChange(FirewallRuleChange Change, FirewallChangeEvidence Evidence,
    DateTimeOffset ExpiresAt) : IVerifiedFirewallChange
{
    public string NativeRevision => Evidence.NativeRevision!;
    public string RecoveryRevision => Evidence.RecoveryRevision!;
}

internal sealed class FirewallRuleReview(FirewallRuleObservation observer, TimeProvider clock,
    Func<FirewallReadGrant, CancellationToken, Task<bool>> manage,
    Func<FirewallReadGrant, FirewallRuleChange, CancellationToken, Task<FirewallChangeEvidence?>> inspect)
{
    private static readonly IDataProtector Protector = new EphemeralDataProtectionProvider()
        .CreateProtector("RelaxKonOS.Firewall.RuleReview.v1");
    private sealed record Ticket(string Fingerprint, DateTimeOffset Expires);
    private static FirewallReviewException Conflict() => new("firewall.review_conflict", 409);
    private static FirewallReviewException Invalid() => new("firewall.invalid_change", 400);

    internal async Task<FirewallRulePreview> PreviewRuleChangeAsync(FirewallReadGrant grant,
        FirewallRuleChange change, CancellationToken ct)
    {
        var (preview, evidence) = await EvaluateAsync(grant, change, ct);
        if (preview.Blockers.Count != 0 || evidence == null) return preview;
        var until = clock.GetUtcNow().AddMinutes(2);
        if (until > evidence.ValidUntil) until = evidence.ValidUntil;
        if (until <= clock.GetUtcNow()) throw Conflict();
        var ticket = new Ticket(Fingerprint(grant, change, evidence), until);
        return preview with { ReviewId = Protector.Protect(JsonSerializer.Serialize(ticket)), ExpiresAt = until };
    }

    // Called inside the host mutation lock. It cannot extend the original approval.
    internal async Task<VerifiedFirewallChange> RevalidateAsync(FirewallReadGrant grant,
        FirewallRuleChange change, string reviewId, CancellationToken ct)
    {
        await CheckAsync(grant, ct);
        if (reviewId is not { Length: > 0 and <= 4096 }) throw Invalid();
        Ticket ticket;
        try { ticket = JsonSerializer.Deserialize<Ticket>(Protector.Unprotect(reviewId)) ?? throw Conflict(); }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException) { throw Conflict(); }
        if (ticket.Expires <= clock.GetUtcNow()) throw Conflict();
        var (preview, evidence) = await EvaluateAsync(grant, change, ct);
        if (preview.Blockers.Count != 0 || evidence == null || ticket.Expires <= clock.GetUtcNow() ||
            ticket.Expires > evidence.ValidUntil || ticket.Fingerprint != Fingerprint(grant, change, evidence))
            throw Conflict();
        return new(change, evidence, ticket.Expires);
    }

    private static string Fingerprint(FirewallReadGrant grant, FirewallRuleChange change, FirewallChangeEvidence proof) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            grant.Generation, grant.Platform, change, proof.RuleSetRevision, proof.CompanionRef,
            proof.NativeRevision, proof.ReferenceRevision, proof.ManagementPath, proof.IndependentConsole, proof.RecoveryRevision
        })));

    private async Task CheckAsync(FirewallReadGrant grant, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!await manage(grant, ct)) throw new UnauthorizedAccessException();
        ct.ThrowIfCancellationRequested();
    }

    private async Task<(FirewallRulePreview, FirewallChangeEvidence?)> EvaluateAsync(
        FirewallReadGrant grant, FirewallRuleChange change, CancellationToken ct)
    {
        await CheckAsync(grant, ct);
        Validate(grant.Platform, change);
        var set = await observer.ReadAsync(grant, ct);
        await CheckAsync(grant, ct);
        if (set.RuleSetRevision == null || change.ExpectedRuleSetRevision != set.RuleSetRevision) throw Conflict();
        var affected = new List<FirewallRuleImpact>();
        var blockers = new List<string>();
        if (change.Kind != Create)
        {
            var target = set.Rules.Items.SingleOrDefault(i => i.ResourceKey == change.RuleRef);
            if (target == null || target.Revision != change.ExpectedRevision || target.Value.Ambiguous) throw Conflict();
            affected.Add(new(target.ResourceKey, target.Value));
            if (target.Origin is not ("native" or "local")) blockers.Add("managed_policy");
            if (target.Value.EditableSpec() == null) blockers.Add("unsupported_scope");
        }

        var proof = await inspect(grant, change, ct);
        await CheckAsync(grant, ct);
        if (proof == null || proof.ValidUntil <= clock.GetUtcNow()) blockers.Add("evidence_unavailable");
        else
        {
            if (proof.RuleSetRevision != set.RuleSetRevision ||
                proof.RequiredBefore != null && affected.SingleOrDefault()?.Before.EditableSpec() != proof.RequiredBefore)
                throw Conflict();
            if (proof.CompanionRef != null)
            {
                var other = set.Rules.Items.SingleOrDefault(i => i.ResourceKey == proof.CompanionRef);
                if (other?.Value.Ufw is not { } companion || other.Revision == null || other.Value.Ambiguous ||
                    affected.SingleOrDefault()?.Before is not { Ufw: { } primary } before ||
                    primary.Family == companion.Family || primary with { Family = companion.Family } != companion ||
                    before.Action != other.Value.Action || before.Direction != other.Value.Direction) throw Conflict();
                affected.Add(new(other.ResourceKey, other.Value));
            }
            // A single explicit endpoint fixes the family for every affected physical rule.
            if (change.Kind == Update && change.Desired is { } replacement)
            {
                var endpoint = replacement.Source == "any" ? replacement.Destination : replacement.Source;
                if (endpoint != "any")
                {
                    var family = endpoint.Contains(':') ? "IPv6" : "IPv4";
                    if (affected.Any(item => item.Before.Ufw is { } range && range.Family != family))
                        blockers.Add("unsupported_scope");
                }
            }
            if (proof.Collision) blockers.Add("rule_collision");
            if (!proof.ConditionalWrite || string.IsNullOrWhiteSpace(proof.NativeRevision)) blockers.Add("conditional_write_unavailable");
            if (!proof.CanRepresent) blockers.Add("unsupported_scope");
            if (proof.Referenced || string.IsNullOrWhiteSpace(proof.ReferenceRevision)) blockers.Add("references_unresolved");
            if (string.IsNullOrWhiteSpace(proof.ManagementPath)) blockers.Add("management_unverified");
            if (string.IsNullOrWhiteSpace(proof.IndependentConsole) || proof.ManagementPath == proof.IndependentConsole)
                blockers.Add("independent_console_required");
            if (string.IsNullOrWhiteSpace(proof.RecoveryRevision)) blockers.Add("recovery_required");
        }

        // UFW can skip an insert with exit code zero when an existing selector has
        // the opposite action. A fresh observation and explicit update are required.
        if (change.Desired is { } desired && set.Rules.Items.Any(i => i.ResourceKey != change.RuleRef &&
            i.ResourceKey != proof?.CompanionRef &&
            i.Value.Ufw is { } range && i.Value.Direction == desired.Direction &&
            range.Source == (desired.Source == "any" ? "Anywhere" : desired.Source) &&
            range.Destination == (desired.Destination == "any" ? "Anywhere" : desired.Destination) &&
            range.Port == desired.Port && range.Protocol == desired.Protocol))
            blockers.Add("rule_collision");

        // Dependency checks may span a policy edit, so require the same complete set again.
        if ((await observer.ReadAsync(grant, ct)).RuleSetRevision != set.RuleSetRevision) throw Conflict();
        await CheckAsync(grant, ct);
        if (proof != null && proof.ValidUntil <= clock.GetUtcNow()) blockers.Add("evidence_unavailable");
        return (new(null, null, change, affected, blockers.Distinct().ToArray()), proof);
    }

    private static void Validate(HostPlatformKind platform, FirewallRuleChange change)
    {
        static bool Token(string? text) => text is { Length: 64 } && text.All(char.IsAsciiHexDigitUpper);
        static bool Endpoint(string? value)
        {
            if (value == "any") return true;
            if (value is not { Length: > 0 and <= 64 } || !WindowsFirewallValidation.IsAddress(value)) return false;
            var parts = value.Split('/');
            if (!IPAddress.TryParse(parts[0], out var ip) || ip.ToString() != parts[0]) return false;
            if (parts.Length == 1) return true;
            if (!parts[1].All(char.IsAsciiDigit) || !int.TryParse(parts[1], out var bits)) return false;
            var bytes = ip.GetAddressBytes();
            return Enumerable.Range(bits, bytes.Length * 8 - bits).All(bit => (bytes[bit / 8] & 128 >> (bit % 8)) == 0);
        }
        if (!Enum.IsDefined(change.Kind) || (change.Kind == Remove) != (change.Desired == null) ||
            change.Kind == Create && (change.RuleRef != null || change.ExpectedRevision != null) ||
            change.Kind != Create && !Token(change.RuleRef)) throw Invalid();
        if (string.IsNullOrWhiteSpace(change.ExpectedRuleSetRevision) ||
            change.Kind != Create && string.IsNullOrWhiteSpace(change.ExpectedRevision))
            throw new FirewallReviewException("firewall.revision_required", 428);
        if (!Token(change.ExpectedRuleSetRevision) || change.Kind != Create && !Token(change.ExpectedRevision)) throw Invalid();
        if (change.Desired is not { } spec) return;
        if (spec.Action is not ("allow" or "deny" or "limit" or "reject") ||
            platform == HostPlatformKind.Windows && spec.Action is "limit" or "reject" ||
            spec.Direction is not ("in" or "out") || spec.Protocol is not ("tcp" or "udp" or "any") ||
            !Endpoint(spec.Source) || !Endpoint(spec.Destination) ||
            spec.Source != "any" && spec.Destination != "any" && spec.Source.Contains(':') != spec.Destination.Contains(':') ||
            !WindowsFirewallValidation.IsPort(spec.Port) || spec.Port != "any" &&
                (spec.Protocol == "any" || !spec.Port.All(c => char.IsAsciiDigit(c) || c == ':'))) throw Invalid();
    }
}

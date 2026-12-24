using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.ServerModule.Tailscale.Contracts;

namespace RelaxKonOS.Server.Tailscale;

internal sealed record TailscaleReadGrant(ObservationScope Scope, Guid Generation, bool Manage);
internal sealed record TailscaleAccessEvidence(string Instance, string ManagementPath, string IndependentConsole,
    string RecoveryRevision, DateTimeOffset ValidUntil);

internal sealed class TailscaleControlReview(ITailscaleNodeReader reader, TimeProvider clock,
    Func<TailscaleReadGrant, CancellationToken, Task<bool>> current,
    Func<TailscaleReadGrant, string, CancellationToken, Task<TailscaleAccessEvidence?>> inspect)
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
    private static string Digest(object value) =>
        Convert.ToHexString(HMACSHA256.HashData(Key, JsonSerializer.SerializeToUtf8Bytes(value)));

    internal static string RecoveryReference(TailscaleReadGrant grant, Guid operationId, bool login,
        string revision, DateTimeOffset expiresAt)
    {
        var scope = grant.Scope;
        return Digest(new
        {
            purpose = "recovery", scope.HostId, scope.SubjectId, scope.DeviceId, scope.WorkspaceId,
            scope.AppId, scope.SessionId, grant.Generation, operationId, login, revision, expiresAt
        });
    }

    internal static string? Reference(TailscaleReadGrant grant, TailscaleNodeSample sample)
    {
        var scope = grant.Scope;
        if (!grant.Manage || scope.Policy != ObservationPolicy.Tailscale || scope.SessionId is not { } sid ||
            sid == Guid.Empty || grant.Generation == Guid.Empty || scope.SubjectId == Guid.Empty ||
            scope.WorkspaceId == Guid.Empty || scope.DeviceId == Guid.Empty || string.IsNullOrWhiteSpace(scope.HostId) ||
            sample.Instance == null || sample.PendingChallenge ||
            sample.State is not (TailscaleNodeState.NeedsLogin or TailscaleNodeState.Connected or TailscaleNodeState.Offline))
            return null;
        var status = sample.Status!;
        return Digest(new
        {
            scope.HostId, scope.SubjectId, scope.DeviceId, scope.WorkspaceId, scope.AppId, sid, grant.Generation,
            sample.Instance, status.Version, Node = status.Self?.Id, status.TailnetName, status.MagicDnsSuffix,
            Account = status.Account?.LoginName
        });
    }

    internal async Task<string> ChallengeScopeAsync(TailscaleReadGrant grant, CancellationToken ct)
    {
        await CheckAsync(grant, ct);
        var sample = await reader.ReadAsync(ct);
        await CheckAsync(grant, ct);
        // A pending AuthURL forbids starting another login. Only the original review can claim it.
        if (sample is not { State: TailscaleNodeState.NeedsLogin, PendingChallenge: true,
                Service: TailscaleServiceState.Running } ||
            Reference(grant, sample with { PendingChallenge = false }) is not { } reference)
            throw new TailscaleControlException(409, "tailscale.login.challenge_unavailable");
        return reference;
    }

    private async Task CheckAsync(TailscaleReadGrant grant, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (grant.Scope.Policy != ObservationPolicy.Tailscale || !await current(grant, ct))
            throw new UnauthorizedAccessException();
        ct.ThrowIfCancellationRequested();
    }

    private static readonly string[] Actions = ["login", "connect", "disconnect", "preferences", "logout"];
    private static ActionDecision Decision(string action, string? reason) => reason == null
        ? new(action, ActionAvailability.RequiresConfirmation, "review_required")
        : new(action, ActionAvailability.Denied, reason);

    internal async Task<TailscaleControlView> ReadAsync(TailscaleReadGrant grant, CancellationToken ct) =>
        (await EvaluateAsync(grant, ct)).View;

    internal async Task<TailscaleScopedPlan> PrepareAsync(TailscaleReadGrant grant, TailscaleScopedPrepare request,
        CancellationToken ct) => (await BindAsync(grant, request, null, ct)).Plan;

    internal async Task<string> RevalidateAsync(TailscaleReadGrant grant, TailscaleScopedPlan plan, CancellationToken ct)
    {
        plan.OnDeserialized();
        if (plan.ExpiresAt <= clock.GetUtcNow()) throw new TailscaleControlException(409, "tailscale.plan_expired");
        var verified = await BindAsync(grant, plan.Request, plan.ExpiresAt, ct);
        if (verified.Plan != plan) throw new TailscaleControlException(409, "tailscale.revision_conflict");
        return verified.Native;
    }

    private async Task<(TailscaleScopedPlan Plan, string Native)> BindAsync(TailscaleReadGrant grant,
        TailscaleScopedPrepare request, DateTimeOffset? originalExpiry, CancellationToken ct)
    {
        if (!grant.Manage) throw new UnauthorizedAccessException();
        if (request.OperationId == Guid.Empty || !Actions.Contains(request.Action) ||
            (request.Action == "preferences") != (request.Preferences != null))
            throw new TailscaleControlException(400, "tailscale.invalid_request");
        if (string.IsNullOrWhiteSpace(request.ScopeRef) || string.IsNullOrWhiteSpace(request.ExpectedRevision))
            throw new TailscaleControlException(428, "tailscale.revision_required");
        var (view, native, validUntil, peer) = await EvaluateAsync(grant, ct, request.Preferences);
        if (native == null || request.ScopeRef != view.ScopeRef || request.ExpectedRevision != view.Revision ||
            !view.Actions.Any(a => a.Action == request.Action && a.Availability == ActionAvailability.RequiresConfirmation))
            throw new TailscaleControlException(409, "tailscale.revision_conflict");
        var expires = originalExpiry ?? clock.GetUtcNow().AddMinutes(2);
        if (expires > validUntil) expires = validUntil;
        if (expires <= clock.GetUtcNow()) throw new TailscaleControlException(409, "tailscale.plan_expired");
        var previous = request.Action == "preferences" ? view.Preferences : null;
        var ticket = Digest(new { request, view.State, previous, expires, peer });
        return (new(request, view.State, previous, expires, ticket), native);
    }

    private sealed record Evaluation(TailscaleControlView View, string? Native = null,
        DateTimeOffset ValidUntil = default, string? Peer = null);

    private async Task<Evaluation> EvaluateAsync(TailscaleReadGrant grant, CancellationToken ct,
        TailscalePreferences? desired = null)
    {
        await CheckAsync(grant, ct);
        var first = await reader.ReadAsync(ct);
        await CheckAsync(grant, ct);
        first.OnDeserialized();
        Evaluation Block(string reason) =>
            new(new(null, null, first.State, null, null, Actions.Select(a => Decision(a, reason)).ToArray()));
        if (!grant.Manage) return Block("management_required");
        var reference = Reference(grant, first);
        if (reference == null) return Block(first.PendingChallenge ? "login_pending" : "identity_unavailable");
        var login = first.State == TailscaleNodeState.NeedsLogin;
        string native;
        TailscaleControlSnapshot? control = null;
        try
        {
            if (login)
            {
                var state = await reader.ReadLoginAsync(ct);
                if (!state.CanStart || state.BackendState != "NeedsLogin" || !Valid(state.PreferencesRevision))
                    return await DeniedAsync("login_unavailable");
                native = state.Revision;
            }
            else
            {
                control = await reader.ReadControlAsync(ct);
                if (!control.Authenticated || !control.CanControl || control.ProblemCode != null ||
                    control.Connected != (first.Status!.BackendState == "Running"))
                    return await DeniedAsync("control_unavailable");
                native = control.Revision;
            }
        }
        catch (TailscaleControlException) { return await DeniedAsync("control_unavailable"); }
        await CheckAsync(grant, ct);
        if (!Valid(native)) return Block("invalid_revision");

        var proof = await inspect(grant, first.Instance!, ct);
        await CheckAsync(grant, ct);
        var last = await reader.ReadAsync(ct);
        await CheckAsync(grant, ct);
        last.OnDeserialized();
        if (Reference(grant, last) != reference || first.State != last.State ||
            first.Status!.BackendState != last.Status?.BackendState) return Block("observation_changed");
        if (proof == null || proof.Instance != first.Instance || proof.ValidUntil <= clock.GetUtcNow() ||
            string.IsNullOrWhiteSpace(proof.ManagementPath) || string.IsNullOrWhiteSpace(proof.IndependentConsole) ||
            proof.ManagementPath == proof.IndependentConsole || string.IsNullOrWhiteSpace(proof.RecoveryRevision))
            return Block("recovery_unverified");

        string? Reason(string action) => action switch
        {
            "login" => login ? null : "already_signed_in",
            _ when login => "login_required",
            "connect" when control!.Connected => "already_connected",
            "disconnect" when !control!.Connected => "already_disconnected",
            "preferences" when control!.Preferences == null => "preferences_unavailable",
            "preferences" when !first.PeersComplete || !last.PeersComplete => "peers_incomplete",
            _ => null
        };
        var revision = Digest(new { reference, native, proof.ManagementPath, proof.IndependentConsole, proof.RecoveryRevision });
        var view = new TailscaleControlView(reference, revision, first.State, control?.Platform, control?.Preferences,
            Actions.Select(action => Decision(action, Reason(action))).ToArray());
        view.OnDeserialized();
        string? peer = null;
        if (desired != null && !login)
        {
            if (desired.Unattended && control!.Platform != "windows")
                throw new TailscaleControlException(400, "tailscale.invalid_request");
            if (desired.ExitNode is { } target && target != "auto:any")
            {
                if (!System.Net.IPAddress.TryParse(target, out var address) || address.ToString() != target ||
                    target.Contains('%')) throw new TailscaleControlException(400, "tailscale.invalid_request");
                string? Candidate(TailscaleNodeSample sample)
                {
                    var candidates = sample.Status?.Peers?.Where(p => p.Addresses?.Contains(target) == true).ToArray();
                    return candidates is [{ ExitNodeOption: true, Expired: false } candidate] ? candidate.Id : null;
                }
                peer = Candidate(first);
                if (peer == null || Candidate(last) != peer) return Block("exit_node_unavailable");
            }
        }
        return new(view, native, proof.ValidUntil, peer);

        static bool Valid(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);
        async Task<Evaluation> DeniedAsync(string reason)
        {
            await CheckAsync(grant, ct);
            return Block(reason);
        }
    }
}

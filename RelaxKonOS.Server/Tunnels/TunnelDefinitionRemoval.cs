using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.Tunnels;

public sealed partial class FrpTunnelProvider
{
    // Share the exact Apply/Stop gate. Checking a previously projected DTO would
    // miss a new child, and a saved-but-unapplied draft may still have a live predecessor.
    internal async Task<IDisposable?> HoldStoppedAsync(Guid profile, TunnelRuntimeMode mode, CancellationToken ct)
    {
        var gate = _profileLocks.GetOrAdd(profile, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        var release = true;
        try
        {
            if (_processes.ContainsKey(profile) || !Enum.IsDefined(mode)) return null;
            // Editing the draft mode does not stop a previously applied managed instance.
            if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
            {
                var status = await windowsRuntime.ExecuteAsync(new ManagedRuntimeRequest(
                    ManagedRuntime.Frpc, ManagedRuntimeAction.Status, ProfileId: profile), ct);
                if (!status.Success || status.ComponentProcess is not { Running: false }) return null;
            }
            release = false;
            return new RemovalLease(gate);
        }
        finally { if (release) gate.Release(); }
    }

    private sealed class RemovalLease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}

internal sealed partial class FrpcAccessStore
{
    private sealed record DraftRemoval(Guid OperationId, ReviewTunnelRemovalRequest Target,
        DateTimeOffset ExpiresAt, string Digest);
    private static readonly IDataProtector RemovalProof = new EphemeralDataProtectionProvider()
        .CreateProtector("RelaxKonOS.Tunnels.DefinitionRemoval.v1");
    private static readonly RecordRemovalDriver.Selection RemoveDefinition = new(
        TunnelRemovalReview.Definition, "relaxkonos.tunnels", "Remove one stopped, unbound draft. Preserve profiles, secrets and native files.");

    private static readonly RecordRemovalDriver.Selection RemoveProfile = new(
        TunnelRemovalReview.Profile, "relaxkonos.tunnels", "Remove the empty profile and its encrypted token. Preserve native files.");

    private static IDataProtector Protector(ObservationScope scope) =>
        RemovalProof.CreateProtector(Principal(scope)).CreateProtector(scope.SessionId!.Value.ToString("N"));

    private async Task<TunnelRuntimeMode?> OwnedModeAsync(ObservationScope scope, ReviewTunnelRemovalRequest target, CancellationToken ct)
    {
        if (target.RecordId == Guid.Empty || target.ProfileId == Guid.Empty || target.Revision < 1) return null;
        if (target.DataId is not (TunnelRemovalReview.Profile or TunnelRemovalReview.Definition)) return null;
        var profileOnly = target.DataId == TunnelRemovalReview.Profile;
        if (profileOnly && target.ProfileId != target.RecordId) return null;
        var user = scope.SubjectId.ToString("D");
        return await db.TunnelServerProfiles.AsNoTracking()
            .Where(p => p.Id == target.ProfileId && p.UserId == user &&
                (profileOnly ? p.Revision == target.Revision : db.TunnelDefinitions.Any(d =>
                d.Id == target.RecordId && d.ServerProfileId == p.Id && d.UserId == user && d.Revision == target.Revision)))
            .Select(p => (TunnelRuntimeMode?)p.RuntimeMode).SingleOrDefaultAsync(ct);
    }

    private async Task<string?> InspectDraftAsync(ObservationScope scope, ReviewTunnelRemovalRequest target,
        TunnelRuntimeMode mode, CancellationToken ct)
    {
        var user = scope.SubjectId.ToString("D");
        var profile = await db.TunnelServerProfiles.AsNoTracking().SingleOrDefaultAsync(p =>
            p.Id == target.ProfileId && p.UserId == user && p.RuntimeMode == mode, ct);
        if (profile == null) return null;
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        if (await db.Database.SqlQuery<int>($"""
            SELECT EXISTS(SELECT 1 FROM frpc_bindings WHERE ProfileId={target.ProfileId})
                OR EXISTS(SELECT 1 FROM frpc_publications WHERE ProfileId={target.ProfileId}
                    AND State NOT IN ('Verified','Rejected','Restored')
                    AND NOT (State='Ready' AND Expires<={now})) AS Value
            """).SingleAsync(ct) != 0) return null;
        if (target.DataId == TunnelRemovalReview.Profile)
        {
            if (profile.Revision != target.Revision || profile.Id != target.RecordId ||
                await db.TunnelDefinitions.AnyAsync(d => d.ServerProfileId == profile.Id, ct)) return null;
            var secrets = await db.TunnelSecrets.AsNoTracking().Where(s => s.ServerProfileId == profile.Id).Take(2).ToListAsync(ct);
            if (secrets.Count > 1 || secrets.Any(s => s.Purpose != "token" || string.IsNullOrWhiteSpace(s.ProtectedValue))) return null;
            return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { profile, secrets })));
        }
        var row = await db.TunnelDefinitions.AsNoTracking().SingleOrDefaultAsync(d => d.Id == target.RecordId &&
            d.ServerProfileId == target.ProfileId && d.UserId == user && d.Revision == target.Revision, ct);
        return row == null ? null : Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { row, profile })));
    }

    internal async Task<TunnelRemovalReview?> ReviewRemovalAsync(ObservationScope scope, ReviewTunnelRemovalRequest target,
        Func<Guid, TunnelRuntimeMode, CancellationToken, Task<IDisposable?>> holdStopped, Func<Task<bool>> authorized,
        CancellationToken ct)
    {
        var protector = Protector(scope);
        if (!await authorized() || await OwnedModeAsync(scope, target, ct) is not { } mode) return null;
        using var lease = await holdStopped(target.ProfileId, mode, ct);
        if (lease == null) return null;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var digest = await InspectDraftAsync(scope, target, mode, ct);
        if (digest == null || !await authorized()) return null;
        var review = new DraftRemoval(Guid.NewGuid(), target, clock.GetUtcNow().AddMinutes(2), digest);
        return new(review.OperationId, target.DataId, target.RecordId, target.ProfileId,
            target.Revision, review.ExpiresAt, protector.Protect(JsonSerializer.Serialize(review)));
    }

    internal async Task<TunnelRemovalReceipt?> ApplyRemovalAsync(ObservationScope scope, ApplyTunnelRemovalRequest request,
        Func<Guid, TunnelRuntimeMode, CancellationToken, Task<IDisposable?>> holdStopped, Func<Task<bool>> authorized,
        CancellationToken ct)
    {
        if (request is not { Review: { DataId: TunnelRemovalReview.Definition or TunnelRemovalReview.Profile,
                Proof.Length: > 0 and <= 2048 } review } || request.ConfirmedDataId != review.DataId || !await authorized()) return null;
        DraftRemoval? approval;
        try { approval = JsonSerializer.Deserialize<DraftRemoval>(Protector(scope).Unprotect(review.Proof)); }
        catch (Exception e) when (e is CryptographicException or FormatException or JsonException) { return null; }
        var target = new ReviewTunnelRemovalRequest(review.RecordId, review.ProfileId, review.Revision, review.DataId);
        bool Current() => !ct.IsCancellationRequested && clock.GetUtcNow() < review.ExpiresAt;
        if (approval == null || approval.OperationId != review.OperationId || approval.Target != target ||
            approval.ExpiresAt != review.ExpiresAt || !Current() ||
            await OwnedModeAsync(scope, target, ct) is not { } mode) return null;

        using var lease = await holdStopped(target.ProfileId, mode, ct);
        if (lease == null) return null;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var digest = await InspectDraftAsync(scope, target, mode, ct);
        if (digest == null || !await authorized()) return null;
        var user = scope.SubjectId.ToString("D");
        var profileOnly = target.DataId == TunnelRemovalReview.Profile;
        int Delete()
        {
            if (!profileOnly)
                return db.TunnelDefinitions.Where(d => d.UserId == user && d.Id == target.RecordId &&
                    d.ServerProfileId == target.ProfileId && d.Revision == target.Revision).ExecuteDelete();
            var secrets = db.TunnelSecrets.Where(s => s.ServerProfileId == target.ProfileId && s.Purpose == "token");
            var count = secrets.Count();
            if (secrets.ExecuteDelete() != count || secrets.Any()) return 0;
            return db.TunnelServerProfiles.Where(p => p.Id == target.ProfileId && p.UserId == user &&
                p.Revision == target.Revision && !db.TunnelDefinitions.Any(d => d.ServerProfileId == p.Id)).ExecuteDelete();
        }
        if (!RecordRemovalDriver.Execute($"uplan-{review.OperationId:N}", review.ExpiresAt, approval.Digest, digest,
                1, Delete, Current, ct, profileOnly ? RemoveProfile : RemoveDefinition)) return null;
        await AuditAsync(scope, profileOnly ? "profile.delete" : "tunnel.delete", target.RecordId, ct);
        FormattableString insert = profileOnly
            ? (FormattableString)$"""
                INSERT INTO tunnel_profile_removal_receipts(OperationId,SubjectId,WorkspaceId,ProfileId,Revision)
                VALUES ({review.OperationId},{scope.SubjectId},{scope.WorkspaceId},{target.RecordId},{target.Revision})
                """
            : (FormattableString)$"""
                INSERT INTO tunnel_removal_receipts(OperationId,SubjectId,WorkspaceId,DefinitionId,Revision)
                VALUES ({review.OperationId},{scope.SubjectId},{scope.WorkspaceId},{target.RecordId},{target.Revision})
                """;
        if (await db.Database.ExecuteSqlInterpolatedAsync(insert, ct) != 1) return null;
        var receipt = await RemovalReceiptAsync(scope, review.OperationId, ct);
        if (receipt != new TunnelRemovalReceipt(review.OperationId, target.DataId, target.RecordId,
                target.Revision) || !await authorized() || !Current()) return null;
        await tx.CommitAsync(ct);
        return receipt;
    }

    internal async Task<TunnelRemovalReceipt?> RemovalReceiptAsync(ObservationScope scope, Guid operationId, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<RemovalRow>($"""
            SELECT DefinitionId AS RecordId,Revision,{TunnelRemovalReview.Definition} AS DataId
            FROM tunnel_removal_receipts WHERE OperationId={operationId}
                AND SubjectId={scope.SubjectId} AND WorkspaceId={scope.WorkspaceId}
            UNION ALL
            SELECT ProfileId AS RecordId,Revision,{TunnelRemovalReview.Profile} AS DataId
            FROM tunnel_profile_removal_receipts WHERE OperationId={operationId}
                AND SubjectId={scope.SubjectId} AND WorkspaceId={scope.WorkspaceId}
            """).SingleOrDefaultAsync(ct);
        return row == null ? null : new(operationId, row.DataId, row.RecordId, row.Revision);
    }

    private sealed record RemovalRow(Guid RecordId, long Revision, string DataId);
}

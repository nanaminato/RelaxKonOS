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
        TunnelRemovalReview.Target, "relaxkonos.tunnels", "Remove one stopped, unbound draft. Preserve profiles, secrets and native files.");

    private static IDataProtector Protector(ObservationScope scope) =>
        RemovalProof.CreateProtector(Principal(scope)).CreateProtector(scope.SessionId!.Value.ToString("N"));

    private async Task<TunnelRuntimeMode?> OwnedModeAsync(ObservationScope scope, ReviewTunnelRemovalRequest target, CancellationToken ct)
    {
        if (target.DefinitionId == Guid.Empty || target.ProfileId == Guid.Empty || target.Revision < 1) return null;
        var user = scope.SubjectId.ToString("D");
        return await db.TunnelServerProfiles.AsNoTracking()
            .Where(p => p.Id == target.ProfileId && p.UserId == user && db.TunnelDefinitions.Any(d =>
                d.Id == target.DefinitionId && d.ServerProfileId == p.Id && d.UserId == user && d.Revision == target.Revision))
            .Select(p => (TunnelRuntimeMode?)p.RuntimeMode).SingleOrDefaultAsync(ct);
    }

    private async Task<string?> InspectDraftAsync(ObservationScope scope, ReviewTunnelRemovalRequest target,
        TunnelRuntimeMode mode, CancellationToken ct)
    {
        var user = scope.SubjectId.ToString("D");
        var row = await db.TunnelDefinitions.AsNoTracking().SingleOrDefaultAsync(d => d.Id == target.DefinitionId &&
            d.ServerProfileId == target.ProfileId && d.UserId == user && d.Revision == target.Revision, ct);
        var profile = await db.TunnelServerProfiles.AsNoTracking().SingleOrDefaultAsync(p =>
            p.Id == target.ProfileId && p.UserId == user && p.RuntimeMode == mode, ct);
        if (row == null || profile == null) return null;
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        if (await db.Database.SqlQuery<int>($"""
            SELECT EXISTS(SELECT 1 FROM frpc_bindings WHERE ProfileId={target.ProfileId})
                OR EXISTS(SELECT 1 FROM frpc_publications WHERE ProfileId={target.ProfileId}
                    AND State NOT IN ('Verified','Rejected','Restored')
                    AND NOT (State='Ready' AND Expires<={now})) AS Value
            """).SingleAsync(ct) != 0) return null;
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { row, profile })));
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
        return new(review.OperationId, TunnelRemovalReview.Target, target.DefinitionId, target.ProfileId,
            target.Revision, review.ExpiresAt, protector.Protect(JsonSerializer.Serialize(review)));
    }

    internal async Task<TunnelRemovalReceipt?> ApplyRemovalAsync(ObservationScope scope, ApplyTunnelRemovalRequest request,
        Func<Guid, TunnelRuntimeMode, CancellationToken, Task<IDisposable?>> holdStopped, Func<Task<bool>> authorized,
        CancellationToken ct)
    {
        if (request is not { ConfirmedDataId: TunnelRemovalReview.Target, Review: { DataId: TunnelRemovalReview.Target,
                Proof.Length: > 0 and <= 2048 } review } || !await authorized()) return null;
        DraftRemoval? approval;
        try { approval = JsonSerializer.Deserialize<DraftRemoval>(Protector(scope).Unprotect(review.Proof)); }
        catch (Exception e) when (e is CryptographicException or FormatException or JsonException) { return null; }
        var target = new ReviewTunnelRemovalRequest(review.DefinitionId, review.ProfileId, review.Revision);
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
        int Delete() => db.TunnelDefinitions.Where(d => d.UserId == user && d.Id == target.DefinitionId &&
            d.ServerProfileId == target.ProfileId && d.Revision == target.Revision).ExecuteDelete();
        if (!RecordRemovalDriver.Execute($"uplan-{review.OperationId:N}", review.ExpiresAt, approval.Digest, digest,
                1, Delete, Current, ct, RemoveDefinition)) return null;
        await AuditAsync(scope, "tunnel.delete", target.DefinitionId, ct);
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tunnel_removal_receipts(OperationId,SubjectId,WorkspaceId,DefinitionId,Revision)
            VALUES ({review.OperationId},{scope.SubjectId},{scope.WorkspaceId},{target.DefinitionId},{target.Revision})
            """, ct) != 1) return null;
        var receipt = await RemovalReceiptAsync(scope, review.OperationId, ct);
        if (receipt != new TunnelRemovalReceipt(review.OperationId, TunnelRemovalReview.Target, target.DefinitionId,
                target.Revision) || !await authorized() || !Current()) return null;
        await tx.CommitAsync(ct);
        return receipt;
    }

    internal async Task<TunnelRemovalReceipt?> RemovalReceiptAsync(ObservationScope scope, Guid operationId, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<RemovalRow>($"""
            SELECT DefinitionId,Revision FROM tunnel_removal_receipts WHERE OperationId={operationId}
                AND SubjectId={scope.SubjectId} AND WorkspaceId={scope.WorkspaceId}
            """).SingleOrDefaultAsync(ct);
        return row == null ? null : new(operationId, TunnelRemovalReview.Target, row.DefinitionId, row.Revision);
    }

    private sealed record RemovalRow(Guid DefinitionId, long Revision);
}

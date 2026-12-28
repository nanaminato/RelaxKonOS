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
    internal sealed record DraftRemoval(Guid OperationId, ReviewTunnelRemovalRequest Target,
        Guid SubjectId, Guid WorkspaceId, TunnelRuntimeMode Mode,
        DateTimeOffset ExpiresAt, string Digest);
    private static readonly IDataProtector RemovalProof = new EphemeralDataProtectionProvider()
        .CreateProtector("RelaxKonOS.Tunnels.DefinitionRemoval.v1");
    private static readonly RecordRemovalDriver.Selection RemoveDefinition = new(
        TunnelRemovalReview.Definition, "relaxkonos.tunnels", "Remove one stopped, unbound draft. Preserve profiles, secrets and native files.");

    private static readonly RecordRemovalDriver.Selection RemoveProfile = new(
        TunnelRemovalReview.Profile, "relaxkonos.tunnels", "Remove the empty profile and its encrypted token. Preserve native files.");

    private static IDataProtector Protector(ObservationScope scope, bool uninstall) =>
        RemovalProof.CreateProtector(Principal(scope)).CreateProtector(scope.SessionId!.Value.ToString("N"))
            .CreateProtector(uninstall ? "uninstall" : "immediate");

    private async Task<TunnelRuntimeMode?> OwnedModeAsync(Guid subject, ReviewTunnelRemovalRequest target, CancellationToken ct)
    {
        if (target.RecordId == Guid.Empty || target.ProfileId == Guid.Empty || target.Revision < 1) return null;
        if (target.DataId is not (TunnelRemovalReview.Profile or TunnelRemovalReview.Definition)) return null;
        var profileOnly = target.DataId == TunnelRemovalReview.Profile;
        if (profileOnly && target.ProfileId != target.RecordId) return null;
        var user = subject.ToString("D");
        return await db.TunnelServerProfiles.AsNoTracking()
            .Where(p => p.Id == target.ProfileId && p.UserId == user &&
                (profileOnly ? p.Revision == target.Revision : db.TunnelDefinitions.Any(d =>
                d.Id == target.RecordId && d.ServerProfileId == p.Id && d.UserId == user && d.Revision == target.Revision)))
            .Select(p => (TunnelRuntimeMode?)p.RuntimeMode).SingleOrDefaultAsync(ct);
    }

    private async Task<string?> InspectDraftAsync(Guid subject, ReviewTunnelRemovalRequest target,
        TunnelRuntimeMode mode, CancellationToken ct)
    {
        var user = subject.ToString("D");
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

    // Both delete operations can touch the audit and receipt tables. The
    // only expected indirect write is unlinking an already unbound profile.
    private async Task<bool> RemovalSchemaAsync(CancellationToken ct)
    {
        const string tables = """
            ('tunnel_definitions','tunnel_server_profiles','tunnel_secrets','tunnel_audit_entries',
             'tunnel_removal_receipts','tunnel_profile_removal_receipts','frpc_bindings','frpc_publications')
            """;
        const string inventory = """
            SELECT count(*) AS Value FROM pragma_table_list WHERE schema='main' AND type='table' AND name IN
            """ + tables;
        if (await db.Database.SqlQueryRaw<long>(inventory).SingleAsync(ct) != 8) return false;
        const string triggers = """
            SELECT sql AS Value FROM main.sqlite_schema WHERE type='trigger' AND tbl_name COLLATE NOCASE IN
            """ + tables;
        var definitions = await db.Database.SqlQueryRaw<string>(triggers).ToListAsync(ct);
        if (definitions is not [var trigger] || trigger?.ReplaceLineEndings("\n") != ProfileLinkTrigger.ReplaceLineEndings("\n"))
            return false;

        const string references = """
            SELECT 1 AS Value FROM pragma_table_list t JOIN pragma_foreign_key_list(t.name) f
            WHERE t.schema='main' AND t.type='table' AND f."table" COLLATE NOCASE IN
            """ + tables + """
            AND NOT (t.name='frpc_bindings' AND f."table"='tunnel_server_profiles'
                     AND f."from"='ProfileId' AND f."to" IS 'Id' AND f.on_delete='CASCADE')
            """;
        return !await db.Database.SqlQueryRaw<int>(references).AnyAsync(ct);
    }

    internal async Task<TunnelRemovalReview?> ReviewRemovalAsync(ObservationScope scope, ReviewTunnelRemovalRequest target,
        Func<Guid, TunnelRuntimeMode, CancellationToken, Task<IDisposable?>> holdStopped, Func<Task<bool>> authorized,
        CancellationToken ct, bool uninstall = false)
    {
        var protector = Protector(scope, uninstall);
        if (!await authorized() || await OwnedModeAsync(scope.SubjectId, target, ct) is not { } mode) return null;
        using var lease = await holdStopped(target.ProfileId, mode, ct);
        if (lease == null) return null;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await RemovalSchemaAsync(ct)) return null;
        var digest = await InspectDraftAsync(scope.SubjectId, target, mode, ct);
        if (digest == null || !await authorized()) return null;
        var review = new DraftRemoval(Guid.NewGuid(), target, scope.SubjectId, scope.WorkspaceId, mode,
            clock.GetUtcNow().AddMinutes(2), digest);
        return new(review.OperationId, target.DataId, target.RecordId, target.ProfileId,
            target.Revision, review.ExpiresAt, protector.Protect(JsonSerializer.Serialize(review)));
    }

    internal DraftRemoval? ReadRemovalReview(ObservationScope scope, ApplyTunnelRemovalRequest request, bool uninstall = false)
    {
        if (request is not { Review: { DataId: TunnelRemovalReview.Definition or TunnelRemovalReview.Profile,
                Proof.Length: > 0 and <= 2048 } review } || request.ConfirmedDataId != review.DataId) return null;
        DraftRemoval? approval;
        try { approval = JsonSerializer.Deserialize<DraftRemoval>(Protector(scope, uninstall).Unprotect(review.Proof)); }
        catch (Exception e) when (e is CryptographicException or FormatException or JsonException) { return null; }
        var target = new ReviewTunnelRemovalRequest(review.RecordId, review.ProfileId, review.Revision, review.DataId);
        if (approval == null || approval.OperationId != review.OperationId || approval.Target != target ||
            approval.SubjectId != scope.SubjectId || approval.WorkspaceId != scope.WorkspaceId ||
            approval.ExpiresAt != review.ExpiresAt || clock.GetUtcNow() >= review.ExpiresAt ||
            !Enum.IsDefined(approval.Mode)) return null;
        return approval;
    }

    internal async Task<TunnelRemovalReceipt?> ApplyRemovalAsync(ObservationScope scope, ApplyTunnelRemovalRequest request,
        Func<Guid, TunnelRuntimeMode, CancellationToken, Task<IDisposable?>> holdStopped, Func<Task<bool>> authorized,
        CancellationToken ct)
    {
        if (!await authorized() || ReadRemovalReview(scope, request) is not { } approval ||
            await OwnedModeAsync(scope.SubjectId, approval.Target, ct) != approval.Mode) return null;
        var target = approval.Target;
        using var lease = await holdStopped(target.ProfileId, approval.Mode, ct);
        if (lease == null) return null;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var receipt = await RemoveReviewedRowAsync(approval, authorized, ct);
        if (receipt == null) return null;
        await tx.CommitAsync(ct);
        return receipt;
    }

    internal async Task<bool> MatchesAsync(DraftRemoval approval, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction == null || approval.SubjectId == Guid.Empty ||
            approval.WorkspaceId == Guid.Empty || approval.OperationId == Guid.Empty ||
            !Enum.IsDefined(approval.Mode) || clock.GetUtcNow() >= approval.ExpiresAt ||
            approval.Digest is not { Length: 64 } || !await RemovalSchemaAsync(ct) ||
            await OwnedModeAsync(approval.SubjectId, approval.Target, ct) != approval.Mode) return false;
        var digest = await InspectDraftAsync(approval.SubjectId, approval.Target, approval.Mode, ct);
        return digest == approval.Digest && await RemovalReceiptAsync(approval.SubjectId, approval.WorkspaceId,
            approval.OperationId, ct) == null;
    }

    // Requires the stopped-instance lease or the platform freeze after sealed handoff.
    // A receipt is provisional until the surrounding transaction commits.
    internal async Task<TunnelRemovalReceipt?> RemoveReviewedRowAsync(DraftRemoval approval,
        Func<Task<bool>> authorized, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction == null) throw new InvalidOperationException("Missing removal transaction.");
        bool Current() => !ct.IsCancellationRequested && clock.GetUtcNow() < approval.ExpiresAt;
        var target = approval.Target;
        if (!Current() || approval.SubjectId == Guid.Empty || approval.WorkspaceId == Guid.Empty ||
            approval.OperationId == Guid.Empty || !Enum.IsDefined(approval.Mode) ||
            !await RemovalSchemaAsync(ct) || await OwnedModeAsync(approval.SubjectId, target, ct) != approval.Mode) return null;
        var digest = await InspectDraftAsync(approval.SubjectId, target, approval.Mode, ct);
        if (digest == null || !await authorized()) return null;
        var user = approval.SubjectId.ToString("D");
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
        if (!RecordRemovalDriver.Execute($"uplan-{approval.OperationId:N}", approval.ExpiresAt, approval.Digest, digest,
                1, Delete, Current, ct, profileOnly ? RemoveProfile : RemoveDefinition)) return null;
        await AuditAsync(approval.SubjectId, profileOnly ? "profile.delete" : "tunnel.delete", target.RecordId, ct);
        FormattableString insert = profileOnly
            ? (FormattableString)$"""
                INSERT INTO tunnel_profile_removal_receipts(OperationId,SubjectId,WorkspaceId,ProfileId,Revision)
                VALUES ({approval.OperationId},{approval.SubjectId},{approval.WorkspaceId},{target.RecordId},{target.Revision})
                """
            : (FormattableString)$"""
                INSERT INTO tunnel_removal_receipts(OperationId,SubjectId,WorkspaceId,DefinitionId,Revision)
                VALUES ({approval.OperationId},{approval.SubjectId},{approval.WorkspaceId},{target.RecordId},{target.Revision})
                """;
        if (await db.Database.ExecuteSqlInterpolatedAsync(insert, ct) != 1) return null;
        var receipt = await RemovalReceiptAsync(approval.SubjectId, approval.WorkspaceId, approval.OperationId, ct);
        if (receipt != new TunnelRemovalReceipt(approval.OperationId, target.DataId, target.RecordId,
                target.Revision) || !await authorized() || !Current()) return null;
        return receipt;
    }

    internal Task<TunnelRemovalReceipt?> RemovalReceiptAsync(ObservationScope scope, Guid operationId, CancellationToken ct) =>
        RemovalReceiptAsync(scope.SubjectId, scope.WorkspaceId, operationId, ct);

    private async Task<TunnelRemovalReceipt?> RemovalReceiptAsync(Guid subject, Guid workspace, Guid operationId, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<RemovalRow>($"""
            SELECT DefinitionId AS RecordId,Revision,{TunnelRemovalReview.Definition} AS DataId
            FROM tunnel_removal_receipts WHERE OperationId={operationId}
                AND SubjectId={subject} AND WorkspaceId={workspace}
            UNION ALL
            SELECT ProfileId AS RecordId,Revision,{TunnelRemovalReview.Profile} AS DataId
            FROM tunnel_profile_removal_receipts WHERE OperationId={operationId}
                AND SubjectId={subject} AND WorkspaceId={workspace}
            """).SingleOrDefaultAsync(ct);
        return row == null ? null : new(operationId, row.DataId, row.RecordId, row.Revision);
    }

    private sealed record RemovalRow(Guid RecordId, long Revision, string DataId);
}

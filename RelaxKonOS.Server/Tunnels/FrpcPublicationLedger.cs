using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Tunnels;

// Pending is deliberately independent of draft and grant lifetimes. A replacement
// grant must not bypass an interrupted publication for the same native target.
internal enum FrpcPublicationState { Ready, Pending, Rejected, Verified, Restored }
internal sealed record FrpcPublicationEntry(Guid Generation, int Owner, string Service, Guid ProfileId, string State, string ReviewHash);

internal sealed partial class FrpcAccessStore
{
    private static string ReviewHash(FrpcPublishReview review) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(review)));

    private async Task ReserveAsync(ObservationScope scope, FrpcTargetRow row, FrpcBindingRow link,
        FrpcPublishReview review, CancellationToken ct)
    {
        var principal = Principal(scope);
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM frpc_publications WHERE Principal={principal} AND State='Ready' AND Expires<={now}
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO frpc_publications (Id,Principal,Generation,Owner,Service,ProfileId,ReviewHash,Expires,State)
            VALUES ({review.OperationId},{principal},{row.Generation},{row.Owner},{row.Service},{link.ProfileId},
                {ReviewHash(review)},{review.ExpiresAt.ToUnixTimeSeconds()},'Ready')
            """, ct);
    }

    internal async Task<FrpcPublicationEntry?> PublicationAsync(ObservationScope scope, FrpcPublishReview review,
        CancellationToken ct)
    {
        var principal = Principal(scope);
        var hash = ReviewHash(review);
        var entry = await db.Database.SqlQuery<FrpcPublicationEntry>($"""
            SELECT p.Generation,p.Owner,p.Service,p.ProfileId,p.State,p.ReviewHash
            FROM frpc_publications p JOIN frpc_grants g ON g.Generation=p.Generation AND g.Principal=p.Principal
                AND g.Owner=p.Owner AND g.Service=p.Service
            WHERE p.Id={review.OperationId} AND p.Principal={principal} AND p.ReviewHash={hash}
            """).SingleOrDefaultAsync(ct);
        if (entry == null) return null;
        var grant = await GrantAsync(scope, new((FrpcOwner)entry.Owner, entry.Service), ct);
        return grant?.Generation == entry.Generation && (grant.Rights & (int)FrpcAccess.Publish) != 0 ? entry : null;
    }

    internal async Task<FrpcPublicationEntry?> PublicationByIdAsync(ObservationScope scope, Guid operationId,
        CancellationToken ct)
    {
        if (operationId == Guid.Empty) return null;
        var principal = Principal(scope);
        var entry = await db.Database.SqlQuery<FrpcPublicationEntry>($"""
            SELECT Generation,Owner,Service,ProfileId,State,ReviewHash
            FROM frpc_publications
            WHERE Id={operationId} AND Principal={principal}
            """).SingleOrDefaultAsync(ct);
        if (entry == null) return null;
        var grant = await GrantAsync(scope, new((FrpcOwner)entry.Owner, entry.Service), ct);
        return grant?.Generation == entry.Generation && (grant.Rights & (int)FrpcAccess.Publish) != 0 ? entry : null;
    }

    internal async Task<bool> ClaimAsync(ObservationScope scope, FrpcPublishReview review, FrpcPublicationEntry entry,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await ClaimUnderTransactionAsync(scope, review, entry, ct)) return false;
        await tx.CommitAsync(ct);
        return true;
    }

    private async Task<bool> ClaimUnderTransactionAsync(ObservationScope scope, FrpcPublishReview review,
        FrpcPublicationEntry entry, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction == null) throw new InvalidOperationException();
        var target = new FrpcTarget((FrpcOwner)entry.Owner, entry.Service);
        if (entry.State != "Ready" || await PublicationAsync(scope, review, ct) != entry ||
            await BindingAsync(scope, target, ct) is not { } link || link.Id != review.Intent.BindingId ||
            link.Generation != entry.Generation || link.ProfileId != entry.ProfileId) return false;
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE frpc_publications SET State='Pending' WHERE Id={review.OperationId} AND State='Ready' AND Expires>{now}
            AND NOT EXISTS (SELECT 1 FROM frpc_publications WHERE State='Pending'
                AND ((Owner={entry.Owner} AND Service={entry.Service}) OR ProfileId={entry.ProfileId}))
            """, ct);
        if (changed != 1) return false;
        await AuditAsync(scope, "frpc.claim", review.OperationId, ct);
        return true;
    }

    // Only the holder of the host lease calls this after native verification.
    // Revocation must not prevent recording the outcome of an already started switch.
    internal Task CompleteAsync(ObservationScope scope, FrpcPublishReview review, FrpcPublicationState state) =>
        CompleteAsync(scope, review.OperationId, ReviewHash(review), state);

    internal async Task CompleteAsync(ObservationScope scope, Guid operationId, string hash, FrpcPublicationState state)
    {
        if (state is not (FrpcPublicationState.Rejected or FrpcPublicationState.Verified or FrpcPublicationState.Restored))
            throw new InvalidOperationException();
        var principal = Principal(scope);
        await using var tx = await db.Database.BeginTransactionAsync();
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE frpc_publications SET State={state.ToString()} WHERE Id={operationId} AND State='Pending'
                AND Principal={principal} AND ReviewHash={hash}
            """);
        if (changed != 1) throw new InvalidOperationException();
        await AuditAsync(scope, "frpc.result." + state.ToString().ToLowerInvariant(), operationId, default);
        await tx.CommitAsync();
    }
}

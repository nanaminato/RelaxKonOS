using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.Proxy;

// Only the full row fingerprint crosses the transaction boundary. A profile
// name, subscription URL or source ciphertext must never enter an approval.
internal sealed record ProxyRemovalSelection(string PlanId, string DataId, Guid RecordId,
    string Revision, DateTimeOffset ExpiresAt);

public sealed partial class ProxyRecordRemoval
{
    internal Task<T?> WithIdleRemovalAsync<T>(Func<T?> issue, CancellationToken ct) where T : class =>
        operations.WithIdlePublicationAsync(issue, ct);

    // The caller owns publication exclusion, the audit, and commit. Failure
    // after the row and receipt are written must roll back both.
    internal static bool Matches(SqliteTransaction tx, ProxyRemovalSelection reviewed) =>
        BrowserApiRoutes.IsRemovalPlanId(reviewed.PlanId) && reviewed.ExpiresAt > DateTimeOffset.UtcNow &&
        reviewed.RecordId != Guid.Empty && reviewed.Revision is { Length: 64 } &&
        (reviewed.DataId == RecordRemovalDriver.Profile.Target
            ? InspectProfile(tx, reviewed.RecordId)?.Digest == reviewed.Revision
            : reviewed.DataId == RecordRemovalDriver.Subscription.Target &&
                Inspect(tx, reviewed.RecordId)?.Revision == reviewed.Revision);
}

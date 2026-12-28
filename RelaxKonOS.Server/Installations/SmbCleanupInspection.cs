using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Protocol.FileServices;

namespace RelaxKonOS.Server.Installations;

// Maintenance-only evidence. Never serialize paths, identities or receipts into the public preview.
internal sealed record ShareReference(string Identity, string Snapshot, string Path, string? PhysicalPath);
internal sealed record ShareReferences(bool Complete, string? PhysicalDataRoot, IReadOnlyList<ShareReference> Items);
internal sealed record ShareCreationReceipt(string Identity, string Snapshot, bool Trusted,
    bool Continuous, bool Drifted, bool RecoveryPending);
internal sealed record ShareOwnership(bool Complete, IReadOnlyList<ShareCreationReceipt> Receipts);

internal interface ISmbCleanupInspection
{
    // Complete includes hidden, administrative and dynamic sources and physical alias coverage.
    Task<ShareReferences> ObserveShareReferencesAsync(string dataRoot, CancellationToken ct);
    Task<ShareOwnership> ListOwnedForCleanupAsync(CancellationToken ct);
}

internal static class SmbCleanupInspection
{
    internal const string Unknown = "deployment.smb_references_unknown";
    internal const string Overlap = "deployment.shared_data_inside_data_root";
    private const string Conflict = FileServiceProblemCodes.ReconciliationRequired;

    internal static async Task<string?> CheckAsync(ISmbCleanupInspection? inspection, string dataRoot,
        CancellationToken ct, Func<ShareCreationReceipt, CancellationToken, Task<string?>>? simulate = null)
    {
        if (inspection is null) return Unknown;
        var initial = await ReadAsync();
        if (initial.Error != null) return initial.Error;
        if (initial.Items.Length > 0 && simulate is null) return Conflict;

        // Recheck even an empty plan. Revalidate the remaining set after each simulated removal.
        for (var index = 0; ; index++)
        {
            ct.ThrowIfCancellationRequested();
            var current = await ReadAsync();
            if (current.Error != null) return current.Error;
            if (!initial.Items.Skip(index).SequenceEqual(current.Items)) return Conflict;
            if (current.Items.Length == 0) return null;
            var error = await simulate!(current.Items[0], ct);
            if (error != null) return error;
        }

        async Task<(string? Error, ShareCreationReceipt[] Items)> ReadAsync()
        {
            ct.ThrowIfCancellationRequested();
            var references = await inspection.ObserveShareReferencesAsync(dataRoot, ct);
            var byIdentity = new Dictionary<string, ShareReference>(StringComparer.Ordinal);
            var unknown = !references.Complete || !Absolute(dataRoot) || !Absolute(references.PhysicalDataRoot);
            foreach (var item in references.Items)
            {
                if (Absolute(item.Path) && Absolute(dataRoot) &&
                    ManagedComponentCleanup.SharedPathOverlapsDataRoot(item.Path, dataRoot)) return (Overlap, []);
                if (Absolute(item.PhysicalPath) && Absolute(references.PhysicalDataRoot) &&
                    ManagedComponentCleanup.SharedPathOverlapsDataRoot(item.PhysicalPath!, references.PhysicalDataRoot!))
                    return (Overlap, []);
                if (!Absolute(item.Path) || !Absolute(item.PhysicalPath) || string.IsNullOrWhiteSpace(item.Identity)
                    || string.IsNullOrWhiteSpace(item.Snapshot) || !byIdentity.TryAdd(item.Identity, item))
                    unknown = true;
            }
            if (unknown) return (Unknown, []);

            var ownership = await inspection.ListOwnedForCleanupAsync(ct);
            if (!ownership.Complete) return (Conflict, []);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var receipt in ownership.Receipts)
            {
                if (!receipt.Trusted || !receipt.Continuous || receipt.Drifted || receipt.RecoveryPending ||
                    string.IsNullOrWhiteSpace(receipt.Identity) || !seen.Add(receipt.Identity) ||
                    !byIdentity.TryGetValue(receipt.Identity, out var current) || current.Snapshot != receipt.Snapshot)
                    return (Conflict, []);
            }
            return (null, ownership.Receipts.OrderBy(x => x.Identity, StringComparer.Ordinal).ToArray());
        }
    }

    private static bool Absolute(string? path) => !string.IsNullOrWhiteSpace(path) &&
        !path.Contains('\0') && Path.IsPathFullyQualified(path);
}

// Current maintenance can attest an empty owned set only. Never infer ownership
// from a matching path, share name, or even an old creation fingerprint.
internal abstract class EmptySmbCleanupInspection(string root) : ISmbCleanupInspection
{
    protected string DataRoot { get; } = root;
    protected abstract bool HasSnapshot { get; }
    public abstract Task<ShareReferences> ObserveShareReferencesAsync(string root, CancellationToken ct);
    private string? databaseIdentity;

    internal static bool LedgersEmpty(string root) => InspectLedger(root) is not null;

    private static string? InspectLedger(string root)
    {
        try
        {
            var path = Path.Combine(root, "server", "relaxkonos.db");
            var reader = new PinnedDirectoryReader([root]);
            var before = reader.IdentifySharedFile(path);
            return PurgeSafety.SmbOwnershipEmpty(path) && before == reader.IdentifySharedFile(path) ? before : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException
            or NotSupportedException or Microsoft.Data.Sqlite.SqliteException)
        {
            return null;
        }
    }

    public Task<ShareOwnership> ListOwnedForCleanupAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var current = InspectLedger(DataRoot);
        databaseIdentity ??= current;
        return Task.FromResult(new ShareOwnership(HasSnapshot && current != null && current == databaseIdentity, []));
    }
}

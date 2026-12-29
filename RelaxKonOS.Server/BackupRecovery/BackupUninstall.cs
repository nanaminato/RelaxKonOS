using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Protocol.BackupRecovery;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.BackupRecovery;

// The offline engine has no server configuration or key provider. Never take a path from a grant.
internal sealed record BackupUninstallSelection(string PlanId, Guid BackupId, string Revision, DateTimeOffset ExpiresAt,
    string RootDigest)
{
    internal const string Kind = "application-deployments.definition-backup";
    internal static string Digest(string root) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root)));

    // Resolve from the host inventory in the transaction checking the grant. Only the
    // selected path may be opened. Sibling stores and external paths are never candidates.
    internal string? ResolveRoot(string server, RelaxKonOsDbContext db)
    {
        var standard = Path.Combine(server, BackupRecoveryOptions.DefaultDirectoryName);
        if (Digest(standard) == RootDigest) return standard;
        var tx = (SqliteTransaction)db.Database.CurrentTransaction!.GetDbTransaction();
        var prefix = Path.GetFileName(server) + Path.DirectorySeparatorChar;
        foreach (var relative in PurgeSafety.ReadDeploymentRoots(tx))
        {
            if (!relative.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var path = Path.Combine(server, relative[prefix.Length..]);
            if (Digest(path) == RootDigest) return path;
        }
        return null;
    }

    internal string ObjectPath(string root) => Path.Combine(root, "objects", BackupId.ToString("N"), "definition.rkbr");
}

internal sealed partial class BackupRecoveryManifestStore
{
    private string RemovalRevision(BackupManifestEntry entry) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { _stamp, entry }, Json)));

    internal BackupUninstallSelection UninstallSelection(Guid id, BusinessRemovalScope scope,
        DefinitionBackupRemovalRequest request, BackupRecoveryObjectStore objects)
    {
        var approval = VerifyRemoval(id, scope, request, uninstall: true);
        lock (_gate)
        {
            if (Inspect(id, objects).Revision != approval.Revision) throw RemovalConflict();
            return new(approval.Review.PlanId, id, approval.Revision, approval.Review.ExpiresAt,
                BackupUninstallSelection.Digest(Path.GetDirectoryName(_path)!));
        }
    }

    internal static bool CheckUninstall(RelaxKonOsDbContext db, string server, BackupUninstallSelection selected,
        BusinessRemovalScope? commitFor = null, Func<bool>? authorize = null, Action? committed = null,
        Action<string>? bindPath = null)
    {
        try
        {
            var root = selected.ResolveRoot(server, db);
            if (root == null) return false;
            var pinned = new PinnedDirectoryReader([server]);
            var stamp = pinned.IdentifyDirectory(root);
            var store = new BackupRecoveryManifestStore(root);
            var entry = store.Get(selected.BackupId);
            if (entry?.Manifest.State != BackupRecoveryOperationState.Verified ||
                store.RemovalRevision(entry) != selected.Revision) return false;
            var obj = entry.EncryptedObjects.Single();
            var path = selected.ObjectPath(root);
            if (pinned.Digest(path, obj.PathStamp, Array.MaxLength) != obj.CiphertextSha256 ||
                pinned.IdentifyDirectory(root) != stamp || DateTimeOffset.UtcNow >= selected.ExpiresAt) return false;
            bindPath?.Invoke(path);
            if (commitFor is not { } owner) return true;
            if (authorize?.Invoke() != true) return false;

            // With Core stopped the ledger publication is the commitment boundary. A crash
            // before SQLite consumption cannot repeat it: the reviewed revision is gone.
            store.CommitRemoval(selected.PlanId, owner, entry);
            committed?.Invoke();
            var files = new BackupObjectFiles(root);
            store.DrainRetirements(item => files.Retire(item, Array.MaxLength), default, selected.BackupId);
            return store.RemovalReceipt(selected.BackupId, selected.PlanId, owner) is { CleanupPending: false };
        }
        catch (Exception error) when (error is BackupRecoveryException or IOException or UnauthorizedAccessException
            or InvalidDataException or SqliteException or ArgumentException)
        {
            return false;
        }
    }
}

using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Server.ApplicationDeployments;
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
    internal string ObjectPath(string root) => Path.Combine(root, "objects", BackupId.ToString("N"), "definition.rkbr");
}

// Lives only as long as one offline execution. A new execution must review the current ledger.
internal sealed class BackupUninstallBatch
{
    private readonly Dictionary<string, (string Reviewed, string Current)> _ledgers = [];
    private readonly Dictionary<Guid, string> _paths = [];

    internal string PathFor(Guid id) => _paths.GetValueOrDefault(id) ?? throw new InvalidDataException();

    internal void Bind(Guid id, string path)
    {
        if (!_paths.TryAdd(id, path) && _paths[id] != path) throw new InvalidDataException();
    }

    internal string Reviewed(string root, string current)
    {
        if (!_ledgers.TryGetValue(root, out var version)) return current;
        if (version.Current != current) throw new InvalidDataException();
        return version.Reviewed;
    }

    internal void Advance(string root, string reviewed, string current) => _ledgers[root] = (reviewed, current);
}

internal sealed partial class BackupRecoveryManifestStore
{
    // The file identity alone cannot detect an in-place edit to an unselected sibling.
    private string LedgerRevision() =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { _stamp, _ledger }, Json)));

    private string RemovalRevision(BackupManifestEntry entry) => RemovalRevision(LedgerRevision(), entry);

    private static string RemovalRevision(string ledger, BackupManifestEntry entry) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { ledger, entry }, Json)));

    internal BackupUninstallSelection UninstallSelection(Guid id, BusinessRemovalScope scope,
        DefinitionBackupRemovalRequest request, BackupRecoveryObjectStore objects)
    {
        var approval = VerifyRemoval(id, scope, request, uninstall: true);
        lock (_gate)
        {
            if (Inspect(id, objects).Revision != approval.Revision) throw RemovalConflict();
            return new(approval.Review.PlanId, id, approval.Revision, approval.Review.ExpiresAt,
                ApplicationDeploymentValidation.Reference(Path.GetDirectoryName(_path)!));
        }
    }

    internal static bool CheckUninstall(RelaxKonOsDbContext db, string server, BackupUninstallSelection selected,
        BusinessRemovalScope? commitFor = null, Func<bool>? authorize = null, Action? committed = null,
        BackupUninstallBatch? batch = null)
    {
        try
        {
            var root = DeploymentStorageRoots.ResolveForUninstall(server, db, BackupRecoveryOptions.DefaultDirectoryName, selected.RootDigest);
            if (root == null) return false;
            var pinned = new PinnedDirectoryReader([server]);
            var stamp = pinned.IdentifyDirectory(root);
            var store = new BackupRecoveryManifestStore(root);
            var entry = store.Get(selected.BackupId);
            var current = store.LedgerRevision();
            var reviewed = batch?.Reviewed(selected.RootDigest, current) ?? current;
            if (entry?.Manifest.State != BackupRecoveryOperationState.Verified ||
                RemovalRevision(reviewed, entry) != selected.Revision) return false;
            var obj = entry.EncryptedObjects.Single();
            var path = selected.ObjectPath(root);
            if (pinned.Digest(path, obj.PathStamp, Array.MaxLength) != obj.CiphertextSha256 ||
                pinned.IdentifyDirectory(root) != stamp || DateTimeOffset.UtcNow >= selected.ExpiresAt) return false;
            batch?.Bind(selected.BackupId, path);
            if (commitFor is not { } owner) return true;
            if (authorize?.Invoke() != true) return false;

            // With Core stopped the ledger publication is the commitment boundary. A crash
            // before SQLite consumption cannot repeat it: the reviewed revision is gone.
            store.CommitRemoval(selected.PlanId, owner, entry);
            committed?.Invoke();
            var files = new BackupObjectFiles(root);
            store.DrainRetirements(item => files.Retire(item, Array.MaxLength), default, selected.BackupId);
            if (store.RemovalReceipt(selected.BackupId, selected.PlanId, owner) is not { CleanupPending: false }) return false;
            // Only advance to the store's own published state, never to a freshly sampled disk value.
            batch?.Advance(selected.RootDigest, reviewed, store.LedgerRevision());
            return true;
        }
        catch (Exception error) when (error is BackupRecoveryException or IOException or UnauthorizedAccessException
            or InvalidDataException or SqliteException or ArgumentException)
        {
            return false;
        }
    }
}

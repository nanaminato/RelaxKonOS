using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.BackupRecovery;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.BackupRecovery;

// The offline engine has no server configuration or key provider. Never take a path from a grant.
internal sealed record BackupUninstallSelection(string PlanId, Guid BackupId, string Revision, DateTimeOffset ExpiresAt)
{
    internal const string Kind = "application-deployments.definition-backup";
    internal static string Root(string server) => Path.Combine(server, BackupRecoveryOptions.DefaultDirectoryName);
    internal string PathAt(string server) => Path.Combine(Root(server), "objects", BackupId.ToString("N"), "definition.rkbr");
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
            return new(approval.Review.PlanId, id, approval.Revision, approval.Review.ExpiresAt);
        }
    }

    internal static bool CheckUninstall(string server, BackupUninstallSelection selected,
        BusinessRemovalScope? commitFor = null, Func<bool>? authorize = null, Action? committed = null)
    {
        try
        {
            var root = BackupUninstallSelection.Root(server);
            var pinned = new PinnedDirectoryReader([server]);
            var stamp = pinned.IdentifyDirectory(root);
            var store = new BackupRecoveryManifestStore(root);
            var entry = store.Get(selected.BackupId);
            if (entry?.Manifest.State != BackupRecoveryOperationState.Verified ||
                store.RemovalRevision(entry) != selected.Revision) return false;
            var obj = entry.EncryptedObjects.Single();
            if (pinned.Digest(selected.PathAt(server), obj.PathStamp, Array.MaxLength) != obj.CiphertextSha256 ||
                pinned.IdentifyDirectory(root) != stamp || DateTimeOffset.UtcNow >= selected.ExpiresAt) return false;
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
        catch (Exception error) when (error is BackupRecoveryException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

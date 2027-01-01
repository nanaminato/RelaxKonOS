using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Server.BackupRecovery;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Server.Tunnels;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;

using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Git;

namespace RelaxKonOS.Server.Stateless;

// One authorization per resource. The engine and coordinator agree on
// selection order, and each committed target has its own stage 6 receipt.
internal sealed class OfflineBusinessRemoval(string directory, string authorizations, bool purge,
    IProxyPlatformPaths? inboundPaths = null)
{
    private readonly IProxyPlatformPaths _paths = inboundPaths ?? RelaxKonOS.Server.Proxy.Platform.ProxyPlatformPaths.ForOfflineInstallation(directory);
    private readonly GitBuildUninstallBatch _git = new();
    internal bool GitRemovalUncertain { get; private set; }
    internal bool DeploymentRemovalUncertain { get; private set; }
    internal bool NginxRemovalUncertain { get; private set; }
    internal bool InboundRemovalUncertain { get; private set; }
    private readonly string[] ids = authorizations.Split(',');
    private int next;
    private string? surroundingRevision;
    private BusinessUninstall.Grant[]? grants;
    private bool Committed => next == ids.Length;
    internal bool AuditIncomplete { get; private set; }
    internal bool SourceRemovalUncertain { get; private set; }
    internal bool CertificateRemovalUncertain { get; private set; }
    private readonly Dictionary<Guid, string> _certificatePaths = [];
    private DeploymentUninstallRoots? _deploymentRoots;
    private DeploymentUninstallRoots DeploymentRoots => _deploymentRoots ?? throw new InvalidDataException();
    private readonly Dictionary<Guid, string> _composePaths = [];
    private readonly BackupUninstallBatch _backups = new();
    internal string ResourcePath(BusinessUninstall.Grant grant) =>
        grant.Git != null ? _git.FilePath :
        grant.Deployment != null ? DeploymentRoots.Catalog :
        grant.Nginx != null ? grant.Nginx.PathOnDisk() :
        grant.Inbound != null ? InboundRecordTransition.Ledger(_paths) :
        grant.Certificate != null ? _certificatePaths.GetValueOrDefault(grant.Certificate.CertificateId) ?? throw new InvalidDataException() :
        grant.Compose != null ? _composePaths.GetValueOrDefault(grant.Compose.RecordId) ?? throw new InvalidDataException() :
        grant.Backup == null ? DatabasePath : _backups.PathFor(grant.Backup.BackupId);
    internal string DatabasePath => Path.Combine(directory, "relaxkonos.db");

    internal static bool ValidSelection(string list, ServerInstallMode mode)
    {
        if (!Enum.IsDefined(mode) || list.Length > 1770) return false;
        var items = list.Split(',');
        // Match both bootstrap engines without reordering the caller's records.
        var offset = BrowserApiRoutes.IsUninstallAuthorizationId(items[0]) ? 1 : 0;
        if (offset < items.Length && BrowserApiRoutes.IsHistoryUninstallAuthorizationId(items[offset])) offset++;
        if (offset == items.Length) return true;
        if (items.Length - offset > 16) return false;

        // A second nonce for the same kind and record still selects the same target.
        var targets = new HashSet<string>(StringComparer.Ordinal);
        bool ReadBatch(Func<string, bool> accepts)
        {
            while (offset < items.Length && accepts(items[offset]))
            {
                // The first 36 characters are the type prefix and the 32-digit record ID.
                if (!targets.Add(items[offset][..36])) return false;
                offset++;
            }
            return true;
        }
        if (!ReadBatch(GitApiRoutes.IsBuildAuthorization)) return false;
        if (mode == ServerInstallMode.LinuxUser) return offset == items.Length;
        if (!ReadBatch(RelaxKonOS.Protocol.Proxy.ProxyApiRoutes.IsUninstallAuthorizationId)) return false;
        if (!ReadBatch(TunnelApiRoutes.IsUninstallAuthorizationId)) return false;
        if (!ReadBatch(BusinessUninstall.BackupId)) return false;
        if ((OperatingSystem.IsLinux() || OperatingSystem.IsWindows()) &&
            !ReadBatch(DockerApiRoutes.IsSourceAuthorization)) return false;
        if (offset < items.Length && ApplicationDeploymentApiRoutes.IsCatalogUninstallAuthorization(items[offset])) offset++;
        if (!ReadBatch(CertificateApiRoutes.IsUninstallAuthorization)) return false;
        if (mode != ServerInstallMode.WindowsUser && offset < items.Length &&
            ProxyServerRoutes.IsInboundAuthorization(items[offset])) offset++;
        if (offset < items.Length && (OperatingSystem.IsWindows() && mode != ServerInstallMode.LinuxSystem ||
            OperatingSystem.IsLinux() && mode == ServerInstallMode.LinuxSystem) &&
            WebServerApiRoutes.IsRetainedAuthorization(items[offset])) offset++;
        return offset == items.Length;
    }

    private RelaxKonOsDbContext Open(bool writable)
    {
        // Check the host format again on every database open. InspectForMode narrows it before planning.
        if (!ValidSelection(authorizations, OperatingSystem.IsWindows() ? ServerInstallMode.WindowsSystem : ServerInstallMode.LinuxSystem))
            throw new InvalidDataException();
        var reader = new PinnedDirectoryReader([directory]);
        reader.IdentifySharedFile(DatabasePath);
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
        {
            try { File.GetAttributes(DatabasePath + suffix); }
            catch (FileNotFoundException) { continue; }
            reader.IdentifySharedFile(DatabasePath + suffix);
        }
        var connection = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = writable ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 3
        };
        return new(new DbContextOptionsBuilder<RelaxKonOsDbContext>().UseSqlite(connection.ToString()).Options);
    }

    private static bool CheckSchema(RelaxKonOsDbContext db) =>
        !db.Database.SqlQueryRaw<int>("""
            SELECT 1 AS Value FROM main.sqlite_schema
            WHERE type='trigger' AND tbl_name COLLATE NOCASE IN ('bookmarks','bookmark_removal_receipts','history_entries','history_removal_receipts','business_uninstall_grants','inbound_removal_receipts','inbound_subscription_removal_receipts','inbound_draft_removal_receipts','nginx_retained_removal_receipts')
            """).Any() &&
        !db.Database.SqlQueryRaw<int>("""
            SELECT 1 AS Value FROM main.sqlite_schema AS t, pragma_foreign_key_list(t.name) AS f
            WHERE t.type='table' AND f."table" COLLATE NOCASE IN ('bookmarks','bookmark_removal_receipts','history_entries','history_removal_receipts','business_uninstall_grants','inbound_removal_receipts','inbound_subscription_removal_receipts','inbound_draft_removal_receipts','nginx_retained_removal_receipts')
            """).Any();

    private bool Verify(RelaxKonOsDbContext db, bool requireSealed)
    {
        if (Committed || purge && ids.Any(id => GitApiRoutes.IsBuildAuthorization(id) || ApplicationDeploymentApiRoutes.IsCatalogUninstallAuthorization(id) || WebServerApiRoutes.IsRetainedAuthorization(id) || ProxyServerRoutes.IsInboundAuthorization(id) || CertificateApiRoutes.IsUninstallAuthorization(id) || BusinessUninstall.BackupId(id) || DockerApiRoutes.IsSourceAuthorization(id)) || !CheckSchema(db)) return false;
        var current = new BusinessUninstall.Grant[ids.Length];
        if (grants != null) grants.CopyTo(current, 0);
        for (var i = next; i < ids.Length; i++)
        {
            var value = BusinessUninstall.Read(db, ids[i], requireSealed);
            if (value == null || grants != null && grants[i] != value || !value.Matches(db, _backups,
                path => _composePaths[value.Compose!.RecordId] = path,
                path => _certificatePaths[value.Certificate!.CertificateId] = path, _paths, requireSealed, offline: true, bindDeployment: roots => _deploymentRoots = roots, gitBatch: _git)) return false;
            current[i] = value;
        }
        if (current.Select(g => g.Resource).Distinct().Count() != ids.Length) return false;
        // The coordinator sees the catalog as the primary target. A separate
        // secret directory must also be disjoint from every other grant in this batch.
        if (_deploymentRoots is { Separate: true } roots && current.Any(g => g.Deployment == null &&
            UninstallPlanCoordinator.MayOverlap(roots.Secrets, ResourcePath(g), OperatingSystem.IsWindows()))) return false;
        if (purge)
        {
            // Membership and cardinality must both match. A different account,
            // a second unselected record, or a reappearing row blocks purge.
            var remaining = current.Skip(next).ToArray();
            if (current.Any(g => g.Kind == BookmarkRemovalReview.Target))
            {
                var account = remaining.SingleOrDefault(g => g.Kind == BookmarkRemovalReview.Target)?.Scope.UserId;
                if (account is Guid owner ? db.Bookmarks.AsNoTracking().Any(b => b.UserId != owner) :
                    db.Bookmarks.AsNoTracking().Any()) return false;
            }
            if (current.Any(g => g.Kind == HistoryRemovalReview.Target))
            {
                var account = remaining.SingleOrDefault(g => g.Kind == HistoryRemovalReview.Target)?.Scope.UserId;
                if (account is Guid owner ? db.History.AsNoTracking().Any(h => h.UserId != owner) :
                    db.History.AsNoTracking().Any()) return false;
            }
            if (current.Any(g => g.Tunnel != null))
            {
                // A draft still has its owning profile. A profile cannot be
                // pre-approved while any draft uses it. Remove drafts first.
                if (remaining.Any(g => g.Kind == TunnelRemovalReview.Definition) ||
                    db.TunnelDefinitions.Any() || db.TunnelServerProfiles.Count() !=
                        remaining.Count(g => g.Kind == TunnelRemovalReview.Profile) ||
                    db.TunnelSecrets.Any(secret => !db.TunnelServerProfiles.Any(p => p.Id == secret.ServerProfileId)) ||
                    db.Database.SqlQueryRaw<int>("SELECT 1 AS Value FROM main.frpc_bindings").Any()) return false;
            }
            if (current.Any(g => g.Kind == "proxy.profiles") &&
                db.Database.SqlQueryRaw<long>("SELECT count(*) AS Value FROM main.proxy_profiles").Single() !=
                    remaining.Count(g => g.Kind == "proxy.profiles")) return false;
            if (current.Any(g => g.Kind == "proxy.subscriptions") &&
                db.Database.SqlQueryRaw<long>("SELECT count(*) AS Value FROM main.proxy_subscriptions").Single() !=
                    remaining.Count(g => g.Kind == "proxy.subscriptions")) return false;
        }
        grants ??= current;
        return true;
    }

    internal BusinessUninstall.Grant[]? InspectForMode(ServerInstallMode mode)
    {
        if (!ValidSelection(authorizations, mode)) return null;
        var snapshot = Inspect(false);
        return snapshot?.Any(g => g.Nginx is { } tree && tree.Personal != (mode == ServerInstallMode.WindowsUser)) == true
            ? null : snapshot;
    }

    internal BusinessUninstall.Grant[]? Inspect(bool requireSealed)
    {
        try
        {
            using var db = Open(false);
            db.Database.OpenConnection();
            db.Database.ExecuteSqlRaw("PRAGMA trusted_schema=OFF");
            using var snapshot = ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: true);
            db.Database.UseTransaction(snapshot);
            if (!Verify(db, requireSealed)) return null;
            foreach (var grant in grants!.Skip(next))
            {
                if (grant.Compose is { } selected && !selected.VerifyEngine(ResourcePath(grant), default)) return null;
                if (grant.Deployment is { } deployment && !deployment.VerifyEngine(DeploymentRoots, default)) return null;
            }
            return grants;
        }
        catch (Exception ex) when (Unavailable(ex)) { return null; }
    }

    // Two row operations may share the exact database file. Only accept
    // targets tied to the verified inventory of this particular execution.
    internal bool DisjointRows(UninstallBusinessDataDescriptor first, UninstallBusinessDataDescriptor second)
    {
        bool Known(UninstallBusinessDataDescriptor target) =>
            target.CurrentRevision == target.ExpectedRevision &&
            grants?.Any(g => g.Resource == target.DataId && g.Revision == target.CurrentRevision &&
                (g.Git != null ? target.Path == _git.FilePath : target.Path == DatabasePath && ResourcePath(g) == DatabasePath)) == true;
        return first.DataId != second.DataId && first.Path == second.Path && Known(first) && Known(second);
    }

    internal string? ReviewPurge()
    {
        if (grants == null) return null;
        var review = UninstallPlanCoordinator.ReviewPlatformPurge(directory, out var surrounding);
        var blockers = review.Blockers;
        var expected = grants.Skip(next).Select(g => g.Tunnel != null ? TunnelRemovalReview.Definition : g.Kind).ToHashSet(StringComparer.Ordinal);
        if (expected.Count != blockers.Count || blockers.Any(b =>
            b.Code != "uninstall.blocked.nested_retained_directory" || !expected.Remove(b.ResourceId)) ||
            (Committed && !review.CanExecute)) return null;
        surroundingRevision ??= surrounding;
        return surroundingRevision == surrounding ? review.PlanRevision : null;
    }

    internal bool Apply(string target, string? expectedRevision, CancellationToken ct)
    {
        if (Committed || ct.IsCancellationRequested) return false;
        try
        {
            if (Inspect(true) is not { } snapshot || snapshot[next].Resource != target) return false;
            var grant = snapshot[next];
            var id = ids[next];
            using var db = Open(true);
            db.Database.OpenConnection();
            db.Database.ExecuteSqlRaw("PRAGMA trusted_schema=OFF");
            bool StillApproved() => !ct.IsCancellationRequested && BusinessUninstall.Read(db, id, true) == grant;
            bool Safe() => Verify(db, true) && !ct.IsCancellationRequested &&
                (!purge || expectedRevision != null && ReviewPurge() == expectedRevision);
            var owner = grant.Scope.UserId;
            if (grant.Git is { } git)
            {
                using var tx = db.Database.BeginTransaction();
                if (!Safe() || !_git.Commit(git, grant.Scope, StillApproved, () => GitRemovalUncertain = true, ct) ||
                    !StillApproved() || !BusinessUninstall.Consume(db, id)) return false;
                tx.Commit();
                GitRemovalUncertain = false;
                next++;
                return true;
            }
            if (grant.Deployment is { } deployment)
            {
                using var tx = db.Database.BeginTransaction();
                if (!Safe() || !deployment.VerifyEngine(DeploymentRoots, ct) ||
                    !ApplicationDeploymentCatalogStore.CommitUninstall(DeploymentRoots, deployment, grant.Scope,
                        StillApproved, () => DeploymentRemovalUncertain = true) ||
                    !BusinessUninstall.Consume(db, id)) return false;
                tx.Commit();
                DeploymentRemovalUncertain = false;
                next++;
                return true;
            }
            if (grant.Nginx is { } nginx)
            {
                if (OperatingSystem.IsLinux())
                {
                    if (!new LinuxNginxRetention(LinuxNginxRetention.Platform).Execute(db, grant.Scope,
                        NginxRetainedSelection.Binding(grant.Scope, grant.DatabaseStamp), nginx, Safe,
                        () => NginxRetainedSelection.Detached(db, false), StillApproved,
                        () => NginxRemovalUncertain = true, () => BusinessUninstall.Consume(db, id), ct)) return false;
                    NginxRemovalUncertain = false;
                    next++;
                    return true;
                }
                using var tx = db.Database.BeginTransaction();
                if (!Safe() || !nginx.Stage(db, grant.Scope) ||
                    !nginx.Commit(grant.Scope, grant.DatabaseStamp, StillApproved, () => NginxRemovalUncertain = true, () =>
                    {
                        if (!BusinessUninstall.Consume(db, id)) return false;
                        tx.Commit();
                        return true;
                    }, ct)) return false;
                NginxRemovalUncertain = false;
                next++;
                return true;
            }
            if (grant.Inbound is { } inbound)
            {
                using var tx = db.Database.BeginTransaction();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                // Retirement carries its scoped receipt in the sealed archive itself.
                if (!Safe() || (inbound.Kind != InboundRecordKind.Retirement && !InboundRemovalReceipts.Stage(db, grant)) ||
                    !inbound.Commit(_paths, StillApproved, () => InboundRemovalUncertain = true, timeout.Token)
                    || !BusinessUninstall.Consume(db, id)) return false;
                tx.Commit();
                InboundRemovalUncertain = false;
                next++;
                return true;
            }
            if (grant.Certificate is { } certificate)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                var publication = new ProxyPublicationGate(_paths);
                publication.WaitAsync(timeout.Token).GetAwaiter().GetResult();
                try
                {
                    using var tx = db.Database.BeginTransaction();
                    if (!Safe() || !certificate.Check(db, directory, _paths, commit: grant.Scope, approved: StillApproved,
                        starting: () => CertificateRemovalUncertain = true) || !BusinessUninstall.Consume(db, id)) return false;
                    tx.Commit();
                    CertificateRemovalUncertain = false;
                    next++;
                    return true;
                }
                finally { publication.Release(); }
            }
            if (grant.Compose is { } compose)
            {
                using var tx = db.Database.BeginTransaction();
                if (!Safe() || !compose.VerifyEngine(ResourcePath(grant), ct, () =>
                {
                    if (!Safe() || !StillApproved()) return false;
                    SourceRemovalUncertain = true;
                    return true;
                }) || !StillApproved() || !BusinessUninstall.Consume(db, id)) return false;
                tx.Commit();
                SourceRemovalUncertain = false;
                next++;
                return true;
            }
            if (grant.Backup is { } backup)
            {
                using var tx = db.Database.BeginTransaction();
                if (!Safe() || !BackupRecoveryManifestStore.CheckUninstall(db, directory, backup, grant.Scope,
                    StillApproved, () => AuditIncomplete = true, _backups) || !BusinessUninstall.Consume(db, id)) return false;
                tx.Commit();
                AuditIncomplete = false;
                next++;
                return true;
            }
            if (grant.Tunnel is { } tunnel)
            {
                using var tx = db.Database.BeginTransaction();
                if (!Safe()) return false;
                var store = new FrpcAccessStore(db, TimeProvider.System);
                var tunnelReceipt = store.RemoveReviewedRowAsync(tunnel, () => Task.FromResult(StillApproved()), ct)
                    .GetAwaiter().GetResult();
                if (tunnelReceipt == null || !StillApproved() || !BusinessUninstall.Consume(db, id)) return false;
                tx.Commit();
                next++;
                return true;
            }
            if (grant.Proxy is { } proxy)
            {
                var evidence = grant.Evidence!;
                evidence.Record(directory, owner, proxy, "started");
                var committed = false;
                try
                {
                    using var tx = db.Database.BeginTransaction();
                    if (!Safe()) return false;
                    var sqlite = (SqliteTransaction)tx.GetDbTransaction();
                    var removed = proxy.DataId == RecordRemovalDriver.Profile.Target
                        ? ProxyRecordRemoval.RemoveProfile(sqlite, proxy, owner, StillApproved, ct) != null
                        : ProxyRecordRemoval.RemoveSubscription(sqlite, proxy, owner, StillApproved, ct) != null;
                    if (!removed || !StillApproved() || !BusinessUninstall.Consume(db, id)) return false;
                    tx.Commit();
                    next++;
                    committed = true;
                }
                finally
                {
                    AuditIncomplete = committed;
                    evidence.Record(directory, owner, proxy, committed ? "succeeded" : "failed");
                    AuditIncomplete = false;
                }
                return true;
            }

            IBrowserRepository repository = new SqliteBrowserRepository(db);
            bool Remove(BrowserInventory inventory, Func<int> delete) =>
                inventory == grant.Inventory && Safe() && delete() == inventory.Count;
            var count = grant.Inventory!.Count;
            var browserRemoved = grant.Kind switch
            {
                BookmarkRemovalReview.Target => repository.RemoveBookmarks(owner, grant.Scope.WorkspaceId,
                    new(grant.PlanId, grant.Kind, count), Remove, () => StillApproved() &&
                        !db.Bookmarks.Any(row => row.UserId == owner) && BusinessUninstall.Consume(db, id)),
                HistoryRemovalReview.Target => repository.RemoveHistory(owner, grant.Scope.WorkspaceId,
                    new(grant.PlanId, grant.Kind, count), Remove, () => StillApproved() &&
                        !db.History.Any(row => row.UserId == owner) && BusinessUninstall.Consume(db, id)),
                _ => false
            };
            if (!browserRemoved) return false;
            next++;
            return true;
        }
        catch (Exception ex) when (Unavailable(ex) || ex is OperationCanceledException) { return false; }
    }

    private static bool Unavailable(Exception ex) => ex is IOException or InvalidDataException or SqliteException
        or UnauthorizedAccessException or InvalidOperationException or ArgumentException or FormatException
        or RelaxKonOS.ManagedRuntimes.RuntimePolicyException or System.Text.Json.JsonException or PlatformNotSupportedException or OverflowException;
}

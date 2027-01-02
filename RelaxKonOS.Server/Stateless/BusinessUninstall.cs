using System.Security.Claims;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Protocol.BackupRecovery;
using RelaxKonOS.Server.BackupRecovery;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.Tunnels;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;

using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Git;

namespace RelaxKonOS.Server.Stateless;

internal readonly record struct BusinessRemovalScope(Guid UserId, Guid WorkspaceId, Guid DeviceId, Guid SessionId)
{
    internal static BusinessRemovalScope? From(ClaimsPrincipal user)
    {
        if (!Guid.TryParse(user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ||
            !Guid.TryParse(user.FindFirstValue("sid"), out var session) ||
            !Guid.TryParse(user.FindFirstValue("workspace_id"), out var workspace) ||
            !Guid.TryParse(user.FindFirstValue("device_id"), out var device) ||
            id == Guid.Empty || session == Guid.Empty || workspace == Guid.Empty || device == Guid.Empty) return null;
        return new(id, workspace, device, session);
    }

    internal string Binding => $"{UserId:N}/{WorkspaceId:N}/{DeviceId:N}/{SessionId:N}";
}

// The web process owns session validity. A pending authorization is never
// executable until that process has drained requests and rechecked control.
internal sealed class BusinessUninstall(IDbContextFactory<RelaxKonOsDbContext> factory,
    SessionValidityService validity, ILogger<BusinessUninstall> logger) : IHostedLifecycleService
{
    internal sealed record Grant(string PlanId, BusinessRemovalScope Scope, string? BrowserDataId, BrowserInventory? Inventory,
        ProxyRemovalSelection? Proxy, ProxyUninstallEvidence? Evidence, FrpcAccessStore.DraftRemoval? Tunnel,
        BackupUninstallSelection? Backup, ComposeUninstallSelection? Compose, CertificateUninstallSelection? Certificate, InboundRecordTransition? Inbound, NginxRetainedSelection? Nginx, long SecurityVersion, string Method, DateTimeOffset GrantedAt, DateTimeOffset ExpiresAt, string DatabaseStamp, DeploymentUninstallSelection? Deployment = null, GitBuildUninstallSelection? Git = null)
    {
        internal string Kind => Git != null ? Git.DataId : Deployment != null ? DeploymentUninstallSelection.Kind : Nginx != null ? NginxRetainedSelection.Kind : Inbound?.Kind == InboundRecordKind.Retirement ? "proxy.inbound-retirement" :
            Inbound?.Kind == InboundRecordKind.Draft ? "proxy.inbound-drafts" :
            Inbound?.Kind == InboundRecordKind.Subscription ? "proxy.inbound-subscriptions" :
            Inbound?.Kind == InboundRecordKind.Principal ? "proxy.principals" :
            Inbound != null ? "proxy.inbound" : Certificate != null ? CertificateUninstallSelection.Kind : Compose != null ? ComposeUninstallSelection.Kind : Backup != null ? BackupUninstallSelection.Kind : Tunnel?.Target.DataId ?? Proxy?.DataId ?? BrowserDataId ?? throw new InvalidDataException();
        internal Guid? RecordId => Git?.RecordId ?? Deployment?.ApplicationId ?? Nginx?.Target.Id ?? Inbound?.RecordId ?? Certificate?.CertificateId ?? Compose?.RecordId ?? Backup?.BackupId ?? Tunnel?.Target.RecordId ?? Proxy?.RecordId;
        internal string Resource => RecordId is Guid id ? $"{Kind}.{id:N}" : Kind;
        internal string Key => Inbound != null ? "proxy.inbound" : RecordId == null ? $"{Kind}.{Scope.UserId:N}" : Resource;
        internal string Revision => Git?.Revision ?? Deployment?.Revision ?? Nginx?.Target.Revision ?? Inbound?.Revision ?? Certificate?.Revision ?? Compose?.Revision ?? Backup?.Revision ?? Tunnel?.Digest ?? Proxy?.Revision ?? Inventory!.Revision;
        internal bool Matches(RelaxKonOsDbContext db, BackupUninstallBatch? backups = null, Action<string>? bindCompose = null,
            Action<string>? bindCertificate = null, IProxyPlatformPaths? paths = null, bool sealedOnly = false, bool offline = false,
            Action<DeploymentUninstallRoots>? bindDeployment = null, GitBuildUninstallBatch? gitBatch = null)
        {
            if (Git != null) return (gitBatch ?? new GitBuildUninstallBatch()).Matches(db, Scope, Git);
            if (Deployment != null) return Deployment.Bind(db, DirectoryOf(db), bindDeployment);
            if (Nginx != null) return Nginx.Matches(db, Scope, offline);
            if (Inbound != null)
                return paths != null && string.Equals(ProxyUninstallEvidence.StateDirectory(DirectoryOf(db)), paths.GetStateDirectory(),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
                    Inbound.Matches(paths, sealedOnly) && InboundRemovalReceipts.Unused(db, PlanId);
            if (Certificate != null) return paths != null && Certificate.Check(db, DirectoryOf(db), paths, bindCertificate);
            if (Compose != null) return Compose.Matches(db, DirectoryOf(db), bindCompose);
            if (Backup != null) return BackupRecoveryManifestStore.CheckUninstall(db, DirectoryOf(db), Backup, batch: backups);
            if (Tunnel != null)
                return new FrpcAccessStore(db, TimeProvider.System).MatchesAsync(Tunnel, default).GetAwaiter().GetResult();
            if (Proxy != null)
                return ProxyRecordRemoval.Matches((SqliteTransaction)db.Database.CurrentTransaction!.GetDbTransaction(), Proxy);
            IBrowserRepository browser = new SqliteBrowserRepository(db);
            if (Kind == HistoryRemovalReview.Target)
                return browser.InspectHistory(Scope.UserId) == Inventory &&
                    browser.FindHistoryRemoval(Scope.UserId, Scope.WorkspaceId, PlanId) == null;
            return browser.InspectBookmarks(Scope.UserId) == Inventory &&
                browser.FindBookmarkRemoval(Scope.UserId, Scope.WorkspaceId, PlanId) == null;
        }

        internal bool Current(RelaxKonOsDbContext db)
        {
            var now = DateTimeOffset.UtcNow;
            var owner = Scope.UserId;
            if (Inventory == null ? BrowserDataId != null :
                BrowserDataId is not (BookmarkRemovalReview.Target or HistoryRemovalReview.Target)) return false;
            if (Git != null)
            {
                if (Inventory != null || Proxy != null || Evidence != null || Tunnel != null || Backup != null || Compose != null ||
                    Certificate != null || Inbound != null || Nginx != null || Deployment != null || !Git.Valid ||
                    Git.PlanId != PlanId || ExpiresAt > Git.ExpiresAt) return false;
            }
            else if (Deployment != null)
            {
                if (Inventory != null || Proxy != null || Evidence != null || Tunnel != null || Backup != null || Compose != null ||
                    Certificate != null || Inbound != null || Nginx != null || !Deployment.Valid || Deployment.PlanId != PlanId ||
                    ExpiresAt > Deployment.ExpiresAt) return false;
            }
            else if (Nginx != null)
            {
                if (Inventory != null || Proxy != null || Evidence != null || Tunnel != null || Backup != null || Compose != null ||
                    Certificate != null || Inbound != null || !Nginx.Valid || Nginx.PlanId != PlanId || ExpiresAt > Nginx.ExpiresAt) return false;
            }
            else if (Inbound != null)
            {
                static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);
                if (Inventory != null || Proxy != null || Evidence != null || Tunnel != null || Backup != null || Compose != null ||
                    Certificate != null || !Enum.IsDefined(Inbound.Kind) || Inbound.RecordId == Guid.Empty || !Digest(Inbound.Revision) ||
                    !Digest(Inbound.LedgerDigest) || !Digest(Inbound.HeadDigest) ||
                    Inbound.Kind == InboundRecordKind.Retirement && PlanId != $"uplan-{Inbound.RecordId:N}") return false;
            }
            else if (Certificate != null)
            {
                if (Inventory != null || Proxy != null || Evidence != null || Tunnel != null || Backup != null || Compose != null ||
                    !Certificate.Valid || Certificate.PlanId != PlanId || ExpiresAt > Certificate.ExpiresAt) return false;
            }
            else if (Compose != null)
            {
                if (Inventory != null || Proxy != null || Evidence != null || Tunnel != null || Backup != null ||
                    !Compose.Valid || Compose.PlanId != PlanId || ExpiresAt > Compose.ExpiresAt) return false;
            }
            else if (Backup != null)
            {
                if (Inventory != null || Proxy != null || Evidence != null || Tunnel != null ||
                    Backup.BackupId == Guid.Empty || Backup.PlanId != PlanId || ExpiresAt > Backup.ExpiresAt ||
                    Backup.RootDigest is not { Length: 64 } || !Backup.RootDigest.All(char.IsAsciiHexDigit) ||
                    Backup.Revision is not { Length: 64 } || !Backup.Revision.All(char.IsAsciiHexDigit)) return false;
            }
            else if (Tunnel != null)
            {
                if (Inventory != null || Proxy != null || Evidence != null || Tunnel.SubjectId != owner ||
                    Tunnel.WorkspaceId != Scope.WorkspaceId || Tunnel.OperationId == Guid.Empty ||
                    PlanId != $"uplan-{Tunnel.OperationId:N}" || ExpiresAt > Tunnel.ExpiresAt ||
                    Tunnel.Target == null || Kind is not (TunnelRemovalReview.Profile or TunnelRemovalReview.Definition)) return false;
            }
            else if (Proxy == null)
            {
                if (Inventory is not { Count: > 0 } || Evidence != null) return false;
            }
            else if (Inventory != null || Proxy.PlanId != PlanId || ExpiresAt > Proxy.ExpiresAt ||
                Proxy.RecordId == Guid.Empty || Kind is not ("proxy.profiles" or "proxy.subscriptions") ||
                Evidence != ProxyUninstallEvidence.Capture(DirectoryOf(db))) return false;
            if (now >= ExpiresAt || GrantedAt > now ||
                !BrowserApiRoutes.IsRemovalPlanId(PlanId) || Stamp(db) != DatabaseStamp ||
                !db.Users.AsNoTracking().Any(u => u.Id == owner && !u.IdentityReviewRequired && u.SecurityVersion == SecurityVersion))
                return false;
            var workspace = db.Workspaces.AsNoTracking().SingleOrDefault(w => w.Id == Scope.WorkspaceId);
            return workspace != null && workspace.UserId == owner && workspace.ControllerDeviceId == Scope.DeviceId &&
                workspace.ControllerGrantedAt == GrantedAt && workspace.ControllerLeaseExpiresAt > now &&
                (Method is "alias" or "system" || Method == "owner-device-key" &&
                    db.OwnerDeviceKeys.AsNoTracking().Any(k => k.Id == Scope.DeviceId && k.UserId == owner && k.RevokedAt == null));
        }
    }

    // Keep only claims needed to recheck control. No bearer tokens, URLs or titles.
    private sealed record StopProbe(Guid Profile, TunnelRuntimeMode Mode,
        Func<Guid, TunnelRuntimeMode, CancellationToken, Task<IDisposable?>> Acquire);
    private sealed record Pending(ClaimsPrincipal Principal, string Id, StopProbe? Probe, Func<bool>? ValidateCertificate, IProxyPlatformPaths? CertificatePaths, InboundRecordTransition.Pending? Inbound);
    private readonly Dictionary<string, Pending> pending = [];
    private readonly Lock gate = new();
    private bool stopping;

    private const string Schema = """
        CREATE TABLE business_uninstall_grants (
            id TEXT PRIMARY KEY NOT NULL, plan_id TEXT NOT NULL UNIQUE, user_id TEXT NOT NULL,
            resource TEXT NOT NULL, document TEXT NOT NULL, expires INTEGER NOT NULL, state INTEGER NOT NULL CHECK(state IN (0,1,2))
        ) STRICT
        """;

    private static string DirectoryOf(RelaxKonOsDbContext db) =>
        Path.GetDirectoryName(db.Database.GetDbConnection().DataSource)!;

    internal static string Stamp(RelaxKonOsDbContext db)
    {
        var path = db.Database.GetDbConnection().DataSource;
        if (Path.GetFileName(path) != "relaxkonos.db") throw new InvalidDataException();
        return new PinnedDirectoryReader([Path.GetDirectoryName(path)!]).IdentifySharedFile(path);
    }

    private static bool Exists(RelaxKonOsDbContext db)
    {
        var definitions = db.Database.SqlQueryRaw<string>("""
            SELECT sql AS Value FROM main.sqlite_schema WHERE name COLLATE NOCASE='business_uninstall_grants'
            """).ToArray();
        if (definitions.Length == 0) return false;
        if (definitions is not [Schema] || db.Database.SqlQueryRaw<int>("""
            SELECT 1 AS Value FROM main.sqlite_schema WHERE type='trigger'
                AND tbl_name COLLATE NOCASE='business_uninstall_grants'
            """).Any() || db.Database.SqlQueryRaw<int>("""
            SELECT 1 AS Value FROM main.sqlite_schema AS t, pragma_foreign_key_list(t.name) AS f
            WHERE t.type='table' AND f."table" COLLATE NOCASE='business_uninstall_grants'
            """).Any()) throw new InvalidDataException("Invalid business approval ledger.");
        return true;
    }

    internal void Initialize(RelaxKonOsDbContext db)
    {
        // A restart is not an uninstall. Never inherit authority from a previous web host.
        using var tx = db.Database.BeginTransaction();
        if (Exists(db)) db.Database.ExecuteSqlRaw("DELETE FROM main.business_uninstall_grants");
        tx.Commit();
    }

    public Task StartingAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    // All hosted services, including Kestrel, have stopped. Finish the handoff
    // before ApplicationStopped releases the Windows SCM lifetime.
    public Task StoppedAsync(CancellationToken ct) => SealAsync(ct);

    private static string Id(Grant grant, string json)
    {
        var prefix = grant.Git != null ? (grant.Git.DataId == GitCredentialRemovalReview.Target ? "gcr-" : "ghr-") +
            grant.Git.RecordId.ToString("N") + "-" : grant.Deployment != null ? $"dpl-{grant.Deployment.ApplicationId:N}-" :
            grant.Nginx != null ? $"ngx-{grant.Nginx.Target.Id:N}-" :
            grant.Inbound?.Kind == InboundRecordKind.Retirement ? $"inr-{grant.Inbound.RecordId:N}-" :
            grant.Inbound?.Kind == InboundRecordKind.Draft ? $"ind-{grant.Inbound.RecordId:N}-" :
            grant.Inbound?.Kind == InboundRecordKind.Subscription ? $"ins-{grant.Inbound.RecordId:N}-" :
            grant.Inbound?.Kind == InboundRecordKind.Principal ? $"inp-{grant.Inbound.RecordId:N}-" :
            grant.Inbound != null ? $"inc-{grant.Inbound.RecordId:N}-" : grant.Certificate != null ? $"crt-{grant.Certificate.CertificateId:N}-" : grant.Compose != null ? $"cps-{grant.Compose.RecordId:N}-" : grant.Backup != null ? $"bdf-{grant.Backup.BackupId:N}-" : grant.Tunnel != null
            ? (grant.Kind == TunnelRemovalReview.Profile ? "tpf-" : "tdf-") + grant.Tunnel.Target.RecordId.ToString("N") + "-"
            : grant.Proxy == null ? (grant.Kind == HistoryRemovalReview.Target ? "hst-" : "bkm-") :
                (grant.Kind == RecordRemovalDriver.Profile.Target ? "prf-" : "sub-") + grant.Proxy.RecordId.ToString("N") + "-";
        return prefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    internal static bool BackupId(string? id) => BackupRecoveryApiRoutes.IsUninstallAuthorizationId(id);

    internal static bool ValidId(string? id) => GitApiRoutes.IsBuildAuthorization(id) || ApplicationDeploymentApiRoutes.IsCatalogUninstallAuthorization(id) || WebServerApiRoutes.IsRetainedAuthorization(id) || ProxyServerRoutes.IsInboundAuthorization(id) || CertificateApiRoutes.IsUninstallAuthorization(id) || DockerApiRoutes.IsSourceAuthorization(id) || BackupId(id) || BrowserApiRoutes.IsUninstallAuthorizationId(id) ||
        BrowserApiRoutes.IsHistoryUninstallAuthorizationId(id) || ProxyApiRoutes.IsUninstallAuthorizationId(id) || TunnelApiRoutes.IsUninstallAuthorizationId(id);

    internal static Grant? Read(RelaxKonOsDbContext db, string id, bool requireSealed)
    {
        if (!ValidId(id) || !Exists(db)) return null;
        var state = requireSealed ? 1 : 0;
        var json = db.Database.SqlQuery<string>($"""
            SELECT document AS Value FROM main.business_uninstall_grants
            WHERE id={id} AND state BETWEEN {state} AND 1 AND length(CAST(document AS BLOB)) BETWEEN 1 AND 4096
            """).SingleOrDefault();
        if (json == null) return null;
        var grant = JsonSerializer.Deserialize<Grant>(json);
        return grant != null && grant.Current(db) && Id(grant, json) == id ? grant : null;
    }

    internal static bool Consume(RelaxKonOsDbContext db, string id) =>
        db.Database.ExecuteSqlInterpolated($"DELETE FROM main.business_uninstall_grants WHERE id={id} AND state=1") == 1;

    internal BookmarkUninstallAuthorization? Authorize(BusinessRemovalScope scope, ClaimsPrincipal user,
        BookmarkRemovalRequest request, CancellationToken ct)
    {
        var expected = BookmarkRemoval.Verify(scope, request, uninstall: true);
        if (expected == null) return null;
        var result = Issue(scope, user, request.Review.PlanId, request.Review.ExpiresAt, expected, null, null, ct,
            browserDataId: BookmarkRemovalReview.Target);
        return result == null ? null : new(request.Review.PlanId, result.Value.Id, expected.Count, result.Value.Expiry);
    }

    internal HistoryUninstallAuthorization? AuthorizeHistory(BusinessRemovalScope scope, ClaimsPrincipal user,
        HistoryRemovalRequest request, CancellationToken ct)
    {
        var expected = HistoryRemoval.Verify(scope, request, uninstall: true);
        if (expected == null) return null;
        var result = Issue(scope, user, request.Review.PlanId, request.Review.ExpiresAt, expected, null, null, ct,
            browserDataId: HistoryRemovalReview.Target);
        return result == null ? null : new(request.Review.PlanId, result.Value.Id, expected.Count, result.Value.Expiry);
    }

    internal ProxyUninstallAuthorization? AuthorizeProxy(ClaimsPrincipal user, ProxyRemovalSelection selection,
        string stateDirectory, CancellationToken ct)
    {
        if (BusinessRemovalScope.From(user) is not { } scope) return null;
        var result = Issue(scope, user, selection.PlanId, selection.ExpiresAt, null, selection, stateDirectory, ct);
        return result == null ? null : new(selection.PlanId, selection.DataId, selection.RecordId, result.Value.Id, result.Value.Expiry);
    }

    internal InboundCredentialAuthorization? AuthorizeInbound(ClaimsPrincipal user, string plan, DateTimeOffset deadline,
        InboundRecordTransition.Pending pendingChange, CancellationToken ct)
    {
        if (pendingChange.Selection.Kind != InboundRecordKind.Credential ||
            BusinessRemovalScope.From(user) is not { } scope || deadline > DateTimeOffset.UtcNow.AddMinutes(5)) return null;
        var result = Issue(scope, user, plan, deadline, null, null, null, ct, inbound: pendingChange);
        return result == null ? null : new(plan, pendingChange.Selection.RecordId, result.Value.Id, result.Value.Expiry);
    }

    internal InboundPrincipalAuthorization? AuthorizePrincipal(ClaimsPrincipal user, string plan, DateTimeOffset deadline,
        InboundRecordTransition.Pending pendingChange, CancellationToken ct)
    {
        if (pendingChange.Selection.Kind != InboundRecordKind.Principal ||
            BusinessRemovalScope.From(user) is not { } scope || deadline > DateTimeOffset.UtcNow.AddMinutes(5)) return null;
        var result = Issue(scope, user, plan, deadline, null, null, null, ct, inbound: pendingChange);
        return result == null ? null : new(plan, pendingChange.Selection.RecordId, result.Value.Id, result.Value.Expiry);
    }

    internal InboundSubscriptionAuthorization? AuthorizeSubscription(ClaimsPrincipal user, string plan, DateTimeOffset deadline,
        InboundRecordTransition.Pending pendingChange, CancellationToken ct)
    {
        if (pendingChange.Selection.Kind != InboundRecordKind.Subscription ||
            BusinessRemovalScope.From(user) is not { } scope || deadline > DateTimeOffset.UtcNow.AddMinutes(5)) return null;
        var result = Issue(scope, user, plan, deadline, null, null, null, ct, inbound: pendingChange);
        return result == null ? null : new(plan, pendingChange.Selection.RecordId, result.Value.Id, result.Value.Expiry);
    }

    internal InboundRetirementAuthorization? AuthorizeRetirement(ClaimsPrincipal user, string plan, DateTimeOffset deadline,
        InboundRecordTransition.Pending pendingChange, CancellationToken ct)
    {
        if (pendingChange.Selection.Kind != InboundRecordKind.Retirement ||
            BusinessRemovalScope.From(user) is not { } scope || deadline > DateTimeOffset.UtcNow.AddMinutes(5)) return null;
        var result = Issue(scope, user, plan, deadline, null, null, null, ct, inbound: pendingChange);
        return result == null ? null : new(plan, result.Value.Id, result.Value.Expiry);
    }

    internal InboundDraftAuthorization? AuthorizeDraft(ClaimsPrincipal user, string plan, DateTimeOffset deadline,
        InboundRecordTransition.Pending pendingChange, CancellationToken ct)
    {
        if (pendingChange.Selection.Kind != InboundRecordKind.Draft ||
            BusinessRemovalScope.From(user) is not { } scope || deadline > DateTimeOffset.UtcNow.AddMinutes(5)) return null;
        var result = Issue(scope, user, plan, deadline, null, null, null, ct, inbound: pendingChange);
        return result == null ? null : new(plan, pendingChange.Selection.RecordId, result.Value.Id, result.Value.Expiry);
    }

    internal CertificateUninstallAuthorization? AuthorizeCertificate(ClaimsPrincipal user, CertificateUninstallSelection selected,
        IProxyPlatformPaths paths, Func<bool> validate, CancellationToken ct)
    {
        if (BusinessRemovalScope.From(user) is not { } scope || !selected.Valid || !validate()) return null;
        var result = Issue(scope, user, selected.PlanId, selected.ExpiresAt, null, null, null, ct,
            certificate: selected, validateCertificate: validate, certificatePaths: paths);
        return result == null ? null : new(selected.PlanId, selected.CertificateId, result.Value.Id, result.Value.Expiry);
    }

    internal NginxRetainedAuthorization? AuthorizeNginx(ClaimsPrincipal user,
        NginxRetainedSelection selected, CancellationToken ct)
    {
        if (BusinessRemovalScope.From(user) is not { } scope || !selected.Valid) return null;
        var result = Issue(scope, user, selected.PlanId, selected.ExpiresAt, null, null, null, ct, nginx: selected);
        return result == null ? null : new(selected.PlanId, selected.Target.Id, result.Value.Id, result.Value.Expiry);
    }

    internal CatalogUninstallAuthorization? AuthorizeDeployment(ClaimsPrincipal user,
        DeploymentUninstallSelection selected, CancellationToken ct)
    {
        if (BusinessRemovalScope.From(user) is not { } scope || !selected.Valid) return null;
        var result = Issue(scope, user, selected.PlanId, selected.ExpiresAt, null, null, null, ct, deployment: selected);
        return result == null ? null : new(selected.PlanId, selected.ApplicationId, result.Value.Id, result.Value.Expiry);
    }

    internal GitBuildUninstallAuthorization? AuthorizeGitBuild(ClaimsPrincipal user,
        GitBuildUninstallSelection selected, CancellationToken ct)
    {
        if (BusinessRemovalScope.From(user) is not { } scope || !selected.Valid) return null;
        var result = Issue(scope, user, selected.PlanId, selected.ExpiresAt, null, null, null, ct, git: selected);
        return result == null ? null : new(selected.PlanId, new(selected.DataId, selected.RecordId), result.Value.Id, result.Value.Expiry);
    }

    internal DockerSourceUninstallAuthorization? AuthorizeCompose(ClaimsPrincipal user,
        ComposeUninstallSelection selected, CancellationToken ct)
    {
        if (BusinessRemovalScope.From(user) is not { } scope || !selected.Valid) return null;
        var result = Issue(scope, user, selected.PlanId, selected.ExpiresAt, null, null, null, ct, compose: selected);
        return result == null ? null : new(selected.PlanId, selected.Project, result.Value.Id, result.Value.Expiry);
    }

    internal DefinitionBackupUninstallAuthorization? AuthorizeBackup(ClaimsPrincipal user,
        BackupUninstallSelection selected, CancellationToken ct)
    {
        if (BusinessRemovalScope.From(user) is not { } scope) return null;
        var result = Issue(scope, user, selected.PlanId, selected.ExpiresAt, null, null, null, ct, backup: selected);
        return result == null ? null : new(selected.PlanId, selected.BackupId, result.Value.Id, result.Value.Expiry);
    }

    internal TunnelUninstallAuthorization? AuthorizeTunnel(ClaimsPrincipal user, FrpcAccessStore.DraftRemoval tunnel,
        Func<Guid, TunnelRuntimeMode, CancellationToken, Task<IDisposable?>> holdStopped, CancellationToken ct)
    {
        if (BusinessRemovalScope.From(user) is not { } scope) return null;
        var result = Issue(scope, user, $"uplan-{tunnel.OperationId:N}", tunnel.ExpiresAt, null, null, null, ct,
            tunnel, new(tunnel.Target.ProfileId, tunnel.Mode, holdStopped));
        return result == null ? null : new(tunnel.OperationId, tunnel.Target.DataId, tunnel.Target.RecordId,
            result.Value.Id, result.Value.Expiry);
    }

    private (string Id, DateTimeOffset Expiry)? Issue(BusinessRemovalScope scope, ClaimsPrincipal user,
        string plan, DateTimeOffset deadline, BrowserInventory? expected, ProxyRemovalSelection? proxy,
        string? state, CancellationToken ct, FrpcAccessStore.DraftRemoval? tunnel = null, StopProbe? probe = null,
        BackupUninstallSelection? backup = null, ComposeUninstallSelection? compose = null, string? browserDataId = null,
        CertificateUninstallSelection? certificate = null, Func<bool>? validateCertificate = null, IProxyPlatformPaths? certificatePaths = null,
        InboundRecordTransition.Pending? inbound = null, NginxRetainedSelection? nginx = null, DeploymentUninstallSelection? deployment = null,
        GitBuildUninstallSelection? git = null)
    {
        // Validate before reducing the claims. A capability or anonymous identity
        // must not acquire an authenticated user identity through the snapshot.
        if (BusinessRemovalScope.From(user) != scope || !validity.HasWorkspaceAccess(user, true) ||
            !long.TryParse(user.FindFirstValue("security_version"), out var version) ||
            !long.TryParse(user.FindFirstValue("exp"), out var exp) || exp is <= 0 or > 253402300799) return null;
        var principal = new ClaimsPrincipal(new ClaimsIdentity(user.Claims.Where(c => c.Type is "sub" or ClaimTypes.NameIdentifier
            or "sid" or "workspace_id" or "device_id" or "amr" or "security_version"), "business-uninstall"));
        lock (gate)
        {
            if (stopping || !validity.HasWorkspaceAccess(principal, true)) return null;
            using var db = factory.CreateDbContext();
            using var tx = db.Database.BeginTransaction();
            var workspace = db.Workspaces.AsNoTracking().Single(w => w.Id == scope.WorkspaceId);
            if (workspace.ControllerGrantedAt is not { } granted || workspace.ControllerLeaseExpiresAt is not { } lease)
                return null;
            var expiry = new[] { deadline, DateTimeOffset.FromUnixTimeSeconds(exp), lease }.Min();
            var directory = DirectoryOf(db);
            if (proxy != null && !string.Equals(ProxyUninstallEvidence.StateDirectory(directory), state,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return null;
            var grant = new Grant(plan, scope, browserDataId, expected, proxy, proxy == null ? null : ProxyUninstallEvidence.Capture(directory),
                tunnel, backup, compose, certificate, inbound?.Selection, nginx, version, user.FindFirstValue("amr")!, granted, expiry, Stamp(db), deployment, git);
            if (!grant.Current(db) || !grant.Matches(db, paths: inbound?.Paths ?? certificatePaths)) return null;
            if (!Exists(db)) db.Database.ExecuteSqlRaw(Schema);
            if (!Exists(db)) return null;
            var document = JsonSerializer.Serialize(grant);
            if (Encoding.UTF8.GetByteCount(document) > 4096) return null;
            var id = Id(grant, document);
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            db.Database.ExecuteSqlInterpolated($"DELETE FROM main.business_uninstall_grants WHERE expires < {now}");
            // Keep spent review IDs until expiry so cancellation and supersession cannot be replayed.
            db.Database.ExecuteSqlInterpolated($"""
                UPDATE main.business_uninstall_grants SET state=2, document=''
                WHERE resource={grant.Key} AND state<>2
                """);
            if (db.Database.ExecuteSqlInterpolated($"""
                INSERT INTO main.business_uninstall_grants(id,plan_id,user_id,resource,document,expires,state)
                VALUES({id},{grant.PlanId},{scope.UserId},{grant.Key},{document},{expiry.ToUnixTimeSeconds()},0)
                ON CONFLICT DO NOTHING
                """) != 1 || !validity.HasWorkspaceAccess(principal, true) || expiry <= DateTimeOffset.UtcNow) return null;
            ct.ThrowIfCancellationRequested();
            tx.Commit();
            pending[grant.Key] = new(principal, id, probe, validateCertificate, certificatePaths, inbound);
            return (id, expiry);
        }
    }

    internal bool Revoke(BusinessRemovalScope scope, ClaimsPrincipal user, string id)
    {
        lock (gate)
        {
            if (stopping || !ValidId(id) || BusinessRemovalScope.From(user) != scope ||
                !validity.HasWorkspaceAccess(user, true)) return false;
            var key = pending.FirstOrDefault(entry => entry.Value.Id == id).Key;
            if (key == null || BusinessRemovalScope.From(pending[key].Principal) != scope) return false;
            using var db = factory.CreateDbContext();
            using var tx = db.Database.BeginTransaction();
            if (!Exists(db) || db.Database.ExecuteSqlInterpolated($"""
                    UPDATE main.business_uninstall_grants SET state=2, document=''
                    WHERE user_id={scope.UserId} AND id={id} AND state=0
                    """) != 1) return false;
            tx.Commit();
            return pending.Remove(key);
        }
    }

    private async Task SealAsync(CancellationToken ct)
    {
        Pending[] entries;
        lock (gate)
        {
            if (stopping) return;
            stopping = true;
            entries = pending.Values.ToArray();
            pending.Clear();
        }
        if (entries.Length == 0 || ct.IsCancellationRequested) return;
        var leases = new Dictionary<Guid, (TunnelRuntimeMode Mode, IDisposable Lease)>();
        try
        {
            // The installers stop Core before Helper. Never await Helper with
            // a SQLite writer held. Several definitions can share one profile.
            foreach (var probe in entries.Select(e => e.Probe).OfType<StopProbe>().DistinctBy(p => p.Profile))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (await probe.Acquire(probe.Profile, probe.Mode, ct) is { } lease)
                        leases.Add(probe.Profile, (probe.Mode, lease));
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    logger.LogWarning("Unable to confirm a stopped tunnel instance during shutdown.");
                }
            }
            using var db = factory.CreateDbContext();
            using var tx = db.Database.BeginTransaction();
            var candidates = new List<(Pending Entry, Grant Grant)>();
            foreach (var entry in entries)
            {
                var (principal, id, probe, validateCertificate, certificatePaths, inbound) = entry;
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (!validity.HasWorkspaceAccess(principal, true) || Read(db, id, false) is not { } grant ||
                        grant.Scope != BusinessRemovalScope.From(principal)) continue;
                    if (grant.Tunnel is { } tunnel && (probe == null || probe.Profile != tunnel.Target.ProfileId ||
                        !leases.TryGetValue(probe.Profile, out var held) || held.Mode != tunnel.Mode)) continue;
                    if (grant.Certificate != null && validateCertificate?.Invoke() != true) continue;
                    if (grant.Inbound != null && (inbound?.Selection != grant.Inbound || !await inbound.SealAsync(ct))) continue;
                    DeploymentUninstallRoots? deploymentRoots = null;
                    if (!grant.Matches(db, paths: inbound?.Paths ?? certificatePaths, sealedOnly: true,
                        bindDeployment: roots => deploymentRoots = roots)) continue;
                    if (grant.Deployment is { } deployment && (deploymentRoots == null ||
                        !deployment.VerifyEngine(deploymentRoots, ct))) continue;
                    candidates.Add((entry, grant));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
                {
                    logger.LogWarning("Skipped an unreadable uninstall approval.");
                    continue;
                }
            }

            // Engine reads and publication checks above may outlive a login or
            // elevation. SQLite protects the ledger, not the in-memory sessions.
            // Revalidate every candidate after the last slow resource check.
            // Finish all external callbacks before the final login checks, even
            // when a certificate follows another resource from the same session.
            var verified = new List<(Pending Entry, Grant Grant)>();
            foreach (var (entry, grant) in candidates)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (grant.Certificate != null && entry.ValidateCertificate?.Invoke() != true) continue;
                    if (grant.Current(db)) verified.Add((entry, grant));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
                {
                    logger.LogWarning("Skipped an unreadable uninstall approval during final verification.");
                }
            }
            foreach (var (entry, grant) in verified)
            {
                ct.ThrowIfCancellationRequested();
                if (!validity.HasWorkspaceAccess(entry.Principal, true) || grant.ExpiresAt <= DateTimeOffset.UtcNow) continue;
                var id = entry.Id;
                if (db.Database.ExecuteSqlInterpolated($"UPDATE main.business_uninstall_grants SET state=1 WHERE id={id} AND state=0") != 1)
                    throw new InvalidDataException("Uninstall approval changed during handoff.");
            }
            ct.ThrowIfCancellationRequested();
            tx.Commit();
        }
        catch (Exception)
        {
            logger.LogWarning("Business uninstall handoff was not confirmed.");
        }
        finally
        {
            foreach (var held in leases.Values) held.Lease.Dispose();
        }
    }
}

using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.WebServer;

internal sealed record NginxRetainedSelection(string PlanId, NginxRetainedInventory Target, DateTimeOffset ExpiresAt, bool Personal)
{
    internal const string Kind = "webserver.nginx-retained";
    private string ReceiptPlan => Target.Recovery?.OriginalPlanId ?? PlanId;
    internal bool Valid => (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() && !Personal) && Target is { Id: var id, Revision.Length: 64, Files: > 0,
        Directories: >= 0, Bytes: > 0 } && id != Guid.Empty && Target.Revision.All(char.IsAsciiHexDigitUpper) &&
        (Target.Recovery is not { } recovery || (recovery.OriginalPlanId != PlanId &&
         RelaxKonOS.Protocol.Browser.BrowserApiRoutes.IsRemovalPlanId(recovery.OriginalPlanId) &&
         recovery.Digest is { Length: 64 } && recovery.Digest.All(char.IsAsciiHexDigitUpper)));

    private const string Schema = """
        CREATE TABLE nginx_retained_removal_receipts (
            plan_id TEXT PRIMARY KEY, retained_id TEXT NOT NULL UNIQUE, revision TEXT NOT NULL, user_id TEXT NOT NULL, workspace_id TEXT NOT NULL
        ) STRICT
        """;

    private static bool Exists(RelaxKonOsDbContext db)
    {
        var rows = db.Database.SqlQueryRaw<string>(
            "SELECT sql AS Value FROM main.sqlite_schema WHERE name COLLATE NOCASE='nginx_retained_removal_receipts'").ToArray();
        if (rows.Length == 0) return false;
        if (rows is not [Schema]) throw new InvalidDataException();
        return true;
    }

    internal static NginxRetainedRemovalReceipt? Find(RelaxKonOsDbContext db, BusinessRemovalScope scope, string plan)
    {
        if (!Exists(db)) return null;
        return db.Database.SqlQuery<NginxRetainedRemovalReceipt>($"""
            SELECT plan_id AS PlanId, retained_id AS Id, revision AS Revision FROM main.nginx_retained_removal_receipts
            WHERE plan_id={plan} AND user_id={scope.UserId} AND workspace_id={scope.WorkspaceId}
            """).SingleOrDefault();
    }

    internal static string? ReceiptPlanFor(RelaxKonOsDbContext db, Guid id) =>
        Exists(db) ? db.Database.SqlQuery<string>($"""
            SELECT plan_id AS Value FROM main.nginx_retained_removal_receipts WHERE retained_id={id}
            """).SingleOrDefault() : null;

    internal bool Stage(RelaxKonOsDbContext db, BusinessRemovalScope scope)
    {
        if (Target.Recovery?.ReceiptCommitted == true)
            return Find(db, scope, ReceiptPlan) == new NginxRetainedRemovalReceipt(ReceiptPlan, Target.Id, Target.Revision);
        if (!Exists(db)) db.Database.ExecuteSqlRaw(Schema);
        return Exists(db) && db.Database.ExecuteSqlInterpolated($"""
            INSERT INTO main.nginx_retained_removal_receipts(plan_id,retained_id,revision,user_id,workspace_id)
            VALUES({ReceiptPlan},{Target.Id},{Target.Revision},{scope.UserId},{scope.WorkspaceId})
            """) == 1;
    }

    internal static string Root(bool personal) => OperatingSystem.IsLinux() && !personal
        ? Path.GetDirectoryName(LinuxNginxRetention.DefaultRoot)! : OperatingSystem.IsWindows() && personal
        ? PersonalNginxRetention.Parent : Path.GetDirectoryName(WindowsManagedRuntimeDefaults.NginxRoot)!;
    private string Parent => Root(Personal);

    // Never derive an elevated path from a grant, a web server instance or the configured data root.
    internal static bool Detached(RelaxKonOsDbContext db, bool personal)
    {
        if (!OperatingSystem.IsWindows() && (!OperatingSystem.IsLinux() || personal || !LinuxNginxRetention.Detached()))
            return false;
        var parent = Root(personal);
        var platform = OperatingSystem.IsWindows() && personal ? PersonalNginxRetention.DataRoot : Path.GetDirectoryName(parent)!;
        var server = Path.Combine(platform, "server");
        if (!string.Equals(Path.GetDirectoryName(db.Database.GetDbConnection().DataSource), server,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) || !WebServerOperationStore.SettledForPurge(
                Path.Combine(server, "webserver-operations.json"), out _)) return false;
        // An active instance or installation staging area can acquire new
        // references. Only detached retained siblings may coexist.
        if (OperatingSystem.IsWindows()) _ = new NginxRetainedTree(parent).Targets();
        if (OperatingSystem.IsLinux() && db.Database.SqlQueryRaw<int>("""
            SELECT 1 AS Value FROM main.webserver_instances
            WHERE instr(executable_path, '/var/lib/relaxkonos/webserver/')>0
               OR instr(configuration_path, '/var/lib/relaxkonos/webserver/')>0
            """).Any()) return false;
        if (db.Database.SqlQueryRaw<int>("""
            SELECT 1 AS Value FROM main.webserver_sites
            UNION ALL SELECT 1 FROM main.certificate_deployment_records
            UNION ALL SELECT 1 FROM main.webserver_instances WHERE instr(lower(executable_path),'nginx-retained-')>0
                OR instr(lower(configuration_path),'nginx-retained-')>0
            """).Any()) return false;
        var registered = db.Database.SqlQueryRaw<string>("""
            SELECT relative_path AS Value FROM main.application_deployment_roots
            UNION ALL SELECT relative_path FROM main.certificate_material_roots
            UNION ALL SELECT relative_path FROM main.docker_compose_roots
            UNION ALL SELECT relative_path FROM main.nginx_storage_roots
            UNION ALL SELECT relative_path FROM main.git_build_roots LIMIT 641
            """).ToArray();
        if (registered.Length > 5 * DeploymentStorageRoots.Limit) return false;
        foreach (var relative in registered)
        {
            DeploymentStorageRoots.Validate(relative);
            if (UninstallPlanCoordinator.MayOverlap(parent, Path.Combine(platform, relative), OperatingSystem.IsWindows())) return false;
        }
        return true;
    }

    internal static string Binding(BusinessRemovalScope scope, string databaseStamp) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{scope.UserId:N}/{scope.WorkspaceId:N}/{databaseStamp}")));

    internal static NginxRetainedInventory Inventory(RelaxKonOsDbContext db, BusinessRemovalScope scope, Guid id, bool personal)
    {
        if (OperatingSystem.IsLinux() && !personal)
            return new LinuxNginxRetention(LinuxNginxRetention.Platform)
                .Inventory(db, scope, id, Binding(scope, BusinessUninstall.Stamp(db)));
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var tree = new NginxRetainedTree(Root(personal));
        var pending = tree.ReadIntent(id, Binding(scope, BusinessUninstall.Stamp(db)));
        var summary = (pending?.Intent.Original ?? tree.ReadReceipt(id)).Tree;
        NginxRetainedRecovery? recovery = null;
        if (pending != null)
        {
            var original = pending.Intent.PlanId;
            var receipt = Find(db, scope, original);
            if (receipt != null && (receipt.Id != id || receipt.Revision != summary.Revision))
                throw new InvalidDataException();
            recovery = new(original, pending.Revision, receipt != null);
        }
        return new(id, summary.Revision, summary.Files, summary.Directories, summary.Bytes, recovery);
    }

    internal bool Matches(RelaxKonOsDbContext db, BusinessRemovalScope scope, bool offline)
    {
        if (!Valid || !Detached(db, Personal) || Inventory(db, scope, Target.Id, Personal) != Target)
            return false;
        if (Target.Recovery?.ReceiptCommitted != true && Exists(db) && db.Database.SqlQuery<int>($"""
            SELECT 1 AS Value FROM main.nginx_retained_removal_receipts
            WHERE plan_id={PlanId} OR plan_id={ReceiptPlan} OR retained_id={Target.Id}
            """).Any()) return false;
        if (!OperatingSystem.IsWindows()) return OperatingSystem.IsLinux() && !Personal;
        if (Personal) return PersonalNginxRetention.Inspect(new(Target, Binding(scope, BusinessUninstall.Stamp(db))));
        if (!offline) return true;
        var tree = new NginxRetainedTree(Parent);
        if (Target.Recovery is not { } recovery)
            return tree.Capture(PathOnDisk(), false, true, checkRemovalAccess: true).Tree.Revision == Target.Revision;
        var pending = tree.ReadIntent(Target.Id, Binding(scope, BusinessUninstall.Stamp(db)));
        return pending?.Revision == recovery.Digest && tree.CanResume(pending, recovery.ReceiptCommitted);
    }

    internal string PathOnDisk() => OperatingSystem.IsLinux() && Valid ? LinuxNginxRetention.DefaultRoot :
        OperatingSystem.IsWindows() && Valid
        ? new NginxRetainedTree(Parent).RetainedPath(Target.Id) : throw new InvalidDataException();

    // The transaction owns the receipt, while the protected journal survives
    // rollback. Delete that journal only after the receipt is durable.
    internal bool Commit(BusinessRemovalScope scope, string databaseStamp, Func<bool> current,
        Action starting, Func<bool> commitReceipt, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || !Valid) return false;
        var tree = new NginxRetainedTree(Parent);
        var owner = Binding(scope, databaseStamp);
        if (Personal)
        {
            bool CommitAfterRemoval()
            {
                if (!OperatingSystem.IsWindows()) return false;
                var intent = tree.ReadIntent(Target.Id, owner);
                return intent != null && intent.Intent.PlanId == ReceiptPlan && intent.Intent.Original.Tree.Revision == Target.Revision &&
                    tree.CanConfirmRemoval(Target.Id) && current() && commitReceipt();
            }
            return PersonalNginxRetention.Commit(new(new(Target, owner), PlanId, ExpiresAt),
                current, starting, CommitAfterRemoval, ct) && tree.ReadIntent(Target.Id, owner) == null && tree.CanConfirmRemoval(Target.Id);
        }
        var pending = tree.Remove(Target.Id, Target.Revision, PlanId, owner,
            Target.Recovery?.Digest, Target.Recovery?.ReceiptCommitted == true, current, starting, ct);
        if (pending == null || pending.Intent.PlanId != ReceiptPlan) return false;
        starting();
        return commitReceipt() && tree.Finish(pending);
    }
}

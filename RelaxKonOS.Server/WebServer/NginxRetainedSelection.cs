using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.WebServer;

internal sealed record NginxRetainedSelection(string PlanId, NginxRetainedInventory Target, DateTimeOffset ExpiresAt)
{
    internal const string Kind = "webserver.nginx-retained";
    internal bool Valid => OperatingSystem.IsWindows() && Target is { Id: var id, Revision.Length: 64, Files: > 0,
        Directories: >= 0, Bytes: > 0 } && id != Guid.Empty && Target.Revision.All(char.IsAsciiHexDigitUpper);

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

    internal bool Stage(RelaxKonOsDbContext db, BusinessRemovalScope scope)
    {
        if (!Exists(db)) db.Database.ExecuteSqlRaw(Schema);
        return Exists(db) && db.Database.ExecuteSqlInterpolated($"""
            INSERT INTO main.nginx_retained_removal_receipts(plan_id,retained_id,revision,user_id,workspace_id)
            VALUES({PlanId},{Target.Id},{Target.Revision},{scope.UserId},{scope.WorkspaceId})
            """) == 1;
    }

    internal static string Parent => Path.GetDirectoryName(WindowsManagedRuntimeDefaults.NginxRoot)!;

    // Never derive an elevated path from a grant, a web server instance or the configured data root.
    internal static bool Detached(RelaxKonOsDbContext db)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var platform = Path.GetDirectoryName(Parent)!;
        var server = Path.Combine(platform, "server");
        if (!string.Equals(Path.GetDirectoryName(db.Database.GetDbConnection().DataSource), server,
                StringComparison.OrdinalIgnoreCase) || !WebServerOperationStore.SettledForPurge(
                Path.Combine(server, "webserver-operations.json"), out _)) return false;
        // An active instance or installation staging area can acquire new
        // references. Only detached retained siblings may coexist.
        if (Directory.EnumerateFileSystemEntries(Parent).Any(p =>
                !Path.GetFileName(p).StartsWith(NginxRetainedTree.Prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(Path.GetFileName(p)[NginxRetainedTree.Prefix.Length..], "N", out _) ||
                (File.GetAttributes(p) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory))
            return false;
        if (db.Database.SqlQueryRaw<int>("""
            SELECT 1 AS Value FROM main.webserver_sites
            UNION ALL SELECT 1 FROM main.certificate_deployment_records
            UNION ALL SELECT 1 FROM main.webserver_instances WHERE instr(lower(executable_path),'nginx-retained-')>0
                OR instr(lower(configuration_path),'nginx-retained-')>0
            """).Any()) return false;
        var registered = db.Database.SqlQueryRaw<string>("""
            SELECT relative_path AS Value FROM main.application_deployment_roots
            UNION ALL SELECT relative_path FROM main.certificate_material_roots
            UNION ALL SELECT relative_path FROM main.docker_compose_roots LIMIT 385
            """).ToArray();
        if (registered.Length > 3 * DeploymentStorageRoots.Limit) return false;
        foreach (var relative in registered)
        {
            DeploymentStorageRoots.Validate(relative);
            if (UninstallPlanCoordinator.MayOverlap(Parent, Path.Combine(platform, relative), true)) return false;
        }
        return true;
    }

    internal static NginxRetainedInventory Inventory(Guid id)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var tree = new NginxRetainedTree(Parent);
        var summary = tree.ReadReceipt(id).Tree;
        return new(id, summary.Revision, summary.Files, summary.Directories, summary.Bytes);
    }

    internal bool Matches(RelaxKonOsDbContext db, bool offline)
    {
        if (!OperatingSystem.IsWindows() || !Valid || !Detached(db) || Inventory(Target.Id) != Target) return false;
        if (Exists(db) && db.Database.SqlQuery<int>($"""
            SELECT 1 AS Value FROM main.nginx_retained_removal_receipts WHERE plan_id={PlanId} OR retained_id={Target.Id}
            """).Any()) return false;
        return !offline || new NginxRetainedTree(Parent).Capture(PathOnDisk(), false, true).Tree.Revision == Target.Revision;
    }

    internal string PathOnDisk() => OperatingSystem.IsWindows() && Valid
        ? new NginxRetainedTree(Parent).RetainedPath(Target.Id) : throw new InvalidDataException();

    internal bool Commit(Func<bool> current, Action starting, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || !Valid) return false;
        var tree = new NginxRetainedTree(Parent);
        var witness = tree.ReadReceipt(Target.Id);
        return witness.Tree.Revision == Target.Revision && tree.Remove(witness, current, starting, ct);
    }
}

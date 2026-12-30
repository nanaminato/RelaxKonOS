using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.WebServer;

internal sealed partial class LinuxNginxRetention
{
    // The package witness stays root-owned until the business receipt commits.
    // The database binds a partial deletion to its first plan, never to paths.
    private const string Schema = """
        CREATE TABLE nginx_retained_removal_intents (
            retained_id TEXT PRIMARY KEY NOT NULL, plan_id TEXT NOT NULL UNIQUE,
            binding TEXT NOT NULL, revision TEXT NOT NULL
        ) STRICT
        """;

    private sealed record Intent(string Plan, string Binding, string Revision);
    private sealed record State(Receipt Receipt, Snapshot Remaining, NginxRetainedInventory Target);

    [DllImport("libc")]
    private static extern uint geteuid();

    internal static bool Detached() => !BinaryPresent() && !Present("/run/nginx.pid") &&
        !Present(Path.Combine(DefaultRoot, Marker));

    internal static Guid? Available()
    {
        if (!Present(Path.Combine(DefaultRoot, Witness))) return null;
        return new LinuxNginxRetention(Platform).ReadReceipt().Id;
    }

    private static bool HasIntents(RelaxKonOsDbContext db)
    {
        var definitions = db.Database.SqlQueryRaw<string>("""
            SELECT sql AS Value FROM main.sqlite_schema WHERE name COLLATE NOCASE='nginx_retained_removal_intents'
            """).ToArray();
        if (definitions.Length == 0) return false;
        if (definitions is not [Schema] || db.Database.SqlQueryRaw<int>("""
            SELECT 1 AS Value FROM main.sqlite_schema WHERE type='trigger'
                AND tbl_name COLLATE NOCASE='nginx_retained_removal_intents'
            UNION ALL SELECT 1 FROM main.sqlite_schema AS t, pragma_foreign_key_list(t.name) AS f
                WHERE t.type='table' AND f."table" COLLATE NOCASE='nginx_retained_removal_intents'
            """).Any()) throw new InvalidDataException();
        return true;
    }

    private State Inspect(RelaxKonOsDbContext db, BusinessRemovalScope scope, Guid id, string binding,
        CancellationToken ct)
    {
        if (geteuid() != _uid || binding.Length != 64 || !binding.All(char.IsAsciiHexDigitUpper))
            throw new UnauthorizedAccessException();
        var receipt = ReadReceipt();
        if (receipt.Id != id) throw new InvalidDataException();
        var tree = receipt.Tree;
        var remaining = Capture(false, true, ct);
        if (ReadReceipt() != receipt) throw new InvalidDataException();
        var pending = HasIntents(db) ? db.Database.SqlQuery<Intent>($"""
            SELECT plan_id AS Plan, binding AS Binding, revision AS Revision
            FROM main.nginx_retained_removal_intents WHERE retained_id={id}
            """).SingleOrDefault() : null;
        var committed = NginxRetainedSelection.ReceiptPlanFor(db, id);
        NginxRetainedRecovery? recovery = null;
        if (pending == null && committed == null)
        {
            if (remaining.Tree != tree || Members(remaining) != receipt.Members)
                throw new InvalidDataException();
        }
        else
        {
            var plan = committed ?? pending!.Plan;
            if (!BrowserApiRoutes.IsRemovalPlanId(plan)) throw new InvalidDataException();
            if (committed != null)
            {
                if (pending != null || remaining.Entries.Length != 0 ||
                    NginxRetainedSelection.Find(db, scope, plan) != new NginxRetainedRemovalReceipt(plan, id, tree.Revision))
                    throw new InvalidDataException();
            }
            else
            {
                if (pending!.Binding != binding || pending.Revision != tree.Revision) throw new InvalidDataException();
                var allowed = new HashSet<string>(StringComparer.Ordinal);
                for (var i = 0; i < receipt.Members.Length; i += 64)
                    if (!allowed.Add(receipt.Members.Substring(i, 64))) throw new InvalidDataException();
                if (remaining.Entries.Any(entry => !allowed.Remove(Fingerprint(entry)))) throw new InvalidDataException();
            }
            // A subsequent review must see exactly the same surviving subset.
            recovery = new(plan, Hash(JsonSerializer.SerializeToUtf8Bytes(new
                { binding, plan, id, tree.Revision, Remaining = remaining.Tree.Revision })), committed != null);
        }
        return new(receipt, remaining, new(id, tree.Revision, tree.Files, tree.Directories, tree.Bytes, recovery));
    }

    internal NginxRetainedInventory Inventory(RelaxKonOsDbContext db, BusinessRemovalScope scope, Guid id, string binding) =>
        Inspect(db, scope, id, binding, default).Target;

    internal bool Execute(RelaxKonOsDbContext db, BusinessRemovalScope scope, string binding,
        NginxRetainedSelection grant, Func<bool> safe, Func<bool> detached, Func<bool> current,
        Action starting, Func<bool> consume, CancellationToken ct)
    {
        if (!grant.Valid || grant.Personal || !BrowserApiRoutes.IsRemovalPlanId(grant.PlanId)) return false;
        var target = grant.Target;
        var id = target.Id;
        bool Approved() => !ct.IsCancellationRequested && DateTimeOffset.UtcNow < grant.ExpiresAt && current();
        var plan = target.Recovery?.OriginalPlanId ?? grant.PlanId;
        using (var prepare = db.Database.BeginTransaction())
        {
            if (!safe() || !detached() || !Approved() || Inspect(db, scope, id, binding, ct).Target != target) return false;
            if (target.Recovery == null)
            {
                if (!HasIntents(db)) db.Database.ExecuteSqlRaw(Schema);
                if (!HasIntents(db) || db.Database.ExecuteSqlInterpolated($"""
                    INSERT INTO main.nginx_retained_removal_intents(retained_id,plan_id,binding,revision)
                    VALUES({id},{plan},{binding},{target.Revision})
                    """) != 1) return false;
                starting();
            }
            prepare.Commit();
        }

        using var tx = db.Database.BeginTransaction();
        if (!Approved() || !detached()) return false;
        var state = Inspect(db, scope, id, binding, ct);
        if (target.Recovery == null)
        {
            if (state.Target.Recovery is not { ReceiptCommitted: false } first || first.OriginalPlanId != plan ||
                state.Remaining.Tree != state.Receipt.Tree || (state.Target with { Recovery = null }) != target) return false;
        }
        else if (state.Target != target) return false;
        if (!grant.Stage(db, scope)) return false;
        starting();

        // Derive paths exclusively from a fresh walk of the approved storage.
        // Children precede parents. A new file prevents removal of its parent.
        foreach (var entry in state.Remaining.Entries.Reverse())
        {
            if (!Approved() || !detached()) return false;
            var path = Path.Combine(Root, entry.Relative);
            using var item = Authorized(path, entry.Digest == null);
            if (Identity(Owned(item)) != entry.Identity) return false;
            if (entry.Digest == null ? !RemoveEmptyChild(path, item.Stamp) :
                !UnlinkVerified(path, item.Stamp, entry.Digest, entry.Size)) return false;
        }
        if (Capture(false, true, ct).Entries.Length != 0 || ReadReceipt() != state.Receipt ||
            !detached() || !Approved()) return false;
        if (target.Recovery?.ReceiptCommitted != true && db.Database.ExecuteSqlInterpolated($"""
            DELETE FROM main.nginx_retained_removal_intents WHERE retained_id={id} AND plan_id={plan}
                AND revision={target.Revision} AND binding={binding}
            """) != 1) return false;
        if (!consume()) return false;
        tx.Commit();

        // If the final unlink fails, a fresh approval can retire only the
        // matching witness. The original receipt is never issued twice.
        if (!detached() || Capture(false, true, ct).Entries.Length != 0) return false;
        var witness = Path.Combine(Root, Witness);
        var stamp = Identify(witness);
        return ReadReceipt() == state.Receipt && UnlinkVerified(witness, stamp,
            Hash(JsonSerializer.SerializeToUtf8Bytes(state.Receipt)), WitnessLimit) &&
            Capture(false, false, ct).Entries.Length == 0;
    }
}

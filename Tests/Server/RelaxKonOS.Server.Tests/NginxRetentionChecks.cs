using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Storage.Sqlite;
using Microsoft.EntityFrameworkCore;

[SupportedOSPlatform("windows")]
internal static class NginxRetentionChecks
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string alias, string path, nint reserved);

    private static void Check(bool valid)
    {
        if (!valid) throw new InvalidOperationException("Unexpected retained Nginx inventory.");
    }

    private static void Reject(Action read)
    {
        try { read(); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { return; }
        throw new InvalidOperationException("Unsafe retained Nginx inventory accepted.");
    }

    internal static void Run()
    {
        var scope = new BusinessRemovalScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var target = new NginxRetainedInventory(Guid.NewGuid(), new string('A', 64), 2, 3, 20);
        var review = NginxRetainedEndpoints.Review(scope, target);
        var request = new AuthorizeNginxRetention(review, true);
        Check(NginxRetainedEndpoints.Verified(scope, target.Id, request));
        Check(!NginxRetainedEndpoints.Verified(scope, Guid.NewGuid(), request));
        Check(!NginxRetainedEndpoints.Verified(scope, target.Id, request with { Confirmed = false }));
        Check(!NginxRetainedEndpoints.Verified(scope with { SessionId = Guid.NewGuid() }, target.Id, request));
        Check(!NginxRetainedEndpoints.Verified(scope with { WorkspaceId = Guid.NewGuid() }, target.Id, request));
        Check(!NginxRetainedEndpoints.Verified(scope, target.Id,
            new(review with { Target = target with { Bytes = 21 } }, true)));
        var code = $"ngx-{target.Id:N}-" + new string('b', 64);
        var other = $"inr-{Guid.NewGuid():N}-" + new string('c', 64);
        Check(OfflineBusinessRemoval.ValidSelection(other + "," + code, true));
        Check(!OfflineBusinessRemoval.ValidSelection(code, false));
        Check(!OfflineBusinessRemoval.ValidSelection(code + "," + other, true));
        Check(!OfflineBusinessRemoval.ValidSelection(code + "," + code, true));
        Console.WriteLine("PASS Windows Nginx retention review binds exact inventory, scope, explicit confirmation and last system slot.");

        using (var db = new RelaxKonOsDbContext(new DbContextOptionsBuilder<RelaxKonOsDbContext>()
                   .UseSqlite("Data Source=:memory:").Options))
        {
            db.Database.OpenConnection();
            var selection = new NginxRetainedSelection(review.PlanId, target, DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds));
            Check(NginxRetainedSelection.Find(db, scope, review.PlanId) == null);
            using (var tx = db.Database.BeginTransaction())
            {
                Check(selection.Stage(db, scope));
                tx.Rollback();
            }
            Check(NginxRetainedSelection.Find(db, scope, review.PlanId) == null);
            Check(selection.Stage(db, scope));
            Check(NginxRetainedSelection.Find(db, scope, review.PlanId) ==
                new NginxRetainedRemovalReceipt(review.PlanId, target.Id, target.Revision));
            Check(NginxRetainedSelection.Find(db, scope with { UserId = Guid.NewGuid() }, review.PlanId) == null);
            Check(NginxRetainedSelection.Find(db, scope with { WorkspaceId = Guid.NewGuid() }, review.PlanId) == null);
            db.Database.ExecuteSqlRaw("ALTER TABLE nginx_retained_removal_receipts ADD COLUMN extra TEXT");
            Reject(() => NginxRetainedSelection.Find(db, scope, review.PlanId));
            Console.WriteLine("PASS Windows Nginx receipt requires the original account, workspace and schema, and rolls back with the transaction.");
        }

        var parent = Directory.CreateTempSubdirectory("rk-nginx-retained-").FullName;
        try
        {
            var tree = new NginxRetainedTree(parent);
            var active = Path.Combine(parent, "nginx");
            Directory.CreateDirectory(Path.Combine(active, "html"));
            Directory.CreateDirectory(Path.Combine(active, "logs"));
            File.WriteAllText(Path.Combine(active, "html", "sample"), "site");
            File.WriteAllText(Path.Combine(active, "nginx.exe"), "fixture");
            var original = tree.Capture(active, true, false).Tree;
            Check(original is { Files: 1, Directories: 2, Bytes: 4 });
            var id = Guid.NewGuid();
            var retained = tree.RetainedPath(id);
            File.Delete(Path.Combine(active, "nginx.exe"));
            Directory.Move(active, retained);
            Check(tree.Capture(retained, false, false).Tree == original);
            var marker = Path.Combine(retained, NginxRetainedTree.Witness);
            File.WriteAllBytes(marker, JsonSerializer.SerializeToUtf8Bytes(new NginxRetainedTree.Receipt(id, original)));
            Reject(() => tree.Capture(retained, false, false));
            NginxRetainedTree.Summary Inspect() => tree.Capture(retained, false, true).Tree;
            Check(Inspect() == original);
            var sample = Path.Combine(retained, "html", "sample");
            File.WriteAllText(sample, "edit");
            Check(Inspect() != original);
            File.WriteAllText(sample, "site");
            Check(Inspect() == original);
            var saved = Path.Combine(parent, "previous");
            File.Move(sample, saved);
            File.Copy(saved, sample);
            Check(Inspect() != original);
            File.Delete(sample);
            File.Move(saved, sample);
            Directory.Move(Path.Combine(retained, "logs"), Path.Combine(retained, "cache"));
            Check(Inspect() != original);
            Directory.Move(Path.Combine(retained, "cache"), Path.Combine(retained, "logs"));
            Check(Inspect() == original);
            Console.WriteLine("PASS Windows retained Nginx bound root, empty folders, bytes and same-content replacement.");

            Check(CreateHardLinkW(saved, sample, 0));
            Reject(() => Inspect());
            File.Delete(saved);
            using (File.Open(sample, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) Reject(() => Inspect());
            foreach (var path in new[] { sample, Path.Combine(retained, "logs") })
            {
                File.WriteAllText(path + ":extra", "stream");
                Reject(() => Inspect());
                File.Delete(path + ":extra");
                Check(Inspect() == original);
            }
            var binary = Path.Combine(retained, "nginx.exe");
            File.WriteAllText(binary, "fixture");
            Reject(() => Inspect());
            File.Delete(binary);
            Console.WriteLine("PASS Windows retained Nginx refused hard links, open writers, file and directory streams and binary reappearance.");
        }
        finally { Directory.Delete(parent, true); }
    }
}

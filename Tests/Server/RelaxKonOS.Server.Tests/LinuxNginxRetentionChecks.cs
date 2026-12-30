using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Protocol.WebServers;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.WebServer;
using static TestAssert;

[SupportedOSPlatform("linux")]
internal static class LinuxNginxRetentionChecks
{
    [DllImport("libc", EntryPoint = "link")]
    private static extern int Link(string existing, string alias);

    internal static async Task RunAsync(string platform)
    {
        if (!Regex.IsMatch(platform, @"\A/var/tmp/rk-nginx-storage-[a-z0-9_]{8}/inventory\z"))
            throw new InvalidDataException();
        var storage = new LinuxNginxRetention(platform);
        var marker = Path.Combine(storage.Root, LinuxNginxRetention.Marker);
        var witness = Path.Combine(storage.Root, LinuxNginxRetention.Witness);
        var site = Path.Combine(storage.Root, "site");
        var alias = Path.Combine(storage.Root, "alias");
        var first = storage.Capture(true, false);
        Assert(first.Tree is { Files: 1, Directories: 1, Bytes: 4 } && File.ReadAllText(site) == "data" &&
            File.ReadAllText(marker) == NginxManagedPaths.MarkerContent, "Unexpected test files.");

        async Task Refuse(Func<Task> operation)
        {
            try { await operation(); }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { return; }
            throw new InvalidOperationException("Expected retention refusal.");
        }

        Task FailBeforePackage() => storage.RemovePackageAsync(
            () => throw new InvalidOperationException("Should not run dpkg."), () => true);
        File.CreateSymbolicLink(alias, site);
        await Refuse(FailBeforePackage);
        File.Delete(alias);
        Assert(Link(site, alias) == 0, "Hard link unavailable.");
        await Refuse(FailBeforePackage);
        File.Delete(alias);
        File.WriteAllText(alias, "foreign");
        await Refuse(FailBeforePackage);
        File.Delete(alias);
        Console.WriteLine("PASS Linux Nginx links and foreign ownership refused before package callback");

        var refused = await storage.RemovePackageAsync(() => Task.FromResult(new PrivilegedOperationResult(false)), () => true);
        Assert(!refused.Success && !File.Exists(witness), "Failed package recorded a successful inventory.");
        Task<PrivilegedOperationResult> Success() => Task.FromResult(new PrivilegedOperationResult(true));
        await Refuse(() => storage.RemovePackageAsync(Success, () => true));
        bool installed = true;
        await Refuse(() => storage.RemovePackageAsync(() =>
        {
            File.WriteAllText(site, "edit");
            installed = false;
            return Success();
        }, () => installed));
        Assert(!File.Exists(witness) && File.ReadAllText(site) == "edit", "Site drift generated a receipt.");
        File.WriteAllText(site, "data");
        Console.WriteLine("PASS failure, surviving program and changed site produced no Helper witness");

        installed = true;
        var success = await storage.RemovePackageAsync(() =>
        {
            installed = false;
            return Success();
        }, () => installed);
        Assert(success.Success && storage.ReadReceipt().Tree == first.Tree, "Unexpected retained summary.");
        await Refuse(FailBeforePackage);
        using var claim = NginxPackageMarker.Acquire(storage.Root) ?? throw new IOException();
        Assert(claim.Release(), "Could not release package marker.");
        var reopened = new LinuxNginxRetention(platform);
        var receipt = reopened.ReadReceipt();
        Assert(receipt.Tree == reopened.Capture(false, true).Tree && receipt.Tree == first.Tree,
            "Receipt changed when the package marker was removed.");
        File.WriteAllText(site, "edit");
        Assert(receipt.Tree != reopened.Capture(false, true).Tree, "Unreviewed changes were accepted.");
        File.WriteAllText(site, "data");
        File.SetUnixFileMode(witness, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        await Refuse(() => Task.FromResult(reopened.ReadReceipt()));
        File.SetUnixFileMode(witness, UnixFileMode.UserRead | UnixFileMode.GroupRead);
        Assert(reopened.ReadReceipt() == receipt && File.ReadAllText(site) == "data", "Protected site lost.");
        Console.WriteLine("PASS protected Linux Nginx inventory reopened after marker release and detected later drift");
    }

    internal static void Remove(string platform)
    {
        if (!Regex.IsMatch(platform, @"\A/var/tmp/rk-nginx-storage-[a-z0-9_]{8}/inventory\z"))
            throw new InvalidDataException();
        var storage = new LinuxNginxRetention(platform);
        var receipt = storage.ReadReceipt();
        var id = receipt.Id;
        var site = Path.Combine(storage.Root, "site");
        var empty = Path.Combine(storage.Root, "empty");
        var witness = Path.Combine(storage.Root, LinuxNginxRetention.Witness);
        var auth = $"ngx-{id:N}-" + new string('a', 64);
        Assert(OfflineBusinessRemoval.ValidSelection(auth, ServerInstallMode.LinuxSystem) &&
            !OfflineBusinessRemoval.ValidSelection(auth, ServerInstallMode.LinuxUser) &&
            !OfflineBusinessRemoval.ValidSelection(auth + "," + auth, ServerInstallMode.LinuxSystem),
            "Unexpected Linux selection modes.");
        var database = Path.Combine(platform, "server", "relaxkonos.db");
        if (File.Exists(database)) throw new InvalidDataException();
        RelaxKonOsDbContext Open() => new(new DbContextOptionsBuilder<RelaxKonOsDbContext>()
            .UseSqlite($"Data Source={database};Pooling=False").Options);
        var scope = new BusinessRemovalScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        string Owner(RelaxKonOsDbContext db) => NginxRetainedSelection.Binding(scope, BusinessUninstall.Stamp(db));
        var original = "uplan-" + Guid.NewGuid().ToString("N");
        void Denied(Action action)
        {
            try { action(); }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { return; }
            throw new InvalidOperationException("Invalid recovery accepted.");
        }
        using (var db = Open())
        {
            db.Database.ExecuteSqlRaw("CREATE TABLE test_marker(value TEXT)");
            var owner = Owner(db);
            var target = storage.Inventory(db, scope, id, owner);
            var grant = new NginxRetainedSelection(original, target, DateTimeOffset.UtcNow.AddMinutes(5), false);
            Assert(!storage.Execute(db, scope, owner, grant, () => false, () => true, () => true,
                () => throw new InvalidOperationException(), () => true, default), "Failed approval accepted.");
            Assert(!storage.Execute(db, scope, owner, grant, () => true, () => true, () => File.Exists(site),
                () => { }, () => true, default) && !File.Exists(site) && Directory.Exists(empty) && File.Exists(witness),
                "Expected interrupted removal after the first file.");
            Assert(NginxRetainedSelection.Find(db, scope, original) == null, "Premature receipt.");
        }
        using (var db = Open())
        {
            var owner = Owner(db);
            Denied(() => storage.Inventory(db, scope, id, new string('B', 64)));
            var target = storage.Inventory(db, scope, id, owner);
            Assert(target.Recovery is { ReceiptCommitted: false } recovery && recovery.OriginalPlanId == original,
                "Original plan not retained.");
            File.WriteAllText(site, "data");
            Denied(() => storage.Inventory(db, scope, id, owner));
            File.Delete(site);
            var grant = new NginxRetainedSelection("uplan-" + Guid.NewGuid().ToString("N"), target,
                DateTimeOffset.UtcNow.AddMinutes(5), false);
            Assert(!storage.Execute(db, scope, owner, grant, () => true, () => true, () => true,
                () => { }, () => false, default) && !Directory.Exists(empty) && File.Exists(witness),
                "Expected rollback before receipt commit.");
            Assert(!storage.Execute(db, scope, owner, grant, () => true, () => true, () => true,
                () => { }, () => true, default), "A stale subset was accepted.");
        }
        Console.WriteLine("PASS interrupted Linux removal refused wrong owner, substituted file and stale surviving subset");
        using (var db = Open())
        {
            var owner = Owner(db);
            bool committed = false;
            var grant = new NginxRetainedSelection("uplan-" + Guid.NewGuid().ToString("N"),
                storage.Inventory(db, scope, id, owner), DateTimeOffset.UtcNow.AddMinutes(5), false);
            Assert(!storage.Execute(db, scope, owner, grant, () => true, () => !committed, () => true,
                () => { }, () => committed = true, default) && committed && File.Exists(witness),
                "Expected stop between receipt commit and witness retirement.");
        }
        using (var db = Open())
        {
            var owner = Owner(db);
            var target = storage.Inventory(db, scope, id, owner);
            Assert(target.Recovery is { ReceiptCommitted: true } r && r.OriginalPlanId == original,
                "Missing committed recovery.");
            Denied(() => storage.Inventory(db, scope with { UserId = Guid.NewGuid() }, id, owner));
            var grant = new NginxRetainedSelection("uplan-" + Guid.NewGuid().ToString("N"), target,
                DateTimeOffset.UtcNow.AddMinutes(5), false);
            Assert(storage.Execute(db, scope, owner, grant, () => true, () => true, () => true,
                () => { }, () => true, default) && !Directory.EnumerateFileSystemEntries(storage.Root).Any(),
                "Final witness cleanup failed.");
            Assert(NginxRetainedSelection.Find(db, scope, original) == new NginxRetainedRemovalReceipt(
                original, id, receipt.Tree.Revision) && NginxRetainedSelection.Find(db, scope, grant.PlanId) == null &&
                db.Database.SqlQueryRaw<int>("SELECT count(*) AS Value FROM nginx_retained_removal_intents").Single() == 0,
                "Unexpected final receipt or pending intent.");
        }
        Console.WriteLine("PASS Linux service account resumed after SQLite rollback and committed exactly one original receipt");
    }
}

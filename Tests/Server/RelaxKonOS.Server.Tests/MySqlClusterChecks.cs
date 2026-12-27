using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Stateless;

internal static class MySqlClusterChecks
{
    internal static void Run()
    {
        var mysql = new MySqlClusterLayout();
        foreach (var directory in new[] { "shop", "#innodb_temp", "#innodb_redo", "performance_schema" })
            mysql.CheckPath(directory, true);
        foreach (var file in new[] { "shop/sales.ibd", "undo_002", "mysql.ibd", "auto.cnf", "mysqld-auto.cnf",
                     "#innodb_redo/#ib_redo0", "#ib_16384_0.dblwr", "mysql/slow_log.CSV", "performance_schema/users_13.sdi" })
            mysql.CheckPath(file, false);
        foreach (var invalid in new[] { "", ".", "..", "/etc", "shop/../a", "shop\\file", "shop//file",
                     "#innodb_temp/temp_1.ibt", "#innodb_redo/#ib_redo0\n", "shop/a.MYD", "shop/a.ibd/other",
                     "shop/a.ibd\n", "shop/.ibd", "shop/name.isl", "shop/../mysql.ibd", "mysql.sock", "server.pid",
                     "binlog.000001", "PG_VERSION", "auto.cnf/secret", "rogue-key.pem" })
        {
            try { mysql.CheckPath(invalid, false); }
            catch (InvalidDataException) { continue; }
            throw new InvalidOperationException("Unexpected path accepted");
        }

        var parent = Directory.CreateTempSubdirectory("rk-mysql-review-");
        try
        {
            var source = parent.CreateSubdirectory("source");
            var target = parent.CreateSubdirectory("target");
            static void MakeTree(DirectoryInfo dir, bool reverse)
            {
                var schema = dir.CreateSubdirectory("shop");
                var files = new[] { "first.ibd", "second.ibd" };
                foreach (var name in reverse ? files.Reverse() : files)
                    File.WriteAllText(Path.Combine(schema.FullName, name), name);
            }

            MakeTree(source, false);
            MakeTree(target, true);
            var expected = DatabaseClusterArchive.Inventory(source.FullName, mysql);
            string Actual() => DatabaseClusterArchive.Inventory(target.FullName, mysql);
            TestAssert.True(Actual() == expected, "inventory must not depend on inode or enumeration order");
            var table = Path.Combine(target.FullName, "shop", "first.ibd");
            File.WriteAllText(table, "third.ibd");
            TestAssert.True(Actual() != expected, "same-length change invalidates inventory");
            File.WriteAllText(table, "first.ibd");
            File.Move(table, Path.Combine(target.FullName, "shop", "moved.ibd"));
            TestAssert.True(Actual() != expected, "renamed table invalidates inventory");
            File.Move(Path.Combine(target.FullName, "shop", "moved.ibd"), table);
            TestAssert.True(Actual() == expected, "restored layout");
            target.CreateSubdirectory("empty");
            TestAssert.True(Actual() != DatabaseClusterArchive.Inventory(source.FullName, mysql), "changed layout");
        }
        finally { parent.Delete(recursive: true); }
        Console.WriteLine("MySQL cluster paths and inventory checks passed.");
    }
}

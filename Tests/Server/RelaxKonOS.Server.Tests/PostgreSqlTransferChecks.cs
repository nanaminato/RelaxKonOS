using System.Security.Cryptography;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Stateless;
using static RelaxKonOS.Server.Stateless.PostgreSqlDataTransfer;

internal static class PostgreSqlTransferChecks
{
    internal static void Run()
    {
        var cluster = new PostgreSqlClusterLayout();
        cluster.CheckPath("base/123/987.1", false);
        cluster.CheckPath("pg_tblspc", true);
        foreach (var name in new[] { "", "/base", "../PG_VERSION", "base/../foo", "base//a",
                     "base/a\\b", "pg_wal/./abc", "PG_VERSION/file", "pg_tblspc/1", "pg_replslot/x",
                     "standby.signal", "backup_label", "postmaster.pid", "server.key", "global" })
        {
            try { cluster.CheckPath(name, false); }
            catch (InvalidDataException) { continue; }
            throw new InvalidOperationException("Invalid PostgreSQL cluster path accepted.");
        }

        var table = new Table("sample", "test", "a\tb\\nc\n"u8.ToArray());
        Validate(new Snapshot([table, table with { Name = "second", Rows = [] }]));
        void Reject(params Table[] tables)
        {
            try { Validate(new Snapshot(tables)); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Invalid table accepted.");
        }

        Reject();
        Reject(table, table);
        Reject(table, table with { Name = "early" });
        Reject(table with { Name = "bad\";select" });
        Reject(table with { Shape = "" });
        Reject(table with { Rows = "incomplete"u8.ToArray() });
        Reject(table with { Rows = "a\r\n"u8.ToArray() });
        Reject(table with { Rows = "\\.\n"u8.ToArray() });
        Reject(table with { Rows = Enumerable.Repeat((byte)10, 100001).ToArray() });

        var key = RandomNumberGenerator.GetBytes(32);
        const string from = "122/10/100/app_db/exporter";
        const string to = "123/16/101/restore_db/importer";
        var settings = PostgreSqlTransferCommand.LocalSettings(
            PostgreSqlTransferCommand.Endpoint.Parse(from), 5432, "fixture");
        var parsed = new Npgsql.NpgsqlConnectionStringBuilder(settings.ConnectionString);
        TestAssert.True(parsed.Host == "127.0.0.1" && parsed.RequireAuth == "ScramSHA256" &&
            parsed.Username == "exporter" && parsed.Database == "app_db" && !parsed.Pooling,
            "driver must enforce SCRAM and the local endpoint");
        var id = Guid.NewGuid();
        var fingerprint = EncryptedBusinessStateVault.KeyFingerprint(key);
        byte[] Envelope(long watermark, Table t) =>
            EncryptedBusinessStateVault.Encode(EncryptedBusinessStateVault.Export(
                "transfer.postgresql.public.v1/" + from, to, id, watermark, key, new Snapshot([t])));
        void Refuse(string mode, string source, string target, byte[] bytes)
        {
            using var input = new MemoryStream([.. key, 1, 97, .. bytes]);
            using var output = new MemoryStream();
            var status = PostgreSqlTransferCommand.Execute(
                ["postgresql-transfer", mode, source, target, id.ToString("D"), "1", fingerprint], input, output);
            TestAssert.True(status == 66 && output.Length == 0, "PostgreSQL refusal must not emit data");
        }
        Refuse("send", from, to.Replace("123/", "122/"), []);
        Refuse("send", from, to, [1]);
        Refuse("send", "0122/10/100/app_db/exporter", to, []);
        Refuse("receive", from, to, Envelope(1, table));
        Refuse("receive", from, to, Envelope(0, table with { Name = "foo.bar" }));
        Refuse("receive", from, to, new byte[PostgreSqlTransferCommand.MaximumBytes + 1]);
        Refuse("verify", from, to, Envelope(1, table));
        Refuse("verify", from, to, Envelope(0, table with { Rows = "partial"u8.ToArray() }));
        Refuse("verify", from, "123/16/102/restore_db/importer", Envelope(0, table));
        Refuse("verify", from, to, []);
        Console.WriteLine("PostgreSQL transfer validation passed.");
    }
}

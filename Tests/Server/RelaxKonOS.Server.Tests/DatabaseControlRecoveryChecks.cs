using System.Security.Cryptography;
using RelaxKonOS.PrivilegedHelper;

[System.Runtime.Versioning.SupportedOSPlatform("linux")]
internal static class DatabaseControlRecoveryChecks
{
    internal static async Task RunAsync()
    {
        var root = "/run/rk-control-" + Guid.NewGuid().ToString("N");
        var file = root + "/instance-" + Guid.NewGuid().ToString("N") + ".json";
        var gate = root + "/lock";
        var data = root + "/data";
        var marker = file + ".authority-key";
        var original = "synthetic control ledger"u8.ToArray();
        const string purpose = "postgresql-extra/test";
        var probes = 0;
        Task<byte[]?> Transfer(byte[]? blob = null, string identity = "server-a", string engine = purpose) =>
            DatabaseControlRecovery.TransferAsync(file, engine, data, blob, bytes =>
            {
                ++probes;
                Check(bytes.SequenceEqual(original));
                return Task.FromResult(identity);
            });

        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            Directory.CreateDirectory(data);
            File.WriteAllBytes(gate, []);
            DatabaseControlRecovery.WriteLedger(file, original);
            using (File.Open(gate, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                await Refuse(() => Transfer());
            Check(probes == 0 && !File.Exists(marker));
            var stale = (await Transfer())!;
            var blob = (await Transfer())!;
            Check(blob.AsSpan().IndexOf(original) < 0 && DatabaseControlRecovery.ProtectedLedgers(root).Single() == file);
            await Refuse(() => Transfer(blob));
            File.Delete(file);
            await Refuse(() => Task.FromResult(DatabaseControlRecovery.HasLedger(file)));
            await Refuse(() => Task.Run(() => DatabaseControlRecovery.WriteLedger(file, original)));
            Check(!File.Exists(file) && File.Exists(marker));
            Console.WriteLine("PASS protected extra ledger loss blocks ordinary reads and mutations, busy lock and existing destination rejected");

            var damaged = blob.ToArray();
            damaged[^1] ^= 1;
            await Refuse(() => Transfer(damaged));
            await Refuse(() => Transfer(stale));
            await Refuse(() => Transfer(blob, engine: "mysql/test"));
            Directory.Move(data, data + ".previous");
            Directory.CreateDirectory(data);
            await Refuse(() => Transfer(blob));
            Directory.Delete(data);
            Directory.Move(data + ".previous", data);
            File.Move(gate, gate + ".previous");
            File.WriteAllBytes(gate, []);
            await Refuse(() => Transfer(blob));
            File.Move(gate + ".previous", gate, true);
            Check(probes == 2 && !File.Exists(file));
            Console.WriteLine("PASS changed data directory, lock, engine, key generation and ciphertext refused before synthetic native probe");

            await Refuse(() => Transfer(blob, identity: "server-b"));
            Check(probes == 3 && !File.Exists(file));
            await Transfer(blob);
            Check(File.ReadAllBytes(file).SequenceEqual(original));
            Check(File.GetUnixFileMode(file) == (UnixFileMode.UserRead | UnixFileMode.UserWrite));
            DatabaseControlRecovery.WriteLedger(file, "next revision"u8.ToArray());
            Check(!File.Exists(marker));
            File.Delete(file);
            await Refuse(() => Transfer(blob));
            Check(!File.Exists(file) && probes == 4);
            Console.WriteLine("PASS native identity drift refused, exact private record restored and subsequent ledger mutation revoked archived authority");
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task Refuse(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) when (ex is IOException or CryptographicException or UnauthorizedAccessException) { return; }
        throw new Exception("Unexpected control transfer success.");
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new Exception("Unexpected control transfer state.");
    }
}

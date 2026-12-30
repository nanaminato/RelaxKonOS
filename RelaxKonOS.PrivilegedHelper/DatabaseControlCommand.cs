using System.Globalization;
using System.Runtime.InteropServices;
using RelaxKonOS.ManagedRuntimes.MySql;
using RelaxKonOS.ManagedRuntimes.PostgreSql;
using RelaxKonOS.Protocol.Databases;

namespace RelaxKonOS.PrivilegedHelper;

public static partial class PrivilegedOperationExecutor
{
    internal static async Task<int> DatabaseControlAsync(string[] args)
    {
        if (args is not [var action, var engine, var name] || action is not ("export" or "restore")
            || engine is not ("postgresql" or "postgresql-extra" or "mysql")
            || !Guid.TryParseExact(name, "N", out var id) || id == Guid.Empty || name != id.ToString("N")
            || !(action == "export" ? Console.IsOutputRedirected : Console.IsInputRedirected)) return 64;
        try
        {
            var mysql = engine == "mysql";
            if (!OperatingSystem.IsLinux() || new LinuxUnixSocketFileSystem().EffectiveUserId != 0
                || RuntimeInformation.ProcessArchitecture != Architecture.X64 || !Directory.Exists("/run/systemd/system")
                || (mysql ? !MySupportedHost() : PgHostPlatform() == null)) return 77;

            byte[]? archive = null;
            if (action == "restore")
            {
                var buffer = new byte[DatabaseControlRecovery.MaxArchive + 1];
                var count = await Console.OpenStandardInput().ReadAtLeastAsync(buffer, buffer.Length, false)
                    .AsTask().WaitAsync(TimeSpan.FromSeconds(30));
                if (count == buffer.Length) throw new InvalidDataException();
                archive = buffer[..count];
            }
            Guid? extra = engine == "postgresql-extra" ? id : null;
            var path = mysql ? MyRoot + "/state.json" : PgLedgerPath(extra);
            var data = mysql ? MySqlBootstrapPolicy.Plan(id).DataDirectory : PostgreSqlInitializationPlanner.DataDirectory(id);
            PgNoLinks(data);
            var result = await DatabaseControlRecovery.TransferAsync(path, engine + "/" + name, data, archive,
                bytes => mysql ? MyControlProof(bytes, id) : PgControlProof(bytes, id, extra));
            if (result != null) await Console.OpenStandardOutput().WriteAsync(result);
            return 0;
        }
        catch (Exception)
        {
            // No record fields, paths, query diagnostics or key material on either stream.
            Console.Error.WriteLine("database.control_unverified");
            return 65;
        }
    }

    private static async Task<string> PgControlProof(byte[] bytes, Guid id, Guid? extra)
    {
        var ledger = PgDecode(bytes, extra);
        if (ledger.Instance != id || ledger.Package == null || ledger.PackageRemoved || ledger.DataDeleted)
            throw new InvalidDataException();
        var primary = extra == null ? ledger : PgRead(flush: false);
        var peers = PgReadAdditional(flush: false, recovering: extra);
        var all = peers.Append(primary).Concat(extra == null ? [] : new[] { ledger }).ToArray();
        var active = all.Where(item => !item.DataDeleted).ToArray();
        if (primary.Instance == null || primary.DataDeleted || active.Length > 2
            || all.Any(item => item.Pending != null || item.BackupDeletions is { Count: > 0 })
            || active.Any(item => item.PackageRemoved || item.Package?.Version != ledger.Package.Version
                || item.Package.PackageName != ledger.Package.PackageName || item.BinaryHash != ledger.BinaryHash
                || item.ServiceHash != ledger.ServiceHash || item.LedgerInstance is { } registered && registered != item.Instance)
            || active.Select(item => item.Instance).Distinct().Count() != active.Length
            || active.Select(item => item.Port).Distinct().Count() != active.Length
            || all.SelectMany(item => item.Receipts).GroupBy(receipt => receipt.Id).Any(group => group.Count() > 1))
            throw new InvalidDataException();

        if (await PgObserve(ledger, Guid.NewGuid()) is not
            { Installed: true, Managed: true, Running: true, ConnectionVerified: true, ProblemCode: null })
            throw new IOException();
        var plan = PostgreSqlInitializationPlanner.Create(id, ledger.Port, PgMajor(ledger));
        var native = (await PgRun("/usr/sbin/runuser", ["-u", "postgres", "--", PgBin(ledger, "psql"),
            "-XAtw", "-v", "ON_ERROR_STOP=1", "-h", plan.SocketDirectory, "-p", ledger.Port.ToString(CultureInfo.InvariantCulture),
            "-d", "postgres"], input: "SELECT system_identifier FROM pg_control_system();")).Output.Trim();
        if (!ulong.TryParse(native, NumberStyles.None, CultureInfo.InvariantCulture, out var system) || system == 0)
            throw new IOException();
        await PgVerifyConnection(ledger);
        return native;
    }

    private static async Task<string> MyControlProof(byte[] bytes, Guid id)
    {
        var ledger = MyDecode(bytes);
        if (ledger.Instance != id || ledger.Retained || ledger.Pending != null || !ledger.Installed ||
            await MyObserve(ledger, Guid.NewGuid()) is not { Running: true, Verified: true, ProblemCode: null })
            throw new IOException();
        var plan = MySqlBootstrapPolicy.Plan(id);
        var native = await MySqlQuery(plan, "SELECT @@server_uuid;");
        if (!Guid.TryParseExact(native, "D", out var server) || server == Guid.Empty) throw new IOException();
        var schemas = (await MySqlQuery(plan, "SELECT schema_name FROM information_schema.schemata;")).Split('\n');
        if ((ledger.Databases ?? []).Except(schemas, StringComparer.Ordinal).Any()) throw new IOException();
        foreach (var account in ledger.Accounts ?? [])
        {
            var identity = new MySqlAccountCommand(plan.Id, account.Database, account.User, account.Host);
            await MyVerifyAccountOwner(plan, identity, account.OwnershipId);
            await MyVerifyGrant(plan, identity, account.Grant);
        }
        await MyVerifyProcess(plan);
        return native;
    }
}

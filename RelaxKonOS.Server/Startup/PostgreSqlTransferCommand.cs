using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.Startup;

// Operator-only data transfer. No host credentials, physical recovery points or platform grants.
internal static class PostgreSqlTransferCommand
{
    internal sealed record Endpoint(string SystemId, string DatabaseOid, string RoleOid, string Database, string Role)
    {
        internal static Endpoint Parse(string id)
        {
            static bool Number(string s, ulong max) => ulong.TryParse(s, NumberStyles.None,
                CultureInfo.InvariantCulture, out var value) && value != 0 && value <= max && s[0] != '0';
            if (id.Split('/') is not [var system, var db, var role, var name, var user] ||
                !Number(system, long.MaxValue) || !Number(db, uint.MaxValue) || !Number(role, uint.MaxValue) ||
                !PostgreSqlDataTransfer.Identifier(name) || !PostgreSqlDataTransfer.Identifier(user))
                throw new InvalidDataException();
            return new(system, db, role, name, user);
        }
    }

    internal static int Run(string[] args)
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 64;
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        var status = Execute(args, input, output);
        if (status == 66) Console.Error.WriteLine("postgresql.transfer_refused");
        if (status == 75) Console.Error.WriteLine("postgresql.transfer_verify_target");
        return status;
    }

    internal static NpgsqlConnectionStringBuilder LocalSettings(Endpoint local, ushort port, string password) => new()
    {
        Host = "127.0.0.1", Port = port, Database = local.Database, Username = local.Role,
        Password = password,
        RequireAuth = "ScramSHA256", Pooling = false, Timeout = 5, CommandTimeout = 30,
        SslMode = SslMode.Disable, GssEncryptionMode = GssEncryptionMode.Disable,
        Options = "-c search_path=pg_catalog -c lock_timeout=5s -c statement_timeout=30s"
    };

    internal const int MaximumBytes = 12 * 1024 * 1024;
    internal static int Execute(string[] args, Stream input, Stream output)
    {
        if (args is not ["postgresql-transfer", "send" or "receive" or "verify", var source, var target,
                var batch, var localPort, var fingerprint] ||
            !Guid.TryParseExact(batch, "D", out var subject) || subject == Guid.Empty ||
            !ushort.TryParse(localPort, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port == 0 ||
            fingerprint.Length != 64 || !fingerprint.All(char.IsAsciiHexDigitUpper)) return 64;

        var key = new byte[32];
        var password = new byte[128];
        var committing = false;
        try
        {
            var from = Endpoint.Parse(source);
            var to = Endpoint.Parse(target);
            if (from.SystemId == to.SystemId) return 66;
            var domain = "transfer.postgresql.public.v1/" + source;
            var sending = args[1] == "send";
            var receiving = args[1] == "receive";
            var local = sending ? from : to;
            input.ReadExactly(key);
            if (!EncryptedBusinessStateVault.ValidKey(key) || EncryptedBusinessStateVault.KeyFingerprint(key) != fingerprint) return 66;
            var count = input.ReadByte();
            if (count is < 1 or > 128) return 66;
            input.ReadExactly(password.AsSpan(0, count));
            if (password.AsSpan(0, count).Contains((byte)0)) return 66;

            PostgreSqlDataTransfer.Snapshot? backup = null;
            if (sending)
            {
                if (input.ReadByte() != -1) return 66;
            }
            else
            {
                var buffer = new byte[MaximumBytes + 1];
                var length = input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                if (length == 0 || length > MaximumBytes) return 66;
                var bundle = EncryptedBusinessStateVault.Decode(buffer.AsSpan(0, length));
                if (bundle.Manifest.RevocationWatermark != 0) return 66;
                var result = EncryptedBusinessStateVault.Restore<PostgreSqlDataTransfer.Snapshot>(
                    bundle, domain, target, subject, 0, key);
                if (result is not { Outcome: StateRestoreOutcome.Restored, Value: { } value }) return 66;
                backup = value;
                PostgreSqlDataTransfer.Validate(backup);
            }

            var settings = LocalSettings(local, port, new UTF8Encoding(false, true).GetString(password, 0, count));
            using var connection = new NpgsqlConnection(settings.ConnectionString);
            connection.Open();
            using var tx = connection.BeginTransaction(receiving
                ? System.Data.IsolationLevel.ReadCommitted : System.Data.IsolationLevel.RepeatableRead);
            var snapshot = PostgreSqlDataTransfer.Apply(connection, local, backup, receiving);
            if (sending)
            {
                var artifact = EncryptedBusinessStateVault.Encode(
                    EncryptedBusinessStateVault.Export(domain, target, subject, 0, key, snapshot));
                if (artifact.Length > MaximumBytes) return 66;
                tx.Commit();
                output.Write(artifact);
            }
            else
            {
                // Lost commit acknowledgements must never be reported as a safe retry.
                committing = receiving;
                tx.Commit();
            }
            return 0;
        }
        catch (Exception)
        {
            // PostgreSQL diagnostics and COPY errors may contain row values.
            return committing ? 75 : 66;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(password);
            CryptographicOperations.ZeroMemory(key);
        }
    }
}

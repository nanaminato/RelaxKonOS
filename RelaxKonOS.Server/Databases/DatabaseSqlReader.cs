using System.Data.Common;
using System.Net.Sockets;
using System.Security.Authentication;
using MySqlConnector;
using Npgsql;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Databases;

namespace RelaxKonOS.Server.Databases;

internal static class DatabaseSqlReader
{
    private const int TimeoutSeconds = 5;
    private const int Limit = 256;

    internal static DbConnection Connect(DatabaseLogin login, bool pg, string? mySqlCaFile) => pg
        ? new NpgsqlConnection(new NpgsqlConnectionStringBuilder
        {
            Host = login.Host, Port = login.Port, Username = login.Username, Password = login.Password,
            Database = login.Database, SslMode = SslMode.VerifyFull, GssEncryptionMode = GssEncryptionMode.Disable,
            RequireAuth = "ScramSHA256", Pooling = false,
            Timeout = TimeoutSeconds, CommandTimeout = TimeoutSeconds
        }.ConnectionString)
        : new MySqlConnection(new MySqlConnectionStringBuilder
        {
            Server = login.Host, Port = (uint)login.Port, UserID = login.Username, Password = login.Password,
            GuidFormat = MySqlGuidFormat.None, SslCa = mySqlCaFile ?? string.Empty,
            Database = login.Database, SslMode = MySqlSslMode.VerifyFull, AllowPublicKeyRetrieval = false,
            AllowLoadLocalInfile = false, ServerRedirectionMode = MySqlServerRedirectionMode.Disabled,
            Pooling = false, ConnectionTimeout = TimeoutSeconds, DefaultCommandTimeout = TimeoutSeconds
        }.ConnectionString);

    private static DatabaseObjectQueryResult Failure(string code) => new(ObservationSourceStatus.Failed, [], code);

    internal static async Task<DatabaseConnectionProbe> TestAsync(DatabaseNativeCandidate target, CancellationToken ct) =>
        (await ReadAsync(target, null, ct)).Probe;

    internal static async Task<DatabaseObjectQueryResult> QueryAsync(DatabaseNativeCandidate target, string expected,
        string? parent, CancellationToken ct)
    {
        if (parent != null) return Failure("database.parentUnsupported");
        return (await ReadAsync(target, expected, ct)).Objects ?? Failure("database.identityChanged");
    }

    private static async Task<(DatabaseConnectionProbe Probe, DatabaseObjectQueryResult? Objects)> ReadAsync(
        DatabaseNativeCandidate target, string? expected, CancellationToken ct)
    {
        if (target.Login is not { } login) return (new(DatabaseConnectionState.AuthRequired, null, null), null);
        bool pg = target.Engine == DatabaseEngineKind.PostgreSql;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        try
        {
            await using var db = Connect(login, pg, target.MySqlCaFile);
            await db.OpenAsync(token);
            await using var cmd = db.CreateCommand();
            cmd.CommandText = pg
                ? "SELECT system_identifier::text, pg_catalog.current_database() FROM pg_catalog.pg_control_system()"
                : "SELECT @@server_uuid, DATABASE()";
            await using (var reader = await cmd.ExecuteReaderAsync(token))
            {
                if (!await reader.ReadAsync(token) || reader.IsDBNull(0) || reader.IsDBNull(1) ||
                    !string.Equals(reader.GetString(0), login.ServerIdentity, StringComparison.OrdinalIgnoreCase) ||
                    reader.GetString(1) != login.Database || expected != null && login.ServerIdentity != expected)
                    return (new(DatabaseConnectionState.Failed, null, null), null);
            }

            var verified = new DatabaseConnectionProbe(DatabaseConnectionState.Verified, login.ServerIdentity,
                DatabaseProfiles.Label(db.ServerVersion) ? db.ServerVersion : null);
            if (expected == null) return (verified, null);

            // Keep identity check and catalog read on the same unpooled connection.
            cmd.CommandText = pg
                ? $"""
                   SELECT pg_catalog.quote_ident(table_schema) || '.' || pg_catalog.quote_ident(table_name)
                   FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog','information_schema')
                   AND table_type = 'BASE TABLE' ORDER BY table_schema, table_name LIMIT {Limit + 1}
                   """
                : $"""
                   SELECT TABLE_NAME FROM information_schema.tables
                   WHERE TABLE_SCHEMA = DATABASE() AND TABLE_TYPE = 'BASE TABLE'
                   ORDER BY TABLE_NAME LIMIT {Limit + 1}
                   """;
            await using var catalog = await cmd.ExecuteReaderAsync(token);
            List<(string Kind, string Name, string? Owner)> items = [];
            string? problem = null;
            while (await catalog.ReadAsync(token))
            {
                if (items.Count == Limit) { problem = "database.truncated"; break; }
                var name = catalog.GetString(0);
                if (!DatabaseProfiles.Label(name)) { problem = "database.invalidObject"; continue; }
                items.Add(("table", name, null));
            }
            return (verified, new(ObservationSourceStatus.Succeeded, items, problem));
        }
        catch (Exception e) when (e is DbException or AuthenticationException or TimeoutException or
            OperationCanceledException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or
            SocketException or ArgumentException or InvalidOperationException)
        {
            ct.ThrowIfCancellationRequested();
            var auth = e is PostgresException { SqlState: "28P01" or "28000" } or MySqlException { Number: 1045 };
            return (new(auth ? DatabaseConnectionState.AuthRequired : DatabaseConnectionState.Failed, null, null),
                Failure("database.queryDenied"));
        }
    }
}

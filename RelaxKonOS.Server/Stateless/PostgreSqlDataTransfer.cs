using System.Text;
using Npgsql;
using Endpoint = RelaxKonOS.Server.Startup.PostgreSqlTransferCommand.Endpoint;

namespace RelaxKonOS.Server.Stateless;

// Logical COPY data only. Neither SQL nor identifiers from an artifact are ever executed.
internal static class PostgreSqlDataTransfer
{
    internal sealed record Table(string Name, string Shape, byte[] Rows);
    internal sealed record Snapshot(Table[] Tables);
    private const int MaxTables = 64;
    private const int MaxRows = 100_000;
    private const int MaxData = 4 * 1024 * 1024;
    private const int MaxShape = 4096;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static bool Identifier(string name) => name is { Length: >= 1 and <= 63 } &&
        !char.IsAsciiDigit(name[0]) && name.All(c => c is >= 'a' and <= 'z' or '_' || char.IsAsciiDigit(c));

    internal static void Validate(Snapshot snapshot)
    {
        if (snapshot.Tables is not { Length: > 0 and <= MaxTables }) throw new InvalidDataException();
        var total = 0;
        string? previous = null;
        foreach (var table in snapshot.Tables)
        {
            if (table == null || !Identifier(table.Name) || string.CompareOrdinal(previous, table.Name) >= 0 ||
                table.Shape is not { Length: > 0 and <= MaxShape } || table.Rows is null ||
                (total += table.Rows.Length) > MaxData) throw new InvalidDataException();
            previous = table.Name;
            ReadRows(table.Rows);
        }
    }

    private static string[] ReadRows(byte[] data)
    {
        if (data.Length == 0) return [];
        if (data[^1] != '\n' || data.AsSpan().ContainsAny((byte)0, (byte)'\r') ||
            data.AsSpan().Count((byte)'\n') > MaxRows) throw new InvalidDataException();
        var rows = Utf8.GetString(data).Split('\n');
        if (rows.Contains(@"\.")) throw new InvalidDataException();
        Array.Sort(rows, StringComparer.Ordinal);
        return rows;
    }

    private static void VerifySession(NpgsqlConnection connection, Endpoint endpoint)
    {
        using var query = connection.CreateCommand();
        query.CommandText = """
            SELECT system_identifier::text, d.oid::text, r.oid::text, d.datname::text, r.rolname::text
            FROM pg_control_system(), pg_database d, pg_roles r
            WHERE d.datname = current_database() AND r.rolname = current_user AND current_user = session_user
              AND NOT (r.rolsuper OR r.rolreplication OR r.rolbypassrls OR r.rolcreaterole OR r.rolcreatedb)
              AND current_setting('server_encoding') = 'UTF8' AND current_setting('client_encoding') = 'UTF8'
              AND current_setting('server_version_num')::int / 10000 = 18
            """;
        using var reader = query.ExecuteReader();
        if (!reader.Read() || new Endpoint(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetString(4)) != endpoint)
            throw new InvalidDataException();
    }

    private static string[] Names(NpgsqlConnection connection)
    {
        using var query = connection.CreateCommand();
        query.CommandText = """
            SELECT relname::text, relkind = 'r' AND relpersistence = 'p' AND relam = 2
                AND relowner = (current_user::regrole)::oid AND NOT (relispartition OR relhassubclass
                OR relhasrules OR relhastriggers OR relrowsecurity OR relforcerowsecurity)
                AND NOT EXISTS (SELECT FROM pg_inherits WHERE inhrelid = c.oid)
                AND NOT EXISTS (SELECT FROM pg_constraint WHERE conrelid = c.oid AND contype NOT IN ('p','u','n'))
                AND NOT EXISTS (SELECT FROM pg_depend WHERE classid = 'pg_class'::regclass
                                AND objid = c.oid AND deptype = 'e')
            FROM pg_class c WHERE relnamespace = 'public'::regnamespace AND relkind <> 'i'
            ORDER BY relname COLLATE "C" LIMIT 65
            """;
        using var reader = query.ExecuteReader();
        var tables = new List<string>();
        while (reader.Read())
        {
            var name = reader.GetString(0);
            if (!reader.GetBoolean(1) || !Identifier(name) || tables.Count >= MaxTables)
                throw new InvalidDataException();
            tables.Add(name);
        }
        if (tables.Count == 0) throw new InvalidDataException();
        return tables.ToArray();
    }

    // Reject generated values and executable schema features. Compare types, modifiers, column
    // order, nullability and ordinary index definitions before the first COPY into a target.
    private static string Shape(NpgsqlConnection connection, string name)
    {
        using var query = connection.CreateCommand();
        query.CommandText = """
            WITH t AS (SELECT oid FROM pg_class WHERE relnamespace = 'public'::regnamespace AND relname = $1)
            SELECT json_build_array(
                (SELECT json_agg(json_build_array(attname, atttypid::int, atttypmod, attnotnull)
                                 ORDER BY attnum) FROM pg_attribute, t WHERE attrelid = t.oid AND attnum > 0),
                (SELECT json_agg(pg_get_indexdef(indexrelid) ORDER BY pg_get_indexdef(indexrelid) COLLATE "C")
                 FROM pg_index, t WHERE indrelid = t.oid))::text
            FROM t WHERE NOT EXISTS (
                SELECT FROM pg_attribute WHERE attrelid = t.oid AND attnum > 0 AND
                  (attisdropped OR atthasdef OR attidentity <> '' OR attgenerated <> '' OR
                   attcollation NOT IN (0, 100) OR
                   atttypid NOT IN (16,17,20,21,23,25,114,700,701,1042,1043,1082,1083,1114,1184,1186,1700,2950,3802)))
            AND NOT EXISTS (
                SELECT FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE indrelid = t.oid AND
                  (c.relam <> 403 OR NOT indisvalid OR NOT indisready OR NOT indimmediate OR
                   indexprs IS NOT NULL OR indpred IS NOT NULL OR
                   EXISTS (SELECT FROM unnest(indclass) op WHERE op >= 16384) OR
                   EXISTS (SELECT FROM unnest(indcollation) co WHERE co NOT IN (0, 100))))
            """;
        query.Parameters.AddWithValue(name);
        return query.ExecuteScalar() is string { Length: > 0 and <= MaxShape } shape
            ? shape : throw new InvalidDataException();
    }

    private static byte[] Export(NpgsqlConnection connection, string name, int remaining)
    {
        using var reader = connection.BeginTextExport($"COPY public.\"{name}\" TO STDOUT");
        var text = new StringBuilder();
        var buffer = new char[8192];
        int count;
        while ((count = reader.Read(buffer, 0, buffer.Length)) != 0)
        {
            if (text.Length + count > remaining) throw new InvalidDataException();
            text.Append(buffer, 0, count);
        }
        var bytes = Utf8.GetBytes(text.ToString());
        if (bytes.Length > remaining) throw new InvalidDataException();
        return bytes;
    }

    internal static Snapshot Apply(NpgsqlConnection connection, Endpoint endpoint, Snapshot? backup, bool receiving)
    {
        void Run(string sql)
        {
            using var cmd = new NpgsqlCommand(sql, connection);
            cmd.ExecuteNonQuery();
        }

        if (!receiving) Run("SET TRANSACTION READ ONLY");
        Run("""
            SET LOCAL search_path = pg_catalog;
            SET LOCAL DateStyle = 'ISO, YMD';
            SET LOCAL TimeZone = 'UTC';
            SET LOCAL IntervalStyle = 'postgres';
            SET LOCAL bytea_output = 'hex';
            SET LOCAL extra_float_digits = 3
            """);
        VerifySession(connection, endpoint);
        var names = Names(connection);
        if (backup != null && !names.SequenceEqual(backup.Tables.Select(t => t.Name))) throw new InvalidDataException();
        foreach (var name in names)
        {
            var mode = receiving ? "ACCESS EXCLUSIVE" : "ACCESS SHARE";
            Run($"LOCK TABLE ONLY public.\"{name}\" IN {mode} MODE");
        }
        if (!names.SequenceEqual(Names(connection))) throw new InvalidDataException();
        var tables = names.Select(name => new Table(name, Shape(connection, name), [])).ToArray();
        if (backup != null && !tables.Select(t => t.Shape).SequenceEqual(backup.Tables.Select(t => t.Shape)))
            throw new InvalidDataException();
        if (receiving)
        {
            ArgumentNullException.ThrowIfNull(backup);
            for (var i = 0; i < tables.Length; i++)
            {
                using var check = new NpgsqlCommand($"SELECT EXISTS (SELECT FROM ONLY public.\"{names[i]}\")", connection);
                if (check.ExecuteScalar() is not false)
                    throw new InvalidDataException();
            }
            for (var i = 0; i < tables.Length; i++)
            {
                using var writer = connection.BeginTextImport($"COPY public.\"{names[i]}\" FROM STDIN");
                writer.Write(Utf8.GetString(backup.Tables[i].Rows));
            }
        }

        var remaining = MaxData;
        for (var i = 0; i < tables.Length; i++)
        {
            var rows = Export(connection, names[i], remaining);
            remaining -= rows.Length;
            if (backup != null && !ReadRows(rows).SequenceEqual(ReadRows(backup.Tables[i].Rows)))
                throw new InvalidDataException();
            tables[i] = tables[i] with { Rows = rows };
        }
        var result = new Snapshot(tables);
        Validate(result);
        return result;
    }
}

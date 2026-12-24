using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.ProcessGuardian;

namespace RelaxKonOS.Guardian.Agent;

/// <summary>Failure transitions survive Server outages. Only a committed Core cursor retires rows.</summary>
internal sealed class GuardianEventJournal(string directory)
{
    private readonly string _connection = new SqliteConnectionStringBuilder
    {
        DataSource = Path.Combine(directory, "workload-events.db"), Pooling = false, DefaultTimeout = 2
    }.ToString();

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connection);
        try
        {
            db.Open();
            using var schema = db.CreateCommand();
            schema.CommandText = """
                PRAGMA synchronous=FULL;
                CREATE TABLE IF NOT EXISTS source (id INTEGER PRIMARY KEY CHECK(id=1), instance TEXT NOT NULL,
                    acknowledged INTEGER NOT NULL, delivered INTEGER NOT NULL, latest INTEGER NOT NULL,
                    CHECK(0 <= acknowledged AND acknowledged <= delivered AND delivered <= latest));
                INSERT OR IGNORE INTO source VALUES(1,$instance,0,0,0);
                CREATE TABLE IF NOT EXISTS failed (workload TEXT PRIMARY KEY);
                CREATE TABLE IF NOT EXISTS outbound (seq INTEGER PRIMARY KEY, workload TEXT NOT NULL,
                    occurred_ticks INTEGER NOT NULL, recovered INTEGER NOT NULL);
                """;
            schema.Parameters.AddWithValue("$instance", Guid.NewGuid().ToString("N"));
            schema.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private const string ProtectedServer = "protected-server";
    internal void ObserveProtectedServer(bool recovered) => Record(ProtectedServer, recovered);

    internal void Observe(Guid workload, bool recovered)
    {
        if (workload == Guid.Empty) throw new ArgumentException("A workload identity is required.", nameof(workload));
        Record(workload.ToString("N"), recovered);
    }

    private void Record(string resource, bool recovered)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = recovered ? "DELETE FROM failed WHERE workload=$id" :
            "INSERT OR IGNORE INTO failed(workload) VALUES($id)";
        command.Parameters.AddWithValue("$id", resource);
        if (command.ExecuteNonQuery() == 0) return;
        command.CommandText = """
            UPDATE source SET latest=latest+1 WHERE id=1;
            INSERT INTO outbound SELECT latest,$id,$ticks,$recovered FROM source WHERE id=1;
            """;
        command.Parameters.AddWithValue("$ticks", DateTimeOffset.UtcNow.UtcTicks);
        command.Parameters.AddWithValue("$recovered", recovered);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    internal GuardianEventBatch Read(GuardianEventCursor cursor)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT instance,acknowledged,delivered,latest FROM source WHERE id=1";
        Guid source;
        long acknowledged, delivered, latest;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) throw new InvalidDataException();
            source = Guid.ParseExact(reader.GetString(0), "N");
            acknowledged = reader.GetInt64(1);
            delivered = reader.GetInt64(2);
            latest = reader.GetInt64(3);
        }
        if (cursor.Source == source && cursor.Sequence > acknowledged)
        {
            if (cursor.Sequence > delivered) throw new InvalidDataException();
            command.CommandText = """
                UPDATE source SET acknowledged=$seq WHERE id=1;
                DELETE FROM outbound WHERE seq <= $seq;
                """;
            command.Parameters.AddWithValue("$seq", cursor.Sequence);
            command.ExecuteNonQuery();
            acknowledged = cursor.Sequence;
        }
        command.CommandText = "SELECT seq,workload,occurred_ticks,recovered FROM outbound ORDER BY seq LIMIT 64";
        var events = new List<GuardianEvent>();
        using (var rows = command.ExecuteReader())
            while (rows.Read())
            {
                if (rows.GetInt64(0) != acknowledged + events.Count + 1) throw new InvalidDataException();
                var resource = rows.GetString(1);
                events.Add(new(rows.GetInt64(0), resource == ProtectedServer ? null : Guid.ParseExact(resource, "N"),
                    new DateTimeOffset(rows.GetInt64(2), TimeSpan.Zero), rows.GetBoolean(3)));
            }
        if (events.Count != Math.Min(64, latest - acknowledged)) throw new InvalidDataException();
        if (acknowledged + events.Count > delivered)
        {
            command.CommandText = "UPDATE source SET delivered=$end WHERE id=1";
            command.Parameters.AddWithValue("$end", acknowledged + events.Count);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
        return new(source, acknowledged, events);
    }
}

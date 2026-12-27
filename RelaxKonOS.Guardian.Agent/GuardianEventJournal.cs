using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.ProcessGuardian;

namespace RelaxKonOS.Guardian.Agent;

/// <summary>Failure transitions survive Server outages. Only a committed Core cursor retires rows.</summary>
internal sealed class GuardianEventJournal(string directory)
{
    private readonly string _path = Path.Combine(directory, "workload-events.db");
    private readonly string _executor = "guardian-watch:" + Guid.NewGuid().ToString("N");
    private Guid _source;

    internal static bool StorageFailure(Exception ex) => ex is SqliteException or IOException or UnauthorizedAccessException
        or FormatException or InvalidDataException or ArgumentException or InvalidCastException or OverflowException
        or System.Text.Json.JsonException;

    private SqliteConnection Open(bool create = false)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _path, Pooling = false, DefaultTimeout = 2,
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite
        }.ToString());
        try
        {
            db.Open();
            using var setup = db.CreateCommand();
            setup.CommandText = "PRAGMA synchronous=FULL";
            setup.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    internal async Task TakeOverAsync(CancellationToken ct)
    {
        if (_source != Guid.Empty) throw new InvalidOperationException();
        var create = !File.Exists(_path);
        using var db = Open(create);
        using var transaction = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        if (create)
        {
            command.CommandText = """
                CREATE TABLE source (id INTEGER PRIMARY KEY CHECK(id=1), instance TEXT NOT NULL,
                    acknowledged INTEGER NOT NULL, delivered INTEGER NOT NULL, latest INTEGER NOT NULL,
                    CHECK(0 <= acknowledged AND acknowledged <= delivered AND delivered <= latest));
                INSERT INTO source VALUES(1,$instance,0,0,0);
                CREATE TABLE failed (workload TEXT PRIMARY KEY);
                CREATE TABLE outbound (seq INTEGER PRIMARY KEY, workload TEXT NOT NULL,
                    occurred_ticks INTEGER NOT NULL, recovered INTEGER NOT NULL);
                """;
            command.Parameters.AddWithValue("$instance", Guid.NewGuid().ToString("N"));
            command.ExecuteNonQuery();
        }
        command.CommandText = "SELECT instance FROM source WHERE id=1";
        if (command.ExecuteScalar() is not string instance || !Guid.TryParseExact(instance, "N", out var source)
            || source == Guid.Empty || instance != source.ToString("N")) throw new InvalidDataException();
        await new GuardianEventHandoff(command, source, _executor, ct).ClaimAsync();
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        _source = source;
    }

    private void VerifyOwner(SqliteCommand command)
    {
        command.CommandText = """
            SELECT 1 FROM observer o JOIN source s ON s.instance=o.source
            WHERE s.id=1 AND o.singleton=1 AND o.source=$source AND o.executor=$executor
            """;
        command.Parameters.AddWithValue("$source", _source.ToString("N"));
        command.Parameters.AddWithValue("$executor", _executor);
        if (_source == Guid.Empty || command.ExecuteScalar() is null) throw new InvalidDataException();
        command.Parameters.Clear();
    }

    internal static Guid? Resource(string value)
    {
        if (value == ProtectedServer) return null;
        if (!Guid.TryParseExact(value, "N", out var id) || id == Guid.Empty || value != id.ToString("N"))
            throw new InvalidDataException();
        return id;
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
        using var transaction = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        VerifyOwner(command);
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
        using var transaction = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        VerifyOwner(command);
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
            command.CommandText = "DELETE FROM outbound WHERE seq > $ack AND seq <= $seq";
            command.Parameters.AddWithValue("$ack", acknowledged);
            command.Parameters.AddWithValue("$seq", cursor.Sequence);
            if (command.ExecuteNonQuery() != cursor.Sequence - acknowledged) throw new InvalidDataException();
            command.CommandText = "UPDATE source SET acknowledged=$seq WHERE id=1";
            if (command.ExecuteNonQuery() != 1) throw new InvalidDataException();
            acknowledged = cursor.Sequence;
        }
        command.CommandText = "SELECT seq,workload,occurred_ticks,recovered FROM outbound ORDER BY seq LIMIT 64";
        var events = new List<GuardianEvent>();
        using (var rows = command.ExecuteReader())
            while (rows.Read())
            {
                if (rows.GetInt64(0) != acknowledged + events.Count + 1) throw new InvalidDataException();
                var resource = rows.GetString(1);
                events.Add(new(rows.GetInt64(0), Resource(resource),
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

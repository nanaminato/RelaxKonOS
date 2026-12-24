using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using RelaxKonOS.Protocol.Tailscale;

namespace RelaxKonOS.ServerModule.Tailscale;

/// <summary>Encrypted receipts survive module eviction and Server restart; they are not host facts.</summary>
public sealed class TailscaleOperationJournal
{
    private readonly string _directory;
    private readonly string _connectionString;
    private readonly IDataProtector _protector;

    public TailscaleOperationJournal(IHostEnvironment environment, IDataProtectionProvider protection)
    {
        _directory = Path.Combine(environment.ContentRootPath, "data", "tailscale-operations");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(_directory);
        else Directory.CreateDirectory(_directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var database = Path.Combine(_directory, "operations.db");
        if (!File.Exists(database))
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var created = new FileStream(database, options);
        }
        _connectionString = new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString();
        _protector = protection.CreateProtector("RelaxKonOS.Tailscale.Operations.v1");
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE IF NOT EXISTS operations (id TEXT PRIMARY KEY, document BLOB NOT NULL)";
        command.ExecuteNonQuery();
    }

    public async Task<FileStream> AcquireAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return new FileStream(Path.Combine(_directory, "host.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { await Task.Delay(100, cancellationToken); }
        }
    }

    internal StoredTailscaleOperation? Read(Guid id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT document FROM operations WHERE id = $id";
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        if (command.ExecuteScalar() is not byte[] bytes) return null;
        var stored = JsonSerializer.Deserialize(_protector.Unprotect(bytes),
            TailscaleJournalJsonContext.Format.StoredTailscaleOperation);
        if (stored?.Operation?.OperationId != id || stored.Review?.Request.OperationId != id ||
            stored.Review.Request.Action == "login" ||
            stored.Review.ExpiresAt != stored.Operation.ExpiresAt)
            throw new InvalidDataException("tailscale.invalid_record");
        return stored;
    }

    internal void Save(StoredTailscaleOperation stored)
    {
        var bytes = _protector.Protect(JsonSerializer.SerializeToUtf8Bytes(stored, TailscaleJournalJsonContext.Format.StoredTailscaleOperation));
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO operations(id, document) VALUES ($id, $document) ON CONFLICT(id) DO UPDATE SET document = excluded.document";
        command.Parameters.AddWithValue("$id", stored.Operation.OperationId.ToString("D"));
        command.Parameters.AddWithValue("$document", bytes);
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA synchronous=FULL; PRAGMA busy_timeout=5000;";
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            // No caller owns a connection until this method returns successfully. In particular,
            // a corrupt database may fail during PRAGMA after native Open already acquired a file.
            connection.Dispose();
            throw;
        }
    }
}

internal sealed record TailscaleRecoveryPlan(Guid SessionId, string ExpectedRevision, DateTimeOffset ExpiresAt);
internal sealed record StoredTailscaleOperation(TailscaleOperationOwner Owner, Guid SessionId, TailscaleOperation Operation, TailscaleControlSnapshot Baseline,
    [property: System.Text.Json.Serialization.JsonRequired] TailscaleScopedPlan Review,
    TailscaleRecoveryPlan? RecoveryPlan = null, TailscaleCloseRequest? ClosingRequest = null);

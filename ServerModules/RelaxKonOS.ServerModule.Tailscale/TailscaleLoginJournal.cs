using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using RelaxKonOS.Protocol.Tailscale;

namespace RelaxKonOS.ServerModule.Tailscale;

/// <summary>Encrypted login plans survive module eviction and Server restart; they are not host facts.</summary>
public sealed class TailscaleLoginJournal
{
    private readonly string _directory;
    private readonly string _connectionString;
    private readonly IDataProtector _protector;

    public TailscaleLoginJournal(IHostEnvironment environment, IDataProtectionProvider protection)
    {
        _directory = Path.Combine(environment.ContentRootPath, "data", "tailscale-login");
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
        _protector = protection.CreateProtector("RelaxKonOS.Tailscale.Login.v1");
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE IF NOT EXISTS login_operations (id TEXT PRIMARY KEY, document BLOB NOT NULL, pending INTEGER NOT NULL CHECK(pending IN (0,1)))";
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

    // Offline cleanup cannot open this service account's encrypted receipts.
    private static int Pending(TailscaleLoginOperation operation) =>
        operation.Closure is not null || operation.State is TailscaleLoginState.Completed or TailscaleLoginState.Rejected ? 0 : 1;

    internal StoredTailscaleLoginOperation? Read(Guid id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT document, pending FROM login_operations WHERE id = $id";
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        using var row = command.ExecuteReader();
        if (!row.Read()) return null;
        if (row.GetValue(0) is not byte[] bytes || row.GetValue(1) is not long pending)
            throw new InvalidDataException("tailscale.invalid_record");
        var stored = JsonSerializer.Deserialize(_protector.Unprotect(bytes),
            TailscaleJournalJsonContext.Format.StoredTailscaleLoginOperation);
        if (stored?.Operation?.OperationId != id || pending != Pending(stored.Operation) || stored.Review?.Request.OperationId != id ||
            stored.Review.Request.Action != "login" ||
            stored.Review.ExpiresAt != stored.Operation.ExpiresAt || !stored.HasValidEvidence())
            throw new InvalidDataException("tailscale.login.invalid_record");
        return stored;
    }

    internal void Save(StoredTailscaleLoginOperation stored)
    {
        if (!stored.HasValidEvidence()) throw new InvalidDataException("tailscale.login.invalid_record");
        var bytes = _protector.Protect(JsonSerializer.SerializeToUtf8Bytes(stored, TailscaleJournalJsonContext.Format.StoredTailscaleLoginOperation));
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO login_operations(id, document, pending) VALUES ($id, $document, $pending) ON CONFLICT(id) DO UPDATE SET document = excluded.document, pending = excluded.pending";
        command.Parameters.AddWithValue("$id", stored.Operation.OperationId.ToString("D"));
        command.Parameters.AddWithValue("$document", bytes);
        command.Parameters.AddWithValue("$pending", Pending(stored.Operation));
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

internal sealed record TailscaleLoginRecoveryPlan(Guid SessionId, string ExpectedRevision, DateTimeOffset ExpiresAt);

internal sealed record StoredTailscaleLoginOperation(TailscaleOperationOwner Owner, Guid SessionId, Guid HostId,
    TailscaleLoginOperation Operation, TailscaleLoginObservation Baseline,
    [property: System.Text.Json.Serialization.JsonRequired] TailscaleScopedPlan Review,
    TailscaleLoginRecoveryPlan? RecoveryPlan = null, TailscaleLoginCloseRequest? ClosingRequest = null, bool ChallengeClaimed = false,
    TailscaleLoginReceipt? Receipt = null)
{
    internal bool Accepts(TailscaleLoginReceipt? receipt) =>
        receipt is { State: TailscaleLoginState.Issued or TailscaleLoginState.Completed or TailscaleLoginState.ApprovalRequired }
        && receipt.IsValidFor(Operation.OperationId) && receipt.PreferencesRevision == Baseline.PreferencesRevision;

    internal bool HasValidEvidence() =>
        (!ChallengeClaimed || Operation.State == TailscaleLoginState.Issued) && Operation.State switch
        {
            TailscaleLoginState.Applying or TailscaleLoginState.Unknown or TailscaleLoginState.Rejected => Receipt is null,
            _ => Receipt?.State == Operation.State && Accepts(Receipt)
        };
}

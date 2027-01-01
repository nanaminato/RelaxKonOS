using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.Protocol.FileServices;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.FileServices;

/// <summary>The share ledger stores immutable fingerprints only. <paramref name="SnapshotHash"/> is the
/// SHA-256 of the read-back share snapshot, never the snapshot text itself: both the drift comparison
/// and the Helper's expected-snapshot check hash the live share and compare digests.</summary>
public sealed record WindowsSmbOwnershipRecord(string Id, string Name, string PathHash, string SnapshotHash,
    bool ReconciliationRequired, Guid? CreationOperation, string? CreationSnapshot, Guid? PendingOperation)
{
    public bool HasCreationReceipt => CreationOperation is { } id && id != Guid.Empty &&
        CreationSnapshot is { Length: 64 } hash && hash.All(Uri.IsHexDigit);
}
public interface IWindowsSmbOwnershipLedger
{
    Task<WindowsSmbOwnershipRecord?> GetAsync(string id, CancellationToken ct);
    Task<IReadOnlyDictionary<string, WindowsSmbOwnershipRecord>> ListAsync(CancellationToken ct);
    Task<bool> TryReserveCreationAsync(string name, string pathHash, Guid operation, CancellationToken ct);
    Task<bool> TryBeginChangeAsync(WindowsSmbOwnershipRecord expected, Guid operation, CancellationToken ct);
    Task<bool> TryReleaseUnsentAsync(WindowsSmbOwnershipRecord reservation, CancellationToken ct);
    Task<bool> TryCompleteAsync(WindowsSmbOwnershipRecord reservation, string fingerprint, CancellationToken ct);
}

/// <summary>Host-global ownership boundary. It records only ownership/snapshots, never a desired share configuration.</summary>
public sealed class WindowsSmbOwnershipLedger : IWindowsSmbOwnershipLedger
{
    private readonly StorageOptions _settings;
    private readonly string _root;

    public WindowsSmbOwnershipLedger(IConfiguration configuration, IHostEnvironment environment)
    {
        _settings = configuration.GetSection("Storage").Get<StorageOptions>() ?? new();
        _root = environment.ContentRootPath;
    }

    private const string Select = """
        SELECT share_id, share_name, path_hash, snapshot_hash, reconciliation_required,
               creation_operation, creation_snapshot, pending_operation, normalized_name
        FROM smb_windows_ownership_ledger
        """;

    private static WindowsSmbOwnershipRecord Read(SqliteDataReader row)
    {
        string Text(int index) => row.GetValue(index) is string value && !value.Contains('\0')
            ? value : throw new InvalidDataException("Invalid SMB ledger text.");
        Guid? Operation(int index)
        {
            if (row.IsDBNull(index)) return null;
            var value = Text(index);
            return Guid.TryParseExact(value, "N", out var id) && id != Guid.Empty && id.ToString("N") == value
                ? id : throw new InvalidDataException("Invalid SMB operation.");
        }
        var name = Text(1);
        var creation = Operation(5);
        var pending = Operation(7);
        var original = row.IsDBNull(6) ? null : Text(6);
        var path = Text(2);
        var current = Text(3);
        if (!SmbValidators.ValidCreationName(name) || Text(0) != name || Text(8) != name.ToUpperInvariant() ||
            creation == null || !Digest(path) || row.GetValue(4) is not long flag ||
            flag != (pending.HasValue ? 1L : 0L) ||
            (creation == pending ? original != null || current != "" :
                original == null || !Digest(original) || !Digest(current)))
            throw new InvalidDataException("Inconsistent SMB ownership receipt.");
        return new(name, name, path, current, pending.HasValue, creation, original, pending);
    }

    private static bool Digest(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);

    // Reuse the caller's read transaction, including committed WAL frames.
    internal static bool Settled(SqliteCommand check)
    {
        check.CommandText = Select;
        using var rows = check.ExecuteReader();
        while (rows.Read())
            if (Read(rows).ReconciliationRequired) return false;
        return true;
    }

    public async Task<WindowsSmbOwnershipRecord?> GetAsync(string id, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = Select + " WHERE share_id=$id";
        command.Parameters.AddWithValue("$id", id);
        await using var row = await command.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct) ? Read(row) : null;
    }

    public async Task<IReadOnlyDictionary<string, WindowsSmbOwnershipRecord>> ListAsync(CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = Select;
        await using var rows = await command.ExecuteReaderAsync(ct);
        var result = new Dictionary<string, WindowsSmbOwnershipRecord>(StringComparer.Ordinal);
        while (await rows.ReadAsync(ct))
        {
            var record = Read(rows);
            result.Add(record.Id, record);
        }
        return result;
    }

    public async Task<bool> TryReserveCreationAsync(string name, string pathHash, Guid operation, CancellationToken ct)
    {
        if (operation == Guid.Empty || !SmbValidators.ValidCreationName(name) || !Digest(pathHash)) return false;
        await using var connection = await OpenAsync(ct, write: true);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO smb_windows_ownership_ledger(share_id, share_name, path_hash, snapshot_hash,
                reconciliation_required, updated_at, normalized_name, creation_operation, pending_operation)
            VALUES ($name, $name, $path, '', 1, CURRENT_TIMESTAMP, $normalized, $operation, $operation)
            ON CONFLICT DO NOTHING;
            """;
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$normalized", name.ToUpperInvariant());
        command.Parameters.AddWithValue("$path", pathHash);
        command.Parameters.AddWithValue("$operation", operation.ToString("N"));
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<bool> TryBeginChangeAsync(WindowsSmbOwnershipRecord expected, Guid operation, CancellationToken ct)
    {
        if (expected.Id != expected.Name || !SmbValidators.ValidCreationName(expected.Name) ||
            !Digest(expected.PathHash) || !Digest(expected.SnapshotHash) ||
            expected.ReconciliationRequired || expected.PendingOperation != null || !expected.HasCreationReceipt ||
            operation == Guid.Empty || operation == expected.CreationOperation) return false;
        await using var connection = await OpenAsync(ct, write: true);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE smb_windows_ownership_ledger SET reconciliation_required=1, pending_operation=$operation,
                updated_at=CURRENT_TIMESTAMP
            WHERE share_id=$id AND share_name=$name AND normalized_name=$normalized
                AND path_hash=$path AND snapshot_hash=$snapshot
                AND creation_operation=$creation AND creation_snapshot=$original
                AND pending_operation IS NULL AND reconciliation_required=0;
            """;
        command.Parameters.AddWithValue("$operation", operation.ToString("N"));
        command.Parameters.AddWithValue("$id", expected.Id);
        command.Parameters.AddWithValue("$name", expected.Name);
        command.Parameters.AddWithValue("$normalized", expected.Name.ToUpperInvariant());
        command.Parameters.AddWithValue("$path", expected.PathHash);
        command.Parameters.AddWithValue("$snapshot", expected.SnapshotHash);
        command.Parameters.AddWithValue("$creation", expected.CreationOperation!.Value.ToString("N"));
        command.Parameters.AddWithValue("$original", expected.CreationSnapshot!);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public Task<bool> TryReleaseUnsentAsync(WindowsSmbOwnershipRecord reservation, CancellationToken ct) =>
        SettleAsync(reservation, null, ct);

    public Task<bool> TryCompleteAsync(WindowsSmbOwnershipRecord reservation, string fingerprint, CancellationToken ct) =>
        SettleAsync(reservation, fingerprint ?? throw new ArgumentNullException(nameof(fingerprint)), ct);

    private async Task<bool> SettleAsync(WindowsSmbOwnershipRecord reservation, string? fingerprint, CancellationToken ct)
    {
        if (!reservation.ReconciliationRequired || reservation.Id != reservation.Name ||
            !SmbValidators.ValidCreationName(reservation.Name) ||
            reservation.PendingOperation is not Guid operation || operation == Guid.Empty ||
            reservation.CreationOperation is not Guid creation || creation == Guid.Empty ||
            !Digest(reservation.PathHash) || fingerprint != null && !Digest(fingerprint)) return false;
        if (creation == operation
                ? reservation.CreationSnapshot != null || reservation.SnapshotHash != ""
                : !reservation.HasCreationReceipt || !Digest(reservation.SnapshotHash)) return false;
        await using var connection = await OpenAsync(ct, write: true);
        await using var command = connection.CreateCommand();
        // Never delete a creation receipt. Only an empty, unsent name reservation
        // can disappear. A cancelled edit preserves both original hashes.
        const string match = """

            WHERE share_id=$name AND share_name=$name AND normalized_name=$normalized
                AND path_hash=$path AND snapshot_hash=$before
                AND pending_operation=$operation AND reconciliation_required=1
                AND creation_operation=$creation AND creation_snapshot IS $original;
            """;
        command.CommandText = (fingerprint == null && creation == operation
            ? "DELETE FROM smb_windows_ownership_ledger"
            : """
              UPDATE smb_windows_ownership_ledger SET snapshot_hash=$snapshot,
                  creation_snapshot=COALESCE(creation_snapshot, $snapshot), pending_operation=NULL,
                  reconciliation_required=0, updated_at=CURRENT_TIMESTAMP
              """) + match;
        command.Parameters.AddWithValue("$operation", operation.ToString("N"));
        command.Parameters.AddWithValue("$name", reservation.Name);
        command.Parameters.AddWithValue("$normalized", reservation.Name.ToUpperInvariant());
        command.Parameters.AddWithValue("$path", reservation.PathHash);
        command.Parameters.AddWithValue("$before", reservation.SnapshotHash);
        command.Parameters.AddWithValue("$creation", creation.ToString("N"));
        command.Parameters.AddWithValue("$original", (object?)reservation.CreationSnapshot ?? DBNull.Value);
        if (fingerprint != null || creation != operation)
            command.Parameters.AddWithValue("$snapshot", fingerprint ?? reservation.SnapshotHash);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public static string PathHash(string path) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path))));

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct, bool write = false)
    {
        ct.ThrowIfCancellationRequested();
        if (StorageOptions.ResolveProvider(_settings.Provider) != "sqlite" ||
            string.IsNullOrWhiteSpace(_settings.DatabasePath))
            throw new FileServiceReadException(FileServiceProblemCodes.DetectionFailed);

        // HostGlobal migrations exclusively own database creation. Never let observation
        // create an empty ledger or reuse an open handle from a previous installation.
        SqliteConnection? connection = null;
        try
        {
            connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.GetFullPath(_settings.DatabasePath, _root),
                Mode = write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
            await connection.OpenAsync(ct);
            return connection;
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            connection?.Dispose();
            ct.ThrowIfCancellationRequested();
            throw new FileServiceReadException(FileServiceProblemCodes.DetectionFailed);
        }
        catch
        {
            connection?.Dispose();
            throw;
        }
    }
}

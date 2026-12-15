using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.Protocol.FileServices;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.FileServices;

/// <summary>The share ledger stores immutable fingerprints only. <paramref name="SnapshotHash"/> is the
/// SHA-256 of the read-back share snapshot, never the snapshot text itself: both the drift comparison
/// and the Helper's expected-snapshot check hash the live share and compare digests.</summary>
public sealed record WindowsSmbOwnershipRecord(string Id, string Name, string PathHash, string SnapshotHash, bool ReconciliationRequired);
public sealed record WindowsSmbServerSecurityRecord(string SnapshotHash, bool ReconciliationRequired);
public interface IWindowsSmbOwnershipLedger
{
    Task<WindowsSmbOwnershipRecord?> GetAsync(string id, CancellationToken ct);
    Task<IReadOnlyDictionary<string, WindowsSmbOwnershipRecord>> ListAsync(CancellationToken ct);
    Task<bool> TryBeginChangeAsync(WindowsSmbOwnershipRecord expected, CancellationToken ct);
    Task UpsertAsync(WindowsSmbOwnershipRecord record, CancellationToken ct);
    Task RemoveAsync(string id, CancellationToken ct);
    Task<WindowsSmbServerSecurityRecord?> GetServerSecurityAsync(CancellationToken ct);
    Task UpsertServerSecurityAsync(WindowsSmbServerSecurityRecord record, CancellationToken ct);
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

    public async Task<WindowsSmbOwnershipRecord?> GetAsync(string id, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct); await using var command = connection.CreateCommand();
        command.CommandText = "SELECT share_id, share_name, path_hash, snapshot_hash, reconciliation_required FROM smb_windows_ownership_ledger WHERE share_id = $id;"; command.Parameters.AddWithValue("$id", id);
        await using var row = await command.ExecuteReaderAsync(ct); return await row.ReadAsync(ct) ? new WindowsSmbOwnershipRecord(row.GetString(0), row.GetString(1), row.GetString(2), row.GetString(3), row.GetBoolean(4)) : null;
    }
    public async Task<IReadOnlyDictionary<string, WindowsSmbOwnershipRecord>> ListAsync(CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct); await using var command = connection.CreateCommand(); command.CommandText = "SELECT share_id, share_name, path_hash, snapshot_hash, reconciliation_required FROM smb_windows_ownership_ledger;";
        await using var rows = await command.ExecuteReaderAsync(ct); var result = new Dictionary<string, WindowsSmbOwnershipRecord>(StringComparer.Ordinal);
        while (await rows.ReadAsync(ct)) { var record = new WindowsSmbOwnershipRecord(rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetString(3), rows.GetBoolean(4)); result.Add(record.Id, record); }
        return result;
    }
    public async Task<bool> TryBeginChangeAsync(WindowsSmbOwnershipRecord expected, CancellationToken ct)
    {
        if (expected.ReconciliationRequired) return false;
        await using var connection = await OpenAsync(ct, write: true);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE smb_windows_ownership_ledger SET reconciliation_required=1, updated_at=$now
            WHERE share_id=$id AND share_name=$name AND path_hash=$path AND snapshot_hash=$snapshot
                AND reconciliation_required=0;
            """;
        command.Parameters.AddWithValue("$id", expected.Id);
        command.Parameters.AddWithValue("$name", expected.Name);
        command.Parameters.AddWithValue("$path", expected.PathHash);
        command.Parameters.AddWithValue("$snapshot", expected.SnapshotHash);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task UpsertAsync(WindowsSmbOwnershipRecord record, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct, write: true); await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO smb_windows_ownership_ledger(share_id, share_name, path_hash, snapshot_hash, reconciliation_required, updated_at) VALUES($id,$name,$path,$snapshot,$reconcile,$now) ON CONFLICT(share_id) DO UPDATE SET share_name=$name,path_hash=$path,snapshot_hash=$snapshot,reconciliation_required=$reconcile,updated_at=$now;";
        command.Parameters.AddWithValue("$id", record.Id); command.Parameters.AddWithValue("$name", record.Name); command.Parameters.AddWithValue("$path", record.PathHash); command.Parameters.AddWithValue("$snapshot", record.SnapshotHash); command.Parameters.AddWithValue("$reconcile", record.ReconciliationRequired); command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O")); await command.ExecuteNonQueryAsync(ct);
    }
    public async Task RemoveAsync(string id, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct, write: true);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM smb_windows_ownership_ledger WHERE share_id=$id;";
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<WindowsSmbServerSecurityRecord?> GetServerSecurityAsync(CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct); await using var command = connection.CreateCommand();
        command.CommandText = "SELECT snapshot_hash, reconciliation_required FROM smb_windows_server_security_ledger WHERE ledger_id=1;";
        await using var row = await command.ExecuteReaderAsync(ct); return await row.ReadAsync(ct) ? new WindowsSmbServerSecurityRecord(row.GetString(0), row.GetBoolean(1)) : null;
    }
    public async Task UpsertServerSecurityAsync(WindowsSmbServerSecurityRecord record, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct, write: true); await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO smb_windows_server_security_ledger(ledger_id, snapshot_hash, reconciliation_required, updated_at) VALUES(1,$snapshot,$reconcile,$now) ON CONFLICT(ledger_id) DO UPDATE SET snapshot_hash=$snapshot,reconciliation_required=$reconcile,updated_at=$now;";
        command.Parameters.AddWithValue("$snapshot", record.SnapshotHash); command.Parameters.AddWithValue("$reconcile", record.ReconciliationRequired); command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O")); await command.ExecuteNonQueryAsync(ct);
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

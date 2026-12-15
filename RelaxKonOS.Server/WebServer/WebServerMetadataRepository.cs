using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.WebServer;

internal sealed record NginxConfigurationSnapshot(string Id, string ContentHash);

/// <summary>Host-global metadata for detected instances and configuration transactions. Snapshot
/// content is never put in SQLite or audit records; the V1 integration changes only a RelaxKonOS-
/// owned file, so a main-configuration hash is sufficient to detect unsafe external changes.</summary>
internal sealed partial class WebServerMetadataRepository
{
    private readonly string _connectionString;
    private readonly bool _enabled;

    public WebServerMetadataRepository(IHostEnvironment environment, IConfiguration configuration)
    {
        var storage = configuration.GetSection("Storage").Get<StorageOptions>() ?? new StorageOptions();
        _connectionString = $"Data Source={Path.Combine(environment.ContentRootPath, storage.DatabasePath)}";
        _enabled = string.Equals(storage.Provider, "sqlite", StringComparison.OrdinalIgnoreCase);
    }

    internal static CurrentNginxDto ResolveCurrentNginx(string? id, IReadOnlyList<WebServerDto> servers)
    {
        var nginx = servers.Where(server => server.ProviderId == "nginx").ToArray();
        return new CurrentNginxDto(id is null ? nginx.Length == 1 ? nginx[0].Id : null
            : nginx.Any(server => server.Id == id) ? id : null);
    }

    public async Task<string?> ReadCurrentNginxAsync(CancellationToken ct)
    {
        if (!_enabled) throw new InvalidOperationException("Host-global storage is required.");
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT instance_id FROM webserver_current_nginx WHERE selection_id = 1";
        return await command.ExecuteScalarAsync(ct) as string;
    }

    public async Task SelectCurrentNginxAsync(string id, CancellationToken ct)
    {
        if (!_enabled) throw new InvalidOperationException("Host-global storage is required.");
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO webserver_current_nginx(selection_id, instance_id) VALUES(1,$id) ON CONFLICT(selection_id) DO UPDATE SET instance_id=excluded.instance_id";
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task UpsertInstanceAsync(WebServerDto instance, CancellationToken cancellationToken, bool onlyIfChanged = false)
    {
        if (!_enabled) return;
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO webserver_instances(instance_id,provider_id,management_mode,executable_path,configuration_path,detected_at,revision)
            VALUES($id,$provider,$mode,$executable,$configuration,$detected,1)
            ON CONFLICT(instance_id) DO UPDATE SET provider_id=excluded.provider_id,management_mode=excluded.management_mode,
                executable_path=excluded.executable_path,configuration_path=excluded.configuration_path,detected_at=excluded.detected_at,
                revision=webserver_instances.revision+1
            WHERE NOT $onlyIfChanged OR webserver_instances.provider_id IS NOT excluded.provider_id
                OR webserver_instances.management_mode IS NOT excluded.management_mode
                OR webserver_instances.executable_path IS NOT excluded.executable_path
                OR webserver_instances.configuration_path IS NOT excluded.configuration_path;
            """;
        command.Parameters.AddWithValue("$id", instance.Id);
        command.Parameters.AddWithValue("$provider", instance.ProviderId);
        command.Parameters.AddWithValue("$mode", instance.ManagementMode.ToString());
        command.Parameters.AddWithValue("$executable", instance.ExecutablePath);
        command.Parameters.AddWithValue("$configuration", (object?)instance.ConfigurationPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$detected", instance.DetectedAt.ToString("O"));
        command.Parameters.AddWithValue("$onlyIfChanged", onlyIfChanged);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<NginxConfigurationSnapshot?> CreateSnapshotAsync(WebServerDto instance, CancellationToken cancellationToken)
    {
        if (instance.ConfigurationPath is null || !File.Exists(instance.ConfigurationPath)) return null;
        var contentHash = await HashFileAsync(instance.ConfigurationPath, cancellationToken);
        var snapshot = new NginxConfigurationSnapshot(Guid.NewGuid().ToString("D"), contentHash);
        if (!_enabled) return snapshot;
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO webserver_config_snapshots(snapshot_id,instance_id,content_hash,external_modified,recoverable,created_at)
            VALUES($id,$instance,$hash,0,1,$created);
            """;
        command.Parameters.AddWithValue("$id", snapshot.Id);
        command.Parameters.AddWithValue("$instance", instance.Id);
        command.Parameters.AddWithValue("$hash", snapshot.ContentHash);
        command.Parameters.AddWithValue("$created", DateTimeOffset.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
        await using var retention = connection.CreateCommand();
        retention.CommandText = """
            DELETE FROM webserver_config_snapshots
            WHERE instance_id=$instance AND snapshot_id NOT IN (
                SELECT snapshot_id FROM webserver_config_snapshots
                WHERE instance_id=$instance ORDER BY created_at DESC LIMIT 100
            );
            """;
        retention.Parameters.AddWithValue("$instance", instance.Id);
        await retention.ExecuteNonQueryAsync(cancellationToken);
        return snapshot;
    }

    public async Task<bool> IsSnapshotCurrentAsync(string configurationPath, NginxConfigurationSnapshot snapshot, CancellationToken cancellationToken)
    {
        try { return string.Equals(await HashFileAsync(configurationPath, cancellationToken), snapshot.ContentHash, StringComparison.Ordinal); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken)).ToLowerInvariant();
    }
}

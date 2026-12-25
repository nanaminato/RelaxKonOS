using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.Docker;

internal sealed record ContainerChangeRecord(Guid OperationId, string Owner, string Target, string Request,
    ContainerSnapshot Before, DockerContainerChange Change, DateTimeOffset Created, string Phase, DateTimeOffset? Finished)
{
    internal bool Pending => Phase is "dispatching" or "reconcile" or "acknowledged";
    // Engine acceptance is durable evidence, not a successful client receipt until native readback.
    internal bool CanVerify(ContainerSnapshot? after) =>
        Phase == "acknowledged" && Before.Matches(Change) && Before.Verified(Change, after);
    internal DockerContainerReceipt Receipt => new(OperationId, Phase == "acknowledged" ? "reconcile" : Phase, Phase == "verified", Phase switch
    {
        "verified" => "",
        "refused" => "docker.resources.facts_changed",
        _ => "docker.operation_unavailable"
    });

    internal static ContainerChangeRecord Create(DockerReadGrant grant, DockerContainerReview review, ContainerSnapshot before) =>
        new(review.OperationId, ContainerSnapshot.Owner(grant),
            ContainerSnapshot.Hash(new { grant.Scope.HostId, grant.EngineId, before.Id }),
            ContainerSnapshot.Hash(review), before, review.Change, DateTimeOffset.UtcNow, "dispatching", null);
}

// One outstanding operation per daemon/container. Neither an unknown result nor a disconnected
// client is permission to dispatch the command again. The journal is never an inventory source.
internal sealed class ContainerChangeJournal(IConfiguration config, IHostEnvironment host, IDataProtectionProvider protection)
{
    private readonly StorageOptions settings = config.GetSection("Storage").Get<StorageOptions>() ?? new();

    private SqliteConnection Open(bool write)
    {
        if (StorageOptions.ResolveProvider(settings.Provider) != "sqlite")
            throw new DockerReadException("docker.operation_storage_required");
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(settings.DatabasePath, host.ContentRootPath),
            Mode = write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    private IDataProtector Protector(Guid id, string owner) =>
        protection.CreateProtector("RelaxKonOS.Docker.ContainerChange.v1", id.ToString("N"), owner);

    internal async Task<ContainerChangeRecord?> FindAsync(DockerReadGrant grant, Guid id, CancellationToken ct)
    {
        using var db = Open(false);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT owner_hash,target_hash,pending,protected_record FROM docker_container_operations WHERE operation_id=$id";
        command.Parameters.AddWithValue("$id", id.ToString("N"));
        using var row = await command.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return null;
        var owner = ContainerSnapshot.Owner(grant);
        if (row.GetString(0) != owner) throw new UnauthorizedAccessException();
        var record = JsonSerializer.Deserialize<ContainerChangeRecord>(Protector(id, owner).Unprotect((byte[])row[3]));
        if (record == null || record.OperationId != id || record.Owner != owner || record.Target != row.GetString(1) ||
            record.Pending != row.GetBoolean(2) || record.Phase is not ("dispatching" or "reconcile" or "acknowledged" or "verified" or "refused"))
            throw new InvalidDataException();
        return record;
    }

    internal async Task<bool> SaveAsync(ContainerChangeRecord record, CancellationToken ct)
    {
        using var db = Open(true);
        using var command = db.CreateCommand();
        command.CommandText = record.Phase == "dispatching"
            ? """
              INSERT INTO docker_container_operations(operation_id,owner_hash,target_hash,pending,protected_record)
              VALUES ($id,$owner,$target,$pending,$data) ON CONFLICT DO NOTHING
              """
            : """
              UPDATE docker_container_operations SET pending=$pending,protected_record=$data
              WHERE operation_id=$id AND owner_hash=$owner AND target_hash=$target AND pending=1
              """;
        command.Parameters.AddWithValue("$id", record.OperationId.ToString("N"));
        command.Parameters.AddWithValue("$owner", record.Owner);
        command.Parameters.AddWithValue("$target", record.Target);
        command.Parameters.AddWithValue("$pending", record.Pending);
        command.Parameters.AddWithValue("$data", Protector(record.OperationId, record.Owner)
            .Protect(JsonSerializer.SerializeToUtf8Bytes(record)));
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }
}

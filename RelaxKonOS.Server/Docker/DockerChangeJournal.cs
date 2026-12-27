using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.Docker;

internal sealed record DockerChangeRecord<TChange, TSnapshot>(Guid OperationId, string Owner, string Target, string Request,
    TSnapshot Before, TChange Change, DateTimeOffset Created, string Phase, DateTimeOffset? Finished, string? CreatedId = null)
    where TChange : class
    where TSnapshot : class, IDockerChangeSnapshot<TChange, TSnapshot>
{
    public DockerProcessStamp? DispatchProcess { get; init; }
    internal string? CreationTarget { get; init; }
    public DockerResolution? Resolution { get; init; }
    internal bool RequiresResolution => Phase is "dispatching" or "reconcile";
    internal bool Pending => Phase is "dispatching" or "reconcile" or "acknowledged";
    // Engine acceptance is durable evidence, not a successful client receipt until native readback.
    internal bool CanVerify(TSnapshot? after) =>
        Phase == "acknowledged" && Before.Matches(Change) && Before.Verified(Change, after) &&
        (Before is not DockerProxySnapshot || after is DockerProxySnapshot proxy && CreatedId == proxy.Preference) &&
        (Before is not DockerEngineSnapshot || CreatedId != null && CreatedId == after?.Revision) &&
        (after is not ImageBuildSnapshot built || CreatedId == built.ImageId) &&
        (Before is not ImageImportSnapshot || CreatedId == Before.Id) &&
        (after is not ImagePullSnapshot image || image.HasDigest(CreatedId)) &&
        (TSnapshot.Accepted(Change) != System.Net.HttpStatusCode.Created ||
         CreatedId is { Length: > 0 } && CreatedId == after?.Id);
    internal DockerChangeReceipt Receipt => new(OperationId, Phase == "acknowledged" ? "reconcile" : Phase, Phase == "verified", Phase switch
    {
        "verified" => "",
        "resolved" => "docker.current_state_accepted",
        "refused" when Before is ImagePullSnapshot => "docker.image_pull_refused",
        "refused" => "docker.resources.facts_changed",
        _ => "docker.operation_unavailable"
    });

    internal static DockerChangeRecord<TChange, TSnapshot> Create(DockerReadGrant grant, DockerChangeReview<TChange> review, TSnapshot before) =>
        new(review.OperationId, DockerChangeProof<TChange>.Owner(grant),
            DockerChangeProof<TChange>.Hash(new { grant.Scope.HostId, grant.EngineId, Id = before is VolumeSnapshot volume ? volume.Name : before.Id }),
            DockerChangeProof<TChange>.Hash(review), before,
            review.Change switch
            {
                DockerContainerCreateRequest draft => (TChange)(object)ContainerCreationSnapshot.Evidence(draft),
                DockerProxyChange proxy => (TChange)(object)DockerProxySnapshot.Evidence(proxy),
                DockerImageBuild build => (TChange)(object)(build with { ContentBase64 = "" }),
                DockerImageImport import => (TChange)(object)(import with { ContentBase64 = "" }),
                _ => review.Change
            }, DateTimeOffset.UtcNow, "dispatching", null)
        {
            // Do not mutate resources whose creation is awaiting Engine verification.
            CreationTarget = before switch
            {
                NetworkSnapshot network => DockerChangeProof<TChange>.Hash(new { grant.Scope.HostId, grant.EngineId, Id = network.Name }),
                ContainerSnapshot container => DockerChangeProof<TChange>.Hash(new { grant.Scope.HostId, grant.EngineId, Id = container.Name }),
                _ => null
            }
        };
}

// One outstanding operation per daemon/resource. Neither an unknown result nor a disconnected
// client is permission to dispatch the command again. The journal is never an inventory source.
internal sealed class DockerChangeJournal<TChange, TSnapshot>(IConfiguration config, IHostEnvironment host, IDataProtectionProvider protection)
    where TChange : class
    where TSnapshot : class, IDockerChangeSnapshot<TChange, TSnapshot>
{
    // The resource kind is defined by the registered server type, never by request data.
    internal static string Resource => char.ToUpperInvariant(TSnapshot.Kind[0]) + TSnapshot.Kind[1..];
    private static readonly string Table = $"docker_{TSnapshot.Kind}_operations";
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
        protection.CreateProtector($"RelaxKonOS.Docker.{Resource}Change.v1", id.ToString("N"), owner);

    internal async Task<DockerChangeRecord<TChange, TSnapshot>?> FindAsync(DockerReadGrant grant, Guid id, CancellationToken ct)
    {
        using var db = Open(false);
        using var command = db.CreateCommand();
        command.CommandText = $"SELECT owner_hash,target_hash,pending,protected_record FROM {Table} WHERE operation_id=$id";
        command.Parameters.AddWithValue("$id", id.ToString("N"));
        using var row = await command.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct) ? Read(row, grant, id) : null;
    }

    private DockerChangeRecord<TChange, TSnapshot> Read(SqliteDataReader row, DockerReadGrant grant, Guid id)
    {
        var owner = DockerChangeProof<TChange>.Owner(grant);
        if (row.GetString(0) != owner) throw new UnauthorizedAccessException();
        var record = JsonSerializer.Deserialize<DockerChangeRecord<TChange, TSnapshot>>(Protector(id, owner).Unprotect((byte[])row[3]));
        if (record == null || record.OperationId != id || record.Owner != owner || record.Target != row.GetString(1) ||
            record.Pending != row.GetBoolean(2) || record.Phase is not ("dispatching" or "reconcile" or "acknowledged" or "verified" or "refused" or "resolved") ||
            (record.Phase == "resolved") != (record.Resolution != null) ||
            record.Resolution is { } resolution && (resolution.Target != new DockerResolutionTarget(TSnapshot.Kind, id) ||
                resolution.BeforeRevision != record.Before.Revision || record.Finished == null ||
                resolution.Effect is not ("expected" or "unchanged" or "diverged")))
            throw new InvalidDataException();
        return record;
    }

    internal async Task<List<DockerResolutionTarget>> UnconfirmedAsync(DockerReadGrant grant, CancellationToken ct)
    {
        using var db = Open(false);
        using var command = db.CreateCommand();
        command.CommandText = $"SELECT owner_hash,target_hash,pending,protected_record,operation_id FROM {Table} WHERE pending=1 AND owner_hash=$owner ORDER BY operation_id";
        command.Parameters.AddWithValue("$owner", DockerChangeProof<TChange>.Owner(grant));
        var targets = new List<DockerResolutionTarget>();
        using var rows = await command.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct))
        {
            var id = Guid.ParseExact(rows.GetString(4), "N");
            if (Read(rows, grant, id).RequiresResolution)
                targets.Add(new(TSnapshot.Kind, id));
        }
        return targets;
    }

    internal async Task<bool> SaveAsync(DockerChangeRecord<TChange, TSnapshot> record, CancellationToken ct)
    {
        using var db = Open(true);
        using var command = db.CreateCommand();
        const string protectCreation = """
            WHERE NOT EXISTS (SELECT 1 FROM docker_network_creation_operations
                              WHERE target_hash=$creation AND pending=1)
            """;
        var guard = "";
        if (record.Phase == "dispatching" && record.CreationTarget != null)
        {
            guard = record.Before is ContainerSnapshot
                ? "WHERE NOT EXISTS (SELECT 1 FROM docker_container_creation_operations WHERE target_hash=$creation AND pending=1)"
                : protectCreation;
            command.Parameters.AddWithValue("$creation", record.CreationTarget);
        }
        // Removal reserves an ID, but pulling a tag can change which ID it names. Exclude
        // concurrent opposite operations even when the tag has not been assigned an ID yet.
        if (record.Phase == "dispatching" && record.Before is ImagePullSnapshot)
            guard = "WHERE NOT EXISTS (SELECT 1 FROM docker_image_operations WHERE pending=1) " +
                "AND NOT EXISTS (SELECT 1 FROM docker_image_import_operations WHERE pending=1)";
        if (record.Phase == "dispatching" && record.Before is ImageSnapshot)
            guard = "WHERE NOT EXISTS (SELECT 1 FROM docker_image_pull_operations WHERE pending=1) " +
                "AND NOT EXISTS (SELECT 1 FROM docker_image_import_operations WHERE pending=1 AND target_hash=$target)";
        if (record.Phase == "dispatching" && record.Before is ImageImportSnapshot)
            guard = "WHERE NOT EXISTS (SELECT 1 FROM docker_image_pull_operations WHERE pending=1) " +
                "AND NOT EXISTS (SELECT 1 FROM docker_image_operations WHERE pending=1 AND target_hash=$target)";
        // The output ID does not exist at review. A removal, pull or import could
        // change either the base or the output while a build awaits verification.
        if (record.Phase == "dispatching" && record.Before is ImageBuildSnapshot)
            guard = "WHERE NOT EXISTS (SELECT 1 FROM docker_image_operations WHERE pending=1) " +
                "AND NOT EXISTS (SELECT 1 FROM docker_image_pull_operations WHERE pending=1) " +
                "AND NOT EXISTS (SELECT 1 FROM docker_image_import_operations WHERE pending=1)";
        if (record.Phase == "dispatching" && record.Before is ImageSnapshot or ImagePullSnapshot or ImageImportSnapshot)
            guard += " AND NOT EXISTS (SELECT 1 FROM docker_image_build_operations WHERE pending=1)";
        // Reserve the daemon and any reviewed resource in mutually exclusive SQLite statements.
        // The lock persists across Core restarts while the result remains uncertain.
        if (record.Phase == "dispatching")
            guard += (guard.Length == 0 ? "WHERE " : " AND ") +
                (TSnapshot.Kind is "engine" or "proxy" ? PurgeSafety.NoPendingDocker : PurgeSafety.NoPendingEngine);
        command.CommandText = record.Phase == "dispatching"
            ? $"""
              INSERT INTO {Table}(operation_id,owner_hash,target_hash,pending,protected_record)
              SELECT $id,$owner,$target,$pending,$data {guard} ON CONFLICT DO NOTHING
              """
            : $"""
              UPDATE {Table} SET pending=$pending,protected_record=$data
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

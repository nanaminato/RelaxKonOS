using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.Docker;

internal enum ComposePhase { Prepared, Dispatching, Unconfirmed, Verified, NotDispatched, CompletionRecorded }
internal sealed record ComposeTransition(ComposePhase Phase, DateTimeOffset At);
internal sealed record ComposeReceipt(Guid OperationId, ComposePhase Phase, DateTimeOffset UpdatedAt);
internal sealed record ComposeEntry(Guid Id, Guid HostRun, string Owner, string Engine, string Request, string Project,
    string Fingerprint, ComposeServiceImpact[] Impacts, ComposeTransition[] History, ComposeCompletion? Completion)
{
    internal ComposePhase Phase => History[^1].Phase;
    internal bool Pending => Phase is ComposePhase.Prepared or ComposePhase.Dispatching or ComposePhase.CompletionRecorded or ComposePhase.Unconfirmed;
    internal ComposeReceipt Receipt => new(Id, Phase, History[^1].At);
}

// Independent of discovery. The protected transition history is the audit trail for this operation.
// No source bytes, grant tokens, command output or reusable credentials are persisted.
internal sealed class ComposeDeploymentJournal(IConfiguration config, IHostEnvironment host,
    IDataProtectionProvider protection, TimeProvider clock)
{
    internal static readonly Guid HostRun = Guid.NewGuid();
    private readonly StorageOptions settings = config.GetSection("Storage").Get<StorageOptions>() ?? new();

    private SqliteConnection Open(bool write)
    {
        if (StorageOptions.ResolveProvider(settings.Provider) != "sqlite")
            throw new DockerReadException("docker.operation_storage_required");
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(settings.DatabasePath, host.ContentRootPath),
            Mode = write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    private static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private static string Owner(DockerReadGrant grant)
    {
        var s = grant.Scope;
        if (s.Policy != ObservationPolicy.Docker || s.SubjectId == Guid.Empty || grant.Generation == Guid.Empty ||
            string.IsNullOrWhiteSpace(grant.EngineId) || string.IsNullOrWhiteSpace(grant.Endpoint))
            throw new UnauthorizedAccessException();
        return Hash(new { s.HostId, s.SubjectId, s.WorkspaceId, s.DeviceId, s.AppId, grant.Endpoint, grant.EngineId });
    }

    // Endpoint aliases of one daemon must contend for the same slot.
    private static string Engine(DockerReadGrant grant) => Hash(new { grant.Scope.HostId, grant.EngineId });
    private IDataProtector Protector(Guid id, string owner) =>
        protection.CreateProtector("RelaxKonOS.Docker.Compose.Operation.v1", id.ToString("N"), owner);

    internal async Task<ComposeEntry?> FindAsync(DockerReadGrant grant, Guid id, ComposeDeployIntent? intent, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var owner = Owner(grant);
        using var db = Open(false);
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT owner_hash, engine_hash, pending, generation, protected_record, request_hash
            FROM docker_compose_operations WHERE operation_id=$id
            """;
        command.Parameters.AddWithValue("$id", id.ToString("N"));
        await using var row = await command.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return null;
        if (row.GetString(0) != owner) throw new UnauthorizedAccessException();
        var bytes = Protector(id, owner).Unprotect((byte[])row[4]);
        var entry = JsonSerializer.Deserialize<ComposeEntry>(bytes) ?? throw new InvalidDataException();
        if (entry.Id != id || entry.HostRun == Guid.Empty || entry.Request != row.GetString(5) ||
            entry.Owner != owner || entry.Engine != Engine(grant) || entry.Engine != row.GetString(1) ||
            entry.History is not { Length: > 0 } || entry.History.Length - 1 != row.GetInt64(3) ||
            entry.Pending != row.GetBoolean(2) ||
            (entry.Completion != null) != entry.History.Any(h => h.Phase == ComposePhase.CompletionRecorded) ||
            entry.Completion != null && !entry.Completion.Matches(grant, entry) ||
            entry.Phase == ComposePhase.Verified && entry.Completion == null) throw new InvalidDataException();
        if (intent != null && entry.Request != Hash(intent)) throw new DockerReadException("docker.operation_conflict");
        return entry;
    }

    internal async Task<(ComposeEntry Entry, bool Created)> ReserveAsync(DockerReadGrant grant, Guid id,
        ComposeDeployIntent intent, VerifiedComposeCandidate candidate, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (id == Guid.Empty || candidate.ExpiresAt <= clock.GetUtcNow()) throw new DockerReadException("docker.source_conflict");
        var entry = new ComposeEntry(id, HostRun, Owner(grant), Engine(grant), Hash(intent), candidate.Project,
            candidate.Fingerprint, candidate.Impacts.ToArray(), [new(ComposePhase.Prepared, clock.GetUtcNow())], null);
        if (await SaveAsync(entry, ct)) return (entry, true);
        var existing = await FindAsync(grant, id, intent, ct);
        if (existing != null) return (existing, false);
        using var db = Open(false);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM docker_compose_operations WHERE request_hash=$request)";
        command.Parameters.AddWithValue("$request", entry.Request);
        throw new DockerReadException(Convert.ToBoolean(await command.ExecuteScalarAsync(ct))
            ? "docker.operation_conflict" : "docker.engine_busy");
    }

    internal async Task<ComposeEntry> RecordCompletionAsync(DockerReadGrant grant, ComposeEntry prior,
        ComposeCompletion completion, CancellationToken ct)
    {
        if (prior.Phase != ComposePhase.Dispatching || prior.Completion != null ||
            prior.Owner != Owner(grant) || prior.Engine != Engine(grant) || !completion.Matches(grant, prior))
            throw new DockerReadException("docker.completion_unverified");
        var entry = prior with
        {
            Completion = completion with { Members = completion.Members.ToArray() },
            History = [.. prior.History, new(ComposePhase.CompletionRecorded, clock.GetUtcNow())]
        };
        if (!await SaveAsync(entry, ct)) throw new DockerReadException("docker.operation_conflict");
        return entry;
    }

    internal async Task<ComposeEntry> AdvanceAsync(ComposeEntry prior, ComposePhase next, CancellationToken ct)
    {
        if ((prior.Phase, next) is not ((ComposePhase.Prepared, ComposePhase.NotDispatched or ComposePhase.Dispatching)
            or (ComposePhase.Dispatching, ComposePhase.Unconfirmed)
            or (ComposePhase.CompletionRecorded, ComposePhase.Unconfirmed or ComposePhase.Verified)
            or (ComposePhase.Unconfirmed, ComposePhase.Verified)) ||
            next == ComposePhase.Verified && prior.Completion == null) throw new InvalidOperationException();
        var entry = prior with { History = [.. prior.History, new(next, clock.GetUtcNow())] };
        if (!await SaveAsync(entry, ct)) throw new DockerReadException("docker.operation_conflict");
        return entry;
    }

    private async Task<bool> SaveAsync(ComposeEntry entry, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var generation = entry.History.Length - 1;
        var bytes = Protector(entry.Id, entry.Owner).Protect(JsonSerializer.SerializeToUtf8Bytes(entry));
        using var db = Open(true);
        using var command = db.CreateCommand();
        command.CommandText = generation == 0
            ? """
              INSERT INTO docker_compose_operations(operation_id,owner_hash,engine_hash,request_hash,pending,generation,protected_record)
              VALUES ($id,$owner,$engine,$request,$pending,$generation,$record) ON CONFLICT DO NOTHING
              """
            : """
              UPDATE docker_compose_operations SET pending=$pending, generation=$generation, protected_record=$record
              WHERE operation_id=$id AND owner_hash=$owner AND engine_hash=$engine AND request_hash=$request AND pending=1 AND generation=$generation-1
              """;
        command.Parameters.AddWithValue("$id", entry.Id.ToString("N"));
        command.Parameters.AddWithValue("$owner", entry.Owner);
        command.Parameters.AddWithValue("$engine", entry.Engine);
        command.Parameters.AddWithValue("$request", entry.Request);
        command.Parameters.AddWithValue("$pending", entry.Pending);
        command.Parameters.AddWithValue("$generation", generation);
        command.Parameters.AddWithValue("$record", bytes);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }
}

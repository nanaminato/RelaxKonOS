using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.FileServices;

internal enum ShareReservation { Accepted, Replay, Conflict, Busy }

// The minimal before-image is protected with the host key ring; it is never part of the HTTP receipt.
internal sealed record PriorShareGrant(string Sid, FileShareAccess? Access);
internal sealed record ShareRecovery(string Provider, string Name, string? Description, bool? ReadOnly,
    string BeforeRevision, string ExpectedAfterDigest, IReadOnlyList<PriorShareGrant>? PriorGrants = null, bool Creating = false,
    string? CreationPathHash = null);
internal sealed record ShareJournalEntry(Guid HostRun, string Owner, string Target, string IntentDigest, long Generation,
    ShareRecovery? Recovery, ShareChangeResult Result)
{
    // Local compare-and-swap token. Never include it in the encrypted payload or HTTP receipt.
    [System.Text.Json.Serialization.JsonIgnore]
    internal string ProtectedRecord { get; init; } = "";

    // The terminal record retains only an authenticated link to the original
    // creation. No before-image or mutable current fingerprint is retained.
    public string? CreationProof { get; init; }

    internal bool Pending => Result.Stage is ShareOperationStage.Prepared or ShareOperationStage.Dispatching
        or ShareOperationStage.NativeCommitted or ShareOperationStage.Unknown or ShareOperationStage.ReconciliationRequired;
}

internal sealed class ShareOperationJournal(IConfiguration configuration, IHostEnvironment environment, IDataProtectionProvider keys)
{
    private readonly Guid _hostRun = Guid.NewGuid();
    private readonly StorageOptions _settings = configuration.GetSection("Storage").Get<StorageOptions>() ?? new();

    private SqliteConnection Open(bool write = false)
    {
        if (StorageOptions.ResolveProvider(_settings.Provider) != "sqlite") throw new InvalidOperationException("Durable SMB storage required.");
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(_settings.DatabasePath, environment.ContentRootPath),
            Mode = write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    private static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    private static string Owner(ObservationScope scope) => Hash(new
    {
        scope.HostId, scope.SubjectId, scope.WorkspaceId, scope.DeviceId, scope.AppId
    });

    private IDataProtector Protector(Guid id, string owner) =>
        keys.CreateProtector("RelaxKonOS.Smb.Operation.v1", id.ToString("N"), owner);

    internal static string PatchDigest(ShareChangeIntent intent, string reviewId) => Hash(new { intent, reviewId });

    internal static string PermissionDigest(string shareRef, ApplySharePermissions request) =>
        Hash(new { Domain = "smb-permissions-1", shareRef, request.Intent, request.ReviewId });

    internal Task<(ShareReservation Status, ShareJournalEntry? Entry)> ReserveAsync(ObservationScope scope,
        Guid operationId, ShareChangeIntent intent, string reviewId, ShareRecovery recovery, CancellationToken ct)
    {
        if (!intent.ValidShape() || string.IsNullOrWhiteSpace(reviewId)) throw new ArgumentException();
        return ReserveReviewedAsync(scope, operationId, PatchDigest(intent, reviewId), recovery, ct);
    }

    internal async Task<(ShareReservation Status, ShareJournalEntry? Entry)> ReserveReviewedAsync(ObservationScope scope,
        Guid operationId, string digest, ShareRecovery recovery, CancellationToken ct)
    {
        if (operationId == Guid.Empty || string.IsNullOrWhiteSpace(digest)
            || string.IsNullOrWhiteSpace(recovery.Name) || string.IsNullOrWhiteSpace(recovery.BeforeRevision)
            || string.IsNullOrWhiteSpace(recovery.ExpectedAfterDigest)) throw new ArgumentException();
        var owner = Owner(scope);
        var target = Hash(new { scope.HostId, recovery.Provider, Name = recovery.Name.ToUpperInvariant() });
        var entry = new ShareJournalEntry(_hostRun, owner, target, digest, 0, recovery,
            new(operationId, ShareOperationStage.Prepared, false, ShareRecordState.Pending, ShareRecordState.Pending,
                ShareVerificationState.Pending, true));
        await using var connection = Open(write: true);
        await using var transaction = connection.BeginTransaction();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO smb_share_operations(operation_id, owner_hash, target_hash, pending, generation, protected_record)
            VALUES ($id, $owner, $target, 1, 0, $record) ON CONFLICT DO NOTHING;
            """;
        entry = Bind(command, entry);
        if (await command.ExecuteNonQueryAsync(ct) == 1)
        {
            // A cleared plaintext flag can bypass the partial unique index. Hold
            // the write transaction until all older claims on this target agree
            // with their sealed receipts, including claims from other actors.
            command.CommandText = """
                SELECT target_hash, pending, generation, protected_record, operation_id, owner_hash
                FROM smb_share_operations NOT INDEXED WHERE target_hash=$target AND operation_id<>$id
                """;
            await using (var rows = await command.ExecuteReaderAsync(ct))
            {
                while (await rows.ReadAsync(ct))
                {
                    if (rows[5] is not string priorOwner || Decode(rows, OperationId(rows), priorOwner).Pending)
                        throw new InvalidDataException();
                }
            }
            ct.ThrowIfCancellationRequested();
            transaction.Commit();
            return (ShareReservation.Accepted, entry);
        }
        transaction.Rollback();
        command.Transaction = null;
        var existing = await FindAsync(scope, operationId, ct);
        if (existing != null)
            return existing.IntentDigest == digest && existing.Target == target
                ? (ShareReservation.Replay, existing) : (ShareReservation.Conflict, null);
        // Never return another actor's receipt.
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM smb_share_operations WHERE operation_id=$id)";
        return (Convert.ToInt64(await command.ExecuteScalarAsync(ct)) == 1 ? ShareReservation.Conflict : ShareReservation.Busy, null);
    }

    internal async Task<IReadOnlyList<Guid>> PendingAsync(ObservationScope scope, Guid? after, CancellationToken ct)
    {
        var owner = Owner(scope);
        await using var connection = Open();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT target_hash, pending, generation, protected_record, operation_id FROM smb_share_operations
            WHERE owner_hash=$owner AND operation_id > $after
            ORDER BY operation_id;
            """;
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$after", after?.ToString("N") ?? "");
        await using var row = await command.ExecuteReaderAsync(ct);
        var ids = new List<Guid>();
        // Filter only after authentication. A damaged index flag must never
        // hide a pending recovery or count a terminal receipt towards the page.
        while (ids.Count < 32 && await row.ReadAsync(ct))
        {
            var entry = Decode(row, OperationId(row), owner);
            if (entry.Pending) ids.Add(entry.Result.OperationId);
        }
        return ids;
    }

    private static Guid OperationId(SqliteDataReader row) =>
        row[4] is string value && Guid.TryParseExact(value, "N", out var id) &&
        id != Guid.Empty && value == id.ToString("N") ? id : throw new InvalidDataException();

    internal async Task<ShareJournalEntry?> FindAsync(ObservationScope scope, Guid id, CancellationToken ct)
    {
        var owner = Owner(scope);
        await using var connection = Open();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT target_hash, pending, generation, protected_record FROM smb_share_operations
            WHERE operation_id=$id AND owner_hash=$owner;
            """;
        command.Parameters.AddWithValue("$id", id.ToString("N"));
        command.Parameters.AddWithValue("$owner", owner);
        await using var row = await command.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return null;
        return Decode(row, id, owner);
    }

    private static string CreationDigest(string name, string pathHash, string fingerprint) =>
        Hash(new { Domain = "windows.netshare.creation", name, pathHash, fingerprint });

    internal void RequireCreation(SqliteDataReader row, WindowsSmbOwnershipRecord record, int offset)
    {
        if (record.CreationOperation is not { } id || record.CreationSnapshot is not { } original ||
            row[offset + 4] is not string owner) throw new InvalidDataException();
        try
        {
            var entry = Decode(row, id, owner, offset);
            if (entry.Recovery != null || entry.Result is not
                { Stage: ShareOperationStage.ConfigurationOnly, NativeCommitted: true,
                  LedgerState: ShareRecordState.Recorded, AuditState: ShareRecordState.Recorded,
                  VerificationState: ShareVerificationState.ConfigurationOnly } ||
                entry.CreationProof != CreationDigest(record.Name, record.PathHash, original))
                throw new InvalidDataException("SMB creation evidence mismatch.");
        }
        catch (Exception error) when (error is CryptographicException or JsonException)
        {
            throw new InvalidDataException("SMB creation evidence unavailable.", error);
        }
    }

    private ShareJournalEntry Decode(SqliteDataReader row, Guid id, string owner, int offset = 0)
    {
        if (row[offset + 3] is not byte[] ciphertext || row[offset] is not string target ||
            row[offset + 1] is not long pending || row[offset + 2] is not long generation) throw new InvalidDataException();
        var sealedEntry = ciphertext;
        if (pending == 0)
        {
            if (!ValidCompletion(id, owner, target, generation, ciphertext)) throw new InvalidDataException();
            sealedEntry = ciphertext[SHA256.HashSizeInBytes..];
        }
        var bytes = Protector(id, owner).Unprotect(sealedEntry);
        var entry = JsonSerializer.Deserialize<ShareJournalEntry>(bytes);
        if (entry?.Result == null || entry.HostRun == Guid.Empty || entry.Owner != owner || entry.Result.OperationId != id || entry.Target != target
            || pending != (entry.Pending ? 1L : 0L) || entry.Generation != generation) throw new InvalidDataException();
        return entry with { ProtectedRecord = Convert.ToBase64String(ciphertext) };
    }

    internal async Task<ShareJournalEntry> AdvanceAsync(ShareJournalEntry prior, ShareChangeResult result, CancellationToken ct)
    {
        if (prior.HostRun != _hostRun || result.RecoveryObservation != ShareRecoveryObservation.None ||
            prior.Result.OperationId != result.OperationId || !Transition(prior.Result, result))
            throw new InvalidOperationException("Invalid SMB operation transition.");
        var next = prior with { Generation = checked(prior.Generation + 1), Result = result };
        if (!next.Pending)
        {
            var proof = prior.Recovery is { Creating: true, Provider: "windows.netshare", CreationPathHash: { } path } creation &&
                result.Stage == ShareOperationStage.ConfigurationOnly
                ? CreationDigest(creation.Name, path, creation.ExpectedAfterDigest) : null;
            next = next with { Recovery = null, CreationProof = proof };
        }
        await using var connection = Open(write: true);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE smb_share_operations SET pending=$pending, generation=generation+1, protected_record=$record
            WHERE operation_id=$id AND owner_hash=$owner AND target_hash=$target AND generation=$prior AND pending=1
                AND protected_record=$previous;
            """;
        next = Bind(command, next);
        command.Parameters.AddWithValue("$previous", Convert.FromBase64String(prior.ProtectedRecord));
        command.Parameters.AddWithValue("$pending", next.Pending);
        command.Parameters.AddWithValue("$prior", prior.Generation);
        if (await command.ExecuteNonQueryAsync(ct) != 1) throw new InvalidOperationException("Stale SMB operation.");
        return next;
    }

    // A previous host cannot still be awaited by this process. Compare evidence only; a
    // matching snapshot does not prove who wrote it, so never resume, unlock or retry here.
    internal async Task<ShareChangeResult> DescribeAsync(ShareJournalEntry entry,
        Func<CancellationToken, Task<Observation<FileShareItem>>> observe, CancellationToken ct)
    {
        if (entry.HostRun == _hostRun || !entry.Pending) return entry.Result;
        var match = ShareRecoveryObservation.Unavailable;
        if (entry.Recovery is { } recovery)
        {
            try { match = Compare(recovery, await observe(ct)); }
            catch (Exception error) when (error is FileServiceReadException or IOException or UnauthorizedAccessException
                or SqliteException or TimeoutException) { ct.ThrowIfCancellationRequested(); }
        }
        return entry.Result with
        {
            Stage = entry.Result.NativeCommitted == null ? ShareOperationStage.Unknown : ShareOperationStage.ReconciliationRequired,
            VerificationState = ShareVerificationState.Unknown,
            RecoveryObservation = match,
            Reobserve = true
        };
    }

    internal static ShareRecoveryObservation Compare(ShareRecovery recovery, Observation<FileShareItem> inventory)
    {
        if (inventory.Summary.Outcome != ObservationOutcome.Complete &&
            !(recovery.Provider == "samba.disk" && ShareReviewCoverage.CoversSambaDiskProperties(inventory.Summary)))
            return ShareRecoveryObservation.Unavailable;
        var matches = inventory.Items.Where(x => x.Resource.ProviderId == recovery.Provider &&
            string.Equals(x.Resource.Value.Name, recovery.Name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (matches.Length == 0)
            return inventory.Summary.Outcome == ObservationOutcome.Complete && inventory.Summary.Sources.Any(x => x.SourceId == recovery.Provider)
                ? ShareRecoveryObservation.Missing : ShareRecoveryObservation.Unavailable;
        if (matches.Length != 1 || matches[0].Resource.Revision is not { Length: > 0 } revision)
            return ShareRecoveryObservation.Unavailable;
        if (matches[0].Resource.Value.Name != recovery.Name) return ShareRecoveryObservation.Different;
        if (!recovery.Creating && revision == recovery.BeforeRevision) return ShareRecoveryObservation.Before;
        return revision == recovery.ExpectedAfterDigest
            ? ShareRecoveryObservation.ExpectedAfter : ShareRecoveryObservation.Different;
    }

    // Only terminal transitions produce this checksum. Offline maintenance
    // has no service key ring, so this detects damage, not malicious rewrites.
    // The live reader additionally authenticates and checks the sealed entry.
    private static byte[] CompletionDigest(Guid id, string owner, string target, long generation, ReadOnlySpan<byte> sealedEntry)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new { id, owner, target, generation }));
        hash.AppendData(sealedEntry);
        return hash.GetHashAndReset();
    }

    private static bool ValidCompletion(Guid id, string owner, string target, long generation, byte[] record) =>
        id != Guid.Empty && generation is >= 1 and <= 3 &&
        owner.Length == 64 && owner.All(char.IsAsciiHexDigitUpper) &&
        target.Length == 64 && target.All(char.IsAsciiHexDigitUpper) &&
        record.Length > SHA256.HashSizeInBytes &&
        record.AsSpan(0, SHA256.HashSizeInBytes).SequenceEqual(
            CompletionDigest(id, owner, target, generation, record.AsSpan(SHA256.HashSizeInBytes)));

    internal static bool Settled(SqliteCommand command)
    {
        command.CommandText = """
            SELECT target_hash, pending, generation, protected_record, operation_id, owner_hash,
                   length(CAST(operation_id AS BLOB)), length(CAST(owner_hash AS BLOB)), length(CAST(target_hash AS BLOB))
            FROM smb_share_operations NOT INDEXED
            """;
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            if (rows[1] is not 0L || rows[6] is not 32L || rows[7] is not 64L || rows[8] is not 64L ||
                rows[4] is not string text || !Guid.TryParseExact(text, "N", out var id) || text != id.ToString("N") ||
                rows[5] is not string owner || rows[0] is not string target || rows[2] is not long generation ||
                rows[3] is not byte[] record || !ValidCompletion(id, owner, target, generation, record)) return false;
        }
        return true;
    }

    private ShareJournalEntry Bind(SqliteCommand command, ShareJournalEntry entry)
    {
        var id = entry.Result.OperationId;
        var bytes = Protector(id, entry.Owner).Protect(JsonSerializer.SerializeToUtf8Bytes(entry));
        if (!entry.Pending)
            bytes = [.. CompletionDigest(id, entry.Owner, entry.Target, entry.Generation, bytes), .. bytes];
        command.Parameters.AddWithValue("$id", id.ToString("N"));
        command.Parameters.AddWithValue("$owner", entry.Owner);
        command.Parameters.AddWithValue("$target", entry.Target);
        command.Parameters.AddWithValue("$record", bytes);
        return entry with { ProtectedRecord = Convert.ToBase64String(bytes) };
    }

    private static bool Transition(ShareChangeResult before, ShareChangeResult after)
    {
        if (!after.Reobserve || before.NativeCommitted == true && after.NativeCommitted != true) return false;
        var recorded = after.AuditState == ShareRecordState.Recorded &&
            after.LedgerState is ShareRecordState.Recorded or ShareRecordState.NotRequired;
        return (before.Stage, after.Stage) switch
        {
            (ShareOperationStage.Prepared, ShareOperationStage.Dispatching) => after.NativeCommitted == null,
            (ShareOperationStage.Prepared or ShareOperationStage.Dispatching, ShareOperationStage.Conflict or ShareOperationStage.Rejected)
                => after.NativeCommitted == false && recorded,
            (ShareOperationStage.Dispatching, ShareOperationStage.Unknown) => after.NativeCommitted == null,
            (ShareOperationStage.Dispatching, ShareOperationStage.NativeCommitted) => after.NativeCommitted == true,
            (ShareOperationStage.NativeCommitted, ShareOperationStage.Verified) =>
                recorded && after.VerificationState == ShareVerificationState.Verified,
            (ShareOperationStage.NativeCommitted, ShareOperationStage.ConfigurationOnly) =>
                recorded && after.VerificationState == ShareVerificationState.ConfigurationOnly,
            (ShareOperationStage.NativeCommitted, ShareOperationStage.Compensated) =>
                recorded && after.VerificationState == ShareVerificationState.Verified,
            (ShareOperationStage.Dispatching or ShareOperationStage.NativeCommitted or ShareOperationStage.Unknown,
                ShareOperationStage.ReconciliationRequired) => true,
            _ => false
        };
    }
}

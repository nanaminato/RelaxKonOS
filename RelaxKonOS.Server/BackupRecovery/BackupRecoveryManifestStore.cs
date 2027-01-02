using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Hosting;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Protocol.BackupRecovery;

namespace RelaxKonOS.Server.BackupRecovery;

/// <summary>Private persisted counterpart of a public manifest projection.</summary>
internal sealed record BackupManifestEntry(BackupManifestDto Manifest, string IdempotencyReference, EncryptedBackupObject[] EncryptedObjects);

/// <summary>
/// Durable, fail-closed manifest ledger. A backup is never exposed as verified until its encrypted
/// object metadata has been persisted and can be reopened by the object store.
/// </summary>
internal sealed partial class BackupRecoveryManifestStore
{
    private readonly object _gate = new();
    private readonly string _path;
    private Ledger _ledger = new([], [], []);
    private string? _stamp;
    private bool _unavailable;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public BackupRecoveryManifestStore(IHostEnvironment environment, BackupRecoveryOptions options)
        : this(options.StorageDirectory(environment.ContentRootPath)) { }

    private BackupRecoveryManifestStore(string storageDirectory)
    {
        _path = Path.Combine(storageDirectory, "manifests.json");
        try
        {
            var loaded = PinnedJsonLedger.Read<Ledger>(_path, Json, out _stamp);
            if (loaded is null) return;
            _ledger = loaded;
            if (_ledger.Entries is null || _ledger.Retirements is null || !ValidRemovals()
                || _ledger.Retirements.Any(x => x.BackupId == Guid.Empty || !ValidReference(x.PathStamp) || !ValidReference(x.CiphertextSha256))
                || _ledger.Retirements.Select(x => x.BackupId).Distinct().Count() != _ledger.Retirements.Length
                || _ledger.Entries.Where(x => x.Manifest.State != BackupRecoveryOperationState.Failed)
                    .Select(x => x.Manifest.BackupId).Intersect(_ledger.Retirements.Select(x => x.BackupId)).Any()
                || _ledger.Entries.Select(x => x.Manifest.BackupId).Distinct().Count() != _ledger.Entries.Length
                || _ledger.Entries.Select(x => x.IdempotencyReference).Distinct().Count() != _ledger.Entries.Length
                || _ledger.Entries.Select(x => x.Manifest.OperationId).Distinct().Count() != _ledger.Entries.Length
                || _ledger.Entries.Any(entry => !Valid(entry))) throw new JsonException();
        }
        catch { _unavailable = true; }
    }

    public BackupManifestEntry[] Read()
    {
        lock (_gate) { EnsureAvailable(); CheckCurrent(); return [.. _ledger.Entries.OrderByDescending(x => x.Manifest.CreatedAt)]; }
    }

    public BackupManifestEntry? Get(Guid backupId) => Read().FirstOrDefault(x => x.Manifest.BackupId == backupId);

    public BackupManifestEntry? Find(Guid applicationId, string idempotencyReference) => Read()
        .FirstOrDefault(x => x.Manifest.ApplicationId == applicationId && x.IdempotencyReference == idempotencyReference);

    public BackupManifestEntry Create(Guid applicationId, Guid? revisionId, string keyId, string idempotencyReference, out bool created)
    {
        if (applicationId == Guid.Empty || !ValidKeyId(keyId) || !ValidReference(idempotencyReference))
            throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupCorrupt);
        lock (_gate)
        {
            EnsureAvailable();
            CheckCurrent();
            if (_ledger.Removals.Any(x => x.Reference == idempotencyReference)) throw RemovalConflict();
            var existing = _ledger.Entries.FirstOrDefault(x => x.IdempotencyReference == idempotencyReference);
            if (existing is not null)
            {
                if (existing.Manifest.ApplicationId != applicationId || existing.Manifest.RevisionId != revisionId)
                    throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupCorrupt);
                created = false;
                return existing;
            }
            var now = DateTimeOffset.UtcNow;
            var manifest = new BackupManifestDto(Guid.NewGuid(), Guid.NewGuid(), applicationId, revisionId,
                BackupRecoveryOperationState.Queued, keyId, "AES-256-GCM", [], now);
            var entry = new BackupManifestEntry(manifest, idempotencyReference, []);
            Commit(_ledger with { Entries = [.. _ledger.Entries, entry] });
            created = true;
            return entry;
        }
    }

    private BackupManifestEntry Update(Guid backupId, Func<BackupManifestEntry, BackupManifestEntry> update, EncryptedBackupObject? failedWrite = null)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var before = _ledger.Entries.SingleOrDefault(x => x.Manifest.BackupId == backupId)
                ?? throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupNotFound);
            var after = update(before);
            if (after.Manifest.BackupId != before.Manifest.BackupId || after.Manifest.OperationId != before.Manifest.OperationId || after.IdempotencyReference != before.IdempotencyReference
                || after.Manifest.ApplicationId != before.Manifest.ApplicationId || !Valid(after))
                throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupCorrupt);
            Commit(_ledger with
            {
                Entries = [.. _ledger.Entries.Select(x => x.Manifest.BackupId == backupId ? after : x)],
                Retirements = failedWrite is null ? _ledger.Retirements :
                    [.. _ledger.Retirements, new BackupRetirement(backupId, failedWrite.PathStamp, failedWrite.CiphertextSha256)],
            });
            return after;
        }
    }

    public BackupManifestEntry MarkRunning(Guid backupId) => Update(backupId, entry =>
    {
        if (entry.Manifest.State != BackupRecoveryOperationState.Queued) throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupCorrupt);
        return entry with { Manifest = entry.Manifest with { State = BackupRecoveryOperationState.Running } };
    });

    public BackupManifestEntry MarkVerified(Guid backupId, IReadOnlyList<BackupObjectDto> objects, IReadOnlyList<EncryptedBackupObject> encrypted)
        => Update(backupId, entry =>
        {
            if (entry.Manifest.State != BackupRecoveryOperationState.Running || objects.Count == 0 || objects.Count != encrypted.Count)
                throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupCorrupt);
            return entry with
            {
                Manifest = entry.Manifest with { State = BackupRecoveryOperationState.Verified, Objects = [.. objects], VerifiedAt = DateTimeOffset.UtcNow },
                EncryptedObjects = [.. encrypted],
            };
        });

    public BackupManifestEntry MarkFailed(Guid backupId, string problemCode, EncryptedBackupObject? failedWrite) => Update(backupId, entry =>
    {
        if (entry.Manifest.State is BackupRecoveryOperationState.Verified or BackupRecoveryOperationState.Failed)
            throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupCorrupt);
        return entry with { Manifest = entry.Manifest with { State = BackupRecoveryOperationState.Failed, ProblemCode = problemCode } };
    }, failedWrite);

    public void MarkInterruptedAtStartup()
    {
        lock (_gate)
        {
            EnsureAvailable();
            var changed = _ledger.Entries.Select(entry => entry.Manifest.State is BackupRecoveryOperationState.Queued or BackupRecoveryOperationState.Running
                ? entry with { Manifest = entry.Manifest with { State = BackupRecoveryOperationState.Interrupted, ProblemCode = BackupRecoveryProblemCodes.BackupInterrupted } }
                : entry).ToArray();
            if (!changed.SequenceEqual(_ledger.Entries)) Commit(_ledger with { Entries = changed });
        }
    }

    // Publish the exact cleanup scope in the same transaction that retires the manifest.
    public Guid[] ApplyVerifiedRetention(int maximumPerApplication)
    {
        if (maximumPerApplication < 1) maximumPerApplication = 1;
        lock (_gate)
        {
            EnsureAvailable();
            var retired = _ledger.Entries
                .Where(entry => entry.Manifest.State == BackupRecoveryOperationState.Verified)
                .GroupBy(entry => entry.Manifest.ApplicationId)
                .SelectMany(group => group.OrderByDescending(entry => entry.Manifest.VerifiedAt)
                    .ThenByDescending(entry => entry.Manifest.CreatedAt).Skip(maximumPerApplication))
                .Where(entry => !_restoring.Contains(entry.Manifest.BackupId))
                .ToDictionary(entry => entry.Manifest.BackupId, entry =>
                {
                    var obj = entry.EncryptedObjects.Single();
                    return new BackupRetirement(entry.Manifest.BackupId, obj.PathStamp, obj.CiphertextSha256);
                });
            if (retired.Count == 0) return [];
            Commit(new Ledger([.. _ledger.Entries.Where(entry => !retired.ContainsKey(entry.Manifest.BackupId))],
                [.. _ledger.Retirements, .. retired.Values], _ledger.Removals));
            return [.. retired.Keys];
        }
    }

    internal int DrainRetirements(Func<BackupRetirement, bool> unlink, CancellationToken cancellationToken, Guid? selected)
    {
        lock (_gate)
        {
            EnsureAvailable();
            if (_ledger.Retirements.Length == 0) return 0;
            var remaining = new List<BackupRetirement>();
            foreach (var item in _ledger.Retirements)
            {
                if (selected != null && item.BackupId != selected) { remaining.Add(item); continue; }
                cancellationToken.ThrowIfCancellationRequested();
                CheckCurrent();
                if (!unlink(item)) remaining.Add(item);
            }
            if (remaining.Count != _ledger.Retirements.Length)
                Commit(_ledger with { Retirements = [.. remaining] });
            return remaining.Count;
        }
    }

    private void CheckCurrent()
    {
        try
        {
            var disk = PinnedJsonLedger.Read<Ledger>(_path, Json, out var stamp);
            if (stamp == _stamp && (disk is null && stamp is null ||
                JsonSerializer.SerializeToUtf8Bytes(disk, Json).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(_ledger, Json)))) return;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        _unavailable = true;
        throw new BackupRecoveryException(BackupRecoveryProblemCodes.StoreUnavailable);
    }

    private void Commit(Ledger next)
    {
        CheckCurrent();
        try
        {
            _stamp = PinnedJsonLedger.Save(_path, next, Json, _stamp);
            _ledger = next;
        }
        catch (IOException) { _unavailable = true; throw new BackupRecoveryException(BackupRecoveryProblemCodes.StoreUnavailable); }
        catch (UnauthorizedAccessException) { _unavailable = true; throw new BackupRecoveryException(BackupRecoveryProblemCodes.StoreUnavailable); }
    }

    private void EnsureAvailable()
    {
        if (_unavailable) throw new BackupRecoveryException(BackupRecoveryProblemCodes.StoreUnavailable);
    }

    private static bool Valid(BackupManifestEntry entry)
    {
        var manifest = entry.Manifest;
        return manifest.BackupId != Guid.Empty && manifest.OperationId != Guid.Empty && manifest.ApplicationId != Guid.Empty
            && ValidKeyId(manifest.KeyId) && manifest.EncryptionAlgorithm == "AES-256-GCM"
            && manifest.CreatedAt != default && Enum.IsDefined(manifest.State)
            && ValidReference(entry.IdempotencyReference) && manifest.Objects is not null && entry.EncryptedObjects is not null
            && (manifest.State != BackupRecoveryOperationState.Verified
                ? manifest.Objects.Count == 0 && entry.EncryptedObjects.Length == 0
                : manifest.VerifiedAt is not null && manifest.Objects is [{ Kind: BackupObjectKind.ApplicationDefinition } obj]
                    && obj.Reference == manifest.ApplicationId.ToString("D") && entry.EncryptedObjects is [var encrypted]
                    && encrypted.DataKeyEnvelope.KeyId == manifest.KeyId && encrypted.PlaintextLength == obj.Length
                    && encrypted.PlaintextSha256 == obj.Sha256 && ValidReference(encrypted.PathStamp)
                    && ValidReference(encrypted.CiphertextSha256))
            && manifest.Objects.All(x => x.Reference is { Length: > 0 and <= 256 } && x.ConsistencyMethod is { Length: > 0 and <= 128 }
                && x.Length >= 0 && x.Sha256 is { Length: 64 } && x.Sha256.All(Uri.IsHexDigit));
    }

    private static bool ValidKeyId(string? value) => value is { Length: >= 1 and <= 128 }
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');
    private static bool ValidReference(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    private sealed record Ledger(BackupManifestEntry[] Entries, BackupRetirement[] Retirements, RemovalRecord[] Removals);
}

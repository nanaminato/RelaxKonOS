using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Installations;

namespace RelaxKonOS.Server.Installations;

public sealed record InstallationTaskOwner(Guid RunId, string StepId, string RequestDigest);
public sealed record InstallationEntry(InstallationOperationDto Operation, string ActorReference,
    string IdempotencyReference, string RequestReference, string[] Resources,
    [property: JsonRequired] InstallationTaskOwner? TaskOwner);
public sealed record InstallationAudit(Guid OperationId, string ActorReference, InstallationServiceId Service,
    InstallationOperationKind Kind, InstallationOperationState State, InstallationStage Stage,
    string Event, string? ProblemCode, DateTimeOffset At, string[] Resources, [property: JsonRequired] string AdmissionReference);

/// <summary>One atomic, secret-free ledger including audit events. Corruption blocks all new host mutations.</summary>
public sealed class InstallationOperationStore
{
    private readonly object _gate = new();
    private readonly string _path;
    private Ledger _ledger = new([], []);
    private bool _unavailable;
    private string? _fileStamp;
    private string? _digest;
    private readonly IHostEnvironment _environment;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public InstallationOperationStore(IHostEnvironment environment)
    {
        _environment = environment;
        _path = Path.Combine(environment.ContentRootPath, "data", "installation-operations.json");
        try
        {
            var loaded = Files.PinnedJsonLedger.Read<Ledger>(_path, Json, out _fileStamp, allowDataLink: true);
            if (loaded == null) return;
            _ledger = loaded;
            if (loaded.Entries == null || loaded.Audit == null || loaded.Entries.Any(x => !Valid(x)) ||
                loaded.Entries.Select(x => x.IdempotencyReference).Distinct(StringComparer.Ordinal).Count() != loaded.Entries.Length)
                throw new JsonException();
            var entries = loaded.Entries.ToDictionary(x => x.Operation.OperationId);
            var active = new HashSet<string>(StringComparer.Ordinal);
            if (loaded.Entries.Any(x => Active(x.Operation) && x.Resources.Any(resource => !active.Add(resource))))
                throw new JsonException();
            var latest = new Dictionary<Guid, InstallationAudit>();
            foreach (var audit in loaded.Audit)
            {
                if (!entries.TryGetValue(audit.OperationId, out var entry) || !Valid(audit, entry)
                    || (audit.Event == "created") == latest.ContainsKey(audit.OperationId))
                    throw new JsonException();
                latest[audit.OperationId] = audit;
            }
            if (entries.Values.Any(x => !latest.TryGetValue(x.Operation.OperationId, out var last) ||
                last.State != x.Operation.State || last.Stage != x.Operation.Stage)) throw new JsonException();
            _digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(loaded, Json)));
            VerifyFile();
        }
        catch { _unavailable = true; }
    }

    public static string Reference(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static bool Active(InstallationOperationDto operation) => operation.State is InstallationOperationState.Queued or InstallationOperationState.Running;

    public InstallationEntry[] Read()
    {
        lock (_gate) { EnsureAvailable(); return _ledger.Entries.ToArray(); }
    }

    public InstallationEntry Create(InstallationServiceId service, InstallationOperationKind kind, string actor,
        string key, string requestReference, IReadOnlyList<string> resources, out bool created, InstallationTaskOwner? taskOwner = null,
        Func<Guid, bool>? reserve = null)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var actorReference = Reference(actor);
            var keyReference = Reference(actorReference + "\n" + key);
            var existing = _ledger.Entries.FirstOrDefault(x => x.IdempotencyReference == keyReference);
            if (existing is not null)
            {
                if (existing.Operation.Service != service || existing.Operation.Kind != kind || existing.RequestReference != requestReference || existing.TaskOwner != taskOwner)
                    throw new InstallationException(InstallationProblemCodes.IdempotencyConflict);
                created = false;
                return existing;
            }
            var locks = resources.Select(Reference).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if (_ledger.Entries.Any(x => Active(x.Operation) && x.Resources.Intersect(locks).Any()))
                throw new InstallationException(InstallationProblemCodes.ResourceConflict);
            var entry = new InstallationEntry(new InstallationOperationDto(Guid.NewGuid(), service, kind, InstallationOperationState.Queued,
                InstallationStage.Queued, null, null, DateTimeOffset.UtcNow, null, null, true), actorReference, keyReference, requestReference, locks, taskOwner);
            if (!Valid(entry)) throw new InstallationException(InstallationProblemCodes.InvalidRequest, 400);
            // Reserve the exact operation ID after admission checks, before publication or dispatch.
            // If persistence fails after reservation the slot stays unresolved, never auto-replayed.
            if (reserve != null && !reserve(entry.Operation.OperationId))
                throw new InstallationException(InstallationProblemCodes.IdempotencyConflict);
            Commit(new Ledger([.. _ledger.Entries, entry], [.. _ledger.Audit, Audit(entry, "created")]));
            created = true;
            return entry;
        }
    }

    public InstallationOperationDto Update(Guid id, Func<InstallationOperationDto, InstallationOperationDto> update, string eventName)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var before = _ledger.Entries.Single(x => x.Operation.OperationId == id);
            var after = before with { Operation = update(before.Operation) };
            if (!Valid(after) || Admission(after) != Admission(before) || !Valid(Audit(after, eventName), after) ||
                eventName == "created") throw new InstallationException(InstallationProblemCodes.InvalidRequest, 500);
            if (after == before) return before.Operation;
            var audit = before.Operation.State != after.Operation.State || before.Operation.Stage != after.Operation.Stage || eventName is "cancel-requested" or "recovered";
            Commit(new Ledger(_ledger.Entries.Select(x => x.Operation.OperationId == id ? after : x).ToArray(),
                audit ? [.. _ledger.Audit, Audit(after, eventName)] : _ledger.Audit));
            return after.Operation;
        }
    }

    // A task-owned installation must never become an ordinary recovery after restart.
    // Bind all immutable admission fields independently of mutable progress and outcome.
    private static string Admission(InstallationEntry entry) => Reference(JsonSerializer.Serialize(new
    {
        entry.Operation.OperationId, entry.Operation.Service, entry.Operation.Kind, entry.Operation.CreatedAt,
        entry.ActorReference, entry.IdempotencyReference, entry.RequestReference, entry.Resources, entry.TaskOwner
    }, Json));

    private static InstallationAudit Audit(InstallationEntry entry, string name) => new(entry.Operation.OperationId,
        entry.ActorReference, entry.Operation.Service, entry.Operation.Kind, entry.Operation.State, entry.Operation.Stage,
        name, entry.Operation.ProblemCode, DateTimeOffset.UtcNow, entry.Resources, Admission(entry));

    private void Commit(Ledger next)
    {
        try
        {
            (_fileStamp, _digest) = Files.PinnedJsonLedger.SaveVerified(_path, next, Json, _fileStamp, _digest, allowDataLink: true);
            _ledger = next;
        }
        catch { _unavailable = true; throw new InstallationException(InstallationProblemCodes.StoreUnavailable, 503); }
    }

    private void VerifyFile()
    {
        if (_fileStamp == null)
        {
            try { _ = File.GetAttributes(_path); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return; }
            throw new IOException("Unexpected installation ledger.");
        }
        var root = Storage.ServerDataDirectory.Resolve(_environment);
        var files = new Files.PinnedDirectoryReader([root]);
        if (files.Digest(Path.Combine(root, Path.GetFileName(_path)), _fileStamp) != _digest)
            throw new IOException("Installation ledger changed.");
    }

    private void EnsureAvailable()
    {
        if (!_unavailable)
        {
            try { VerifyFile(); return; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                _unavailable = true;
            }
        }
        throw new InstallationException(InstallationProblemCodes.StoreUnavailable, 503);
    }

    private static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);

    private static bool Valid(InstallationEntry entry) => entry.Operation is { } op && op.OperationId != Guid.Empty
        && Enum.IsDefined(op.Service) && Enum.IsDefined(op.Kind) && Enum.IsDefined(op.State) && Enum.IsDefined(op.Stage)
        && (op.Progress is null or >= 0 and <= 100)
        && (op.Progress is null || op.Stage is InstallationStage.Downloading or InstallationStage.Copying or InstallationStage.Installing or InstallationStage.UpdatingPackageLists)
        && op.CreatedAt != default && Digest(entry.ActorReference) && Digest(entry.IdempotencyReference) && Digest(entry.RequestReference)
        && entry.Resources is { Length: > 0 } && entry.Resources.All(Digest) && entry.Resources.Distinct().Count() == entry.Resources.Length
        && (entry.TaskOwner is null || op.Service == InstallationServiceId.SingBox && entry.TaskOwner.RunId != Guid.Empty
            && entry.TaskOwner.StepId is { Length: > 0 and <= 64 } && !entry.TaskOwner.StepId.Any(char.IsControl)
            && entry.TaskOwner.RequestDigest is { Length: 64 } && entry.TaskOwner.RequestDigest.All(char.IsAsciiHexDigitLower))
        && (op.ProblemCode is null || op.ProblemCode.Length <= 120 && op.ProblemCode.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_'));
    private static bool Valid(InstallationAudit audit, InstallationEntry entry) =>
        audit.ActorReference == entry.ActorReference && audit.Service == entry.Operation.Service && audit.Kind == entry.Operation.Kind
        && audit.AdmissionReference == Admission(entry) && audit.At != default
        && Enum.IsDefined(audit.State) && Enum.IsDefined(audit.Stage) && !string.IsNullOrWhiteSpace(audit.Event)
        && audit.Event.Length <= 80 && audit.Event.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        && (audit.ProblemCode is null || audit.ProblemCode.Length <= 120 && audit.ProblemCode.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_'))
        && audit.Resources is not null && audit.Resources.SequenceEqual(entry.Resources, StringComparer.Ordinal);
    private sealed record Ledger(InstallationEntry[] Entries, InstallationAudit[] Audit);
}

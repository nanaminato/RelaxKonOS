using RelaxKonOS.Server.EventAlerts;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.ApplicationDeployments;

namespace RelaxKonOS.Server.ApplicationDeployments;

internal sealed record DeploymentEntry(
    DeploymentOperationDto Operation,
    string ActorReference,
    string IdempotencyReference,
    string RequestReference,
    string[] Resources,
    string[]? Diagnostics = null,
    bool DiagnosticsTruncated = false,
    ManagedComposeIntent? Compose = null,
    string? CandidateContainerId = null);

internal sealed record ManagedComposeIntent(string PlanReference, string CredentialReference, Guid? ReceiptId = null);

internal sealed record DeploymentAudit(
    Guid OperationId,
    string ActorReference,
    Guid ApplicationId,
    DeploymentOperationKind Kind,
    DeploymentOperationState State,
    DeploymentStage Stage,
    string Event,
    string? ProblemCode,
    DateTimeOffset At,
    string[] Resources);

/// <summary>
/// Durable, secret-free operation ledger including its audit trail. It is also the authority for
/// idempotency and for serializing changes to the same application while allowing different
/// applications to proceed in parallel.
/// </summary>
internal sealed class ApplicationDeploymentOperationStore
{
    /// <summary>A terminal operation is history; the ledger keeps the most recent ones and never drops
    /// an active one, so trimming cannot lose work a startup reconciliation still has to reason about.</summary>
    private const int RetainedOperations = 500;
    private const int RetainedAuditRecords = 2000;
    /// <summary>Bound for the output of the step that produced an outcome. The ledger is one JSON
    /// document rewritten on every change, so this keeps a diagnosis useful without letting a single
    /// chatty failing build define the size of the file.</summary>
    private const int MaximumDiagnosticsLines = 120;

    internal TerminalAlertSource<DeploymentOperationDto> Alerts { get; } = new(TerminalOperationSignals.Deployment);
    private readonly object _gate = new();
    private readonly string _path;
    private Ledger _ledger = new([], []);
    private bool _unavailable;
    private string? _fileStamp;
    private string? _digest;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public ApplicationDeploymentOperationStore(IHostEnvironment environment, ApplicationDeploymentOptions options)
    {
        var root = ApplicationDeploymentSecretStore.CatalogRoot(environment, options);
        _path = Path.Combine(root, "operations.json");
        try
        {
            var loaded = Files.PinnedJsonLedger.Read<Ledger>(_path, Json, out _fileStamp);
            if (loaded is null) return;
            _ledger = loaded;
            if (_ledger.Entries is null || _ledger.Audit is null
                || _ledger.Entries.Any(x => !Valid(x))
                || _ledger.Entries.Select(x => x.IdempotencyReference).Distinct(StringComparer.Ordinal).Count() != _ledger.Entries.Length)
                throw new JsonException();
            var entries = _ledger.Entries.ToDictionary(x => x.Operation.OperationId);
            var busy = new HashSet<Guid>();
            if (_ledger.Entries.Any(x => BlocksMutation(x.Operation) && !busy.Add(x.Operation.ApplicationId)))
                throw new JsonException();
            if (_ledger.Audit.Any(x => !Valid(x, entries))) throw new JsonException();
            _digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(_ledger, Json)));
            VerifyFile();
        }
        catch { _unavailable = true; }
    }

    public static string Reference(string value) => ApplicationDeploymentValidation.Reference(value);
    internal void RequireSnapshot(string root)
    {
        lock (_gate)
        {
            EnsureAvailable();
            if (Path.Combine(root, "operations.json") != _path || _fileStamp == null)
                throw new InvalidDataException();
        }
    }

    public static bool Active(DeploymentOperationDto operation) =>
        operation.State is DeploymentOperationState.Queued or DeploymentOperationState.Running;

    public DeploymentEntry[] Read()
    {
        lock (_gate) { EnsureAvailable(); return [.. _ledger.Entries]; }
    }

    public DeploymentAudit[] ReadAudit(Guid applicationId, int maximum)
    {
        lock (_gate)
        {
            EnsureAvailable();
            return [.. _ledger.Audit.Where(x => x.ApplicationId == applicationId).OrderByDescending(x => x.At).Take(Math.Clamp(maximum, 1, 500))];
        }
    }

    public DeploymentEntry? Get(Guid operationId) => Read().FirstOrDefault(x => x.Operation.OperationId == operationId);

    public DeploymentEntry? GetActive(Guid applicationId) => Read()
        .Where(x => x.Operation.ApplicationId == applicationId && Active(x.Operation))
        .OrderByDescending(x => x.Operation.CreatedAt)
        .FirstOrDefault();

    /// <summary>Looks up a replay before admission control. A retry must return its original
    /// operation even when the global worker limit is currently saturated.</summary>
    public DeploymentEntry? FindIdempotent(Guid applicationId, DeploymentOperationKind kind, string actor, string key, string requestReference)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var actorReference = Reference(actor);
            var keyReference = Reference(actorReference + "\n" + key);
            var existing = _ledger.Entries.FirstOrDefault(x => x.IdempotencyReference == keyReference);
            if (existing is null) return null;
            if (existing.Operation.ApplicationId != applicationId || existing.Operation.Kind != kind
                || existing.RequestReference != requestReference)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.IdempotencyConflict);
            return existing;
        }
    }

    /// <summary>
    /// Creates the operation record or returns the one already bound to this idempotency key.
    /// The same key with a different request, or any active change to the same application,
    /// is rejected instead of being silently merged.
    /// </summary>
    public DeploymentEntry Create(Guid applicationId, string applicationName, DeploymentOperationKind kind, string actor,
        string key, string requestReference, out bool created)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var actorReference = Reference(actor);
            var keyReference = Reference(actorReference + "\n" + key);
            var existing = _ledger.Entries.FirstOrDefault(x => x.IdempotencyReference == keyReference);
            if (existing is not null)
            {
                if (existing.Operation.ApplicationId != applicationId || existing.Operation.Kind != kind
                    || existing.RequestReference != requestReference)
                    throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.IdempotencyConflict);
                created = false;
                return existing;
            }

            string[] locks = [Resource(applicationId)];
            if (_ledger.Entries.Any(x => BlocksMutation(x.Operation) && x.Resources.Intersect(locks, StringComparer.Ordinal).Any()))
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);

            var entry = new DeploymentEntry(
                new DeploymentOperationDto(Guid.NewGuid(), applicationId, applicationName, kind, null, null,
                    DeploymentOperationState.Queued, DeploymentStage.Queued, null, null, null,
                    actorReference, DateTimeOffset.UtcNow, null, null, true),
                actorReference, keyReference, requestReference, locks);
            if (!Valid(entry)) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 500);
            Commit(new Ledger([.. _ledger.Entries, entry], [.. _ledger.Audit, Audit(entry, "created")]));
            created = true;
            return entry;
        }
    }

    /// <param name="diagnostics">Raw output of the step that produced this outcome. It is sanitized and
    /// bounded here, at the persistence boundary, so nothing unsanitized can ever be written.</param>
    /// <param name="diagnosticsTruncated">True when that output already lost its head upstream.</param>
    public DeploymentOperationDto Update(Guid operationId, Func<DeploymentOperationDto, DeploymentOperationDto> update, string eventName,
        IReadOnlyList<string>? diagnostics = null, bool diagnosticsTruncated = false, string? candidateContainerId = null)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var before = _ledger.Entries.Single(x => x.Operation.OperationId == operationId);
            var after = before with { Operation = update(before.Operation) };
            if (candidateContainerId is not null)
            {
                if (before.Operation is not { State: DeploymentOperationState.Running, Stage: DeploymentStage.Creating }
                    || before.CandidateContainerId is { } prior && prior != candidateContainerId)
                    throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
                after = after with { CandidateContainerId = candidateContainerId };
            }
            if (diagnostics is { Count: > 0 })
            {
                var bounded = BoundDiagnostics(diagnostics, diagnosticsTruncated);
                after = after with { Diagnostics = bounded.Lines, DiagnosticsTruncated = bounded.Truncated };
            }
            if (!Valid(after) || after.Operation.OperationId != operationId ||
                after.Operation.ApplicationId != before.Operation.ApplicationId || after.Operation.Kind != before.Operation.Kind)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 500);
            if (after == before) return before.Operation;
            var audit = after.Operation.State != before.Operation.State
                || after.Operation.Stage != before.Operation.Stage
                || eventName is "cancel-requested" or "recovered" or "completed" or "failed";
            Commit(new Ledger(
                [.. _ledger.Entries.Select(x => x.Operation.OperationId == operationId ? after : x)],
                audit ? [.. _ledger.Audit, Audit(after, eventName)] : _ledger.Audit));
            return after.Operation;
        }
    }

    internal bool PrepareComposeDispatch(Guid operationId, Guid applicationId, Guid revisionId, ManagedComposeIntent intent,
        DeploymentOperationKind kind = DeploymentOperationKind.Deploy)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var entry = RequireEntry(operationId);
            if (entry.Operation.ApplicationId != applicationId || entry.Operation.Kind != kind
                || kind is not (DeploymentOperationKind.Deploy or DeploymentOperationKind.Delete or DeploymentOperationKind.Reinstall)
                || revisionId == Guid.Empty || intent.ReceiptId is not null)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 500);
            if (entry.Operation.TargetRevisionId != revisionId || entry.Operation.TargetRevisionNumber is not > 0)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.IdempotencyConflict);
            if (entry.Compose is { } prior)
            {
                if (prior.PlanReference != intent.PlanReference
                    || prior.CredentialReference != intent.CredentialReference)
                    throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.IdempotencyConflict);
                return false;
            }
            if (entry.Operation.State != DeploymentOperationState.Running || entry.Operation.Cancellable
                || entry.Operation.Stage != (kind == DeploymentOperationKind.Delete ? DeploymentStage.Deactivating : DeploymentStage.Creating))
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
            SaveComposeEntry(entry with { Compose = intent }, "compose-dispatch-intent");
            return true;
        }
    }

    internal void BindComposeReceipt(Guid operationId, Guid receiptId)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var entry = RequireEntry(operationId);
            if (entry.Compose is not { } intent || receiptId == Guid.Empty)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 500);
            if (intent.ReceiptId == receiptId) return;
            if (intent.ReceiptId is not null)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.IdempotencyConflict);
            SaveComposeEntry(entry with { Compose = intent with { ReceiptId = receiptId } }, "compose-receipt-bound");
        }
    }

    private DeploymentEntry RequireEntry(Guid operationId) =>
        _ledger.Entries.FirstOrDefault(entry => entry.Operation.OperationId == operationId)
        ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.OperationNotFound, 404);

    private void SaveComposeEntry(DeploymentEntry entry, string eventName)
    {
        if (!Valid(entry)) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 500);
        Commit(new Ledger([.. _ledger.Entries.Select(prior => prior.Operation.OperationId == entry.Operation.OperationId ? entry : prior)],
            [.. _ledger.Audit, Audit(entry, eventName)]));
    }

    /// <summary>
    /// Sanitizes and bounds step output so it can be persisted and later shown to an operator. A line
    /// that sanitizes away entirely is dropped rather than stored blank, and the truncation of the head
    /// is recorded instead of implied, so a reader never mistakes a tail for the complete log.
    /// </summary>
    private static (string[]? Lines, bool Truncated) BoundDiagnostics(IReadOnlyList<string> diagnostics, bool headDropped)
    {
        var lines = diagnostics.Select(ApplicationDeploymentLogSanitizer.Sanitize).Where(line => line.Length > 0).ToArray();
        return lines.Length == 0
            ? (null, false)
            : ([.. lines.TakeLast(MaximumDiagnosticsLines)], headDropped || lines.Length > MaximumDiagnosticsLines);
    }

    private static DeploymentAudit Audit(DeploymentEntry entry, string name) => new(entry.Operation.OperationId,
        entry.ActorReference, entry.Operation.ApplicationId, entry.Operation.Kind, entry.Operation.State,
        entry.Operation.Stage, name, entry.Operation.ProblemCode, DateTimeOffset.UtcNow, entry.Resources);

    private void Commit(Ledger next)
    {
        try
        {
            var bounded = Bound(next);
            (_fileStamp, _digest) = Files.PinnedJsonLedger.SaveVerified(_path, bounded, Json, _fileStamp, _digest);
            _ledger = bounded;
        }
        catch
        {
            _unavailable = true;
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.StoreUnavailable, 503);
        }
    }

    /// <summary>
    /// Keeps the ledger bounded by retiring the oldest terminal operations first. Audit records are
    /// filtered afterwards so an audit row can never reference an operation that is no longer present,
    /// which is the invariant the constructor validates when it loads the file.
    /// </summary>
    private static Ledger Bound(Ledger next)
    {
        var entries = next.Entries;
        if (entries.Length > RetainedOperations)
        {
            var active = entries.Where(x => BlocksMutation(x.Operation)).ToArray();
            var retired = entries.Where(x => !BlocksMutation(x.Operation))
                .OrderByDescending(x => x.Operation.CreatedAt)
                .Take(Math.Max(0, RetainedOperations - active.Length))
                .ToArray();
            entries = [.. active.Concat(retired).OrderBy(x => x.Operation.CreatedAt)];
        }

        var identifiers = entries.Select(x => x.Operation.OperationId).ToHashSet();
        var audit = next.Audit.Where(x => identifiers.Contains(x.OperationId)).ToArray();
        if (audit.Length > RetainedAuditRecords)
            audit = [.. audit.OrderByDescending(x => x.At).Take(RetainedAuditRecords).OrderBy(x => x.At)];
        return new Ledger(entries, audit);
    }

    internal bool HasUnresolvedOutcome(Guid applicationId) => Read().Any(x =>
        x.Operation.ApplicationId == applicationId && HasUnresolvedOutcome(x.Operation));

    internal static bool BlocksMutation(DeploymentOperationDto operation) => Active(operation)
        || HasUnresolvedOutcome(operation);

    private static bool HasUnresolvedOutcome(DeploymentOperationDto operation) => operation.RecoveryProblemCode
        is ApplicationDeploymentService.RetainedOutcomeUnknown or ApplicationManagedComposeDispatch.OutcomeUnknown
            or ApplicationDeploymentProblemCodes.CandidateUnverified;

    private void VerifyFile()
    {
        if (_fileStamp == null)
        {
            // A second writer may have initialized a previously empty ledger.
            try { _ = File.GetAttributes(_path); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return; }
            throw new IOException("Unexpected deployment ledger.");
        }
        var files = new Files.PinnedDirectoryReader([Path.GetDirectoryName(_path)!]);
        if (files.Digest(_path, _fileStamp) != _digest) throw new IOException("Deployment ledger changed.");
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
        throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.StoreUnavailable, 503);
    }

    private static string Resource(Guid applicationId) => Reference($"application-deployment:{applicationId:D}");

    private static bool Valid(DeploymentEntry entry) => entry.Operation is { } operation
        && operation.OperationId != Guid.Empty
        && operation.ApplicationId != Guid.Empty
        && ApplicationDeploymentValidation.IsValidName(operation.ApplicationName)
        && Enum.IsDefined(operation.Kind) && Enum.IsDefined(operation.State) && Enum.IsDefined(operation.Stage)
        && (operation.Progress is null or >= 0 and <= 100)
        && (operation.Progress is null || operation.Stage is DeploymentStage.Pulling or DeploymentStage.Building
            or DeploymentStage.Preparing or DeploymentStage.HealthChecking)
        && (operation.TargetRevisionId is null || operation.TargetRevisionId != Guid.Empty)
        && ApplicationDeploymentValidation.IsValidProblemCode(operation.ProblemCode)
        && ApplicationDeploymentValidation.IsValidProblemCode(operation.RecoveryProblemCode)
        && ApplicationDeploymentValidation.IsValidReference(operation.RequestedByReference, 64)
        && operation.CreatedAt != default
        && entry.ActorReference == operation.RequestedByReference
        && ApplicationDeploymentValidation.IsValidReference(entry.IdempotencyReference, 64)
        && ApplicationDeploymentValidation.IsValidReference(entry.RequestReference, 64)
        && entry.Resources is [var resource] && resource == Resource(operation.ApplicationId)
        && entry.Diagnostics is null or { Length: > 0 and <= MaximumDiagnosticsLines }
        && (entry.Diagnostics is not null || !entry.DiagnosticsTruncated)
        && (entry.CandidateContainerId is null || entry.Compose is null && entry.CandidateContainerId.Length == 64
            && entry.CandidateContainerId.All(char.IsAsciiHexDigitLower)
            && operation.Kind is DeploymentOperationKind.Deploy or DeploymentOperationKind.Rollback or DeploymentOperationKind.Reinstall
            && operation.TargetRevisionId is not null && operation.TargetRevisionNumber is > 0)
        && (entry.Compose is null || operation.Kind is (DeploymentOperationKind.Deploy or DeploymentOperationKind.Delete or DeploymentOperationKind.Reinstall)
            && operation.TargetRevisionId is not null && !operation.Cancellable
            && ApplicationDeploymentValidation.IsValidReference(entry.Compose.PlanReference, 64)
            && ApplicationDeploymentValidation.IsValidReference(entry.Compose.CredentialReference, 64)
            && entry.Compose.ReceiptId != Guid.Empty);

    private static bool Valid(DeploymentAudit audit, IReadOnlyDictionary<Guid, DeploymentEntry> entries) =>
        entries.TryGetValue(audit.OperationId, out var entry)
        && audit.ActorReference == entry.ActorReference && audit.ApplicationId == entry.Operation.ApplicationId
        && audit.Kind == entry.Operation.Kind && Enum.IsDefined(audit.State) && Enum.IsDefined(audit.Stage)
        && !string.IsNullOrWhiteSpace(audit.Event) && audit.Event.Length <= 80 && audit.Event.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        && ApplicationDeploymentValidation.IsValidProblemCode(audit.ProblemCode)
        && audit.Resources is not null && audit.Resources.SequenceEqual(entry.Resources, StringComparer.Ordinal);

    private sealed record Ledger(DeploymentEntry[] Entries, DeploymentAudit[] Audit);
}

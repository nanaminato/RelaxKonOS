using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.ServerModule.Abstractions;
using RelaxKonOS.ServerModule.Certificates.Contracts;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.Certificate;

/// <summary>Durable operation ledger for certificate lifecycle tasks. Key checkpoints are protected before serialization.</summary>
internal sealed partial class CertificateOperationStore : IHostedService, IDisposable
{
    internal const string AutomaticRenewalActor = "renewal-worker";
    internal const string InterruptedProblem = "certificate.operation_interrupted";
    private const string ChallengeOwnershipProblem = "certificate.challenge_ownership_unconfirmed";
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<Guid, PersistedOperation> _operations = [];
    private readonly Dictionary<string, Guid> _byIdempotency = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _cancellations = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _certificateGates = new();
    private readonly HostOperationJournal _journal;
    private readonly ICertificateStore _certificates;
    private readonly CertificateRenewalAttemptRepository _renewalAttempts;
    private readonly FileHttp01ChallengeStore? _challengeFiles;
    private readonly ResidentBackgroundWorkOwner _work;
    private readonly IDataProtectionProvider? _protection;
    private bool _ready;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { AllowDuplicateProperties = false, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    private readonly ILogger<CertificateOperationStore> _logger;

    public CertificateOperationStore(IHostEnvironment environment, HostOperationJournal journal, ICertificateStore certificates,
        CertificateRenewalAttemptRepository renewalAttempts, ILogger<CertificateOperationStore> logger, IResidentModuleWorkLeaseSource leases,
        FileHttp01ChallengeStore? challengeFiles = null, KestrelCertificateRegistry? kestrel = null,
        CertificateDeploymentRepository? deployments = null, IDataProtectionProvider? protection = null)
    {
        _path = Path.Combine(environment.ContentRootPath, "data", "certificate-operations.json");
        _journal = journal;
        _certificates = certificates;
        _renewalAttempts = renewalAttempts;
        _challengeFiles = challengeFiles;
        _kestrel = kestrel;
        _deployments = deployments;
        _protection = protection;
        _logger = logger;
        _work = new ResidentBackgroundWorkOwner(leases, RelaxKonOS.Server.Startup.ServerModules.CertificatesId);
    }

    internal bool HasResponsibility => _work.HasResponsibility;
    public async Task StartAsync(CancellationToken ct)
    {
        using var recovery = await _work.AdmitAsync(ct);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct, recovery.Token);
        await _gate.WaitAsync(stopping.Token);
        try
        {
            if (_ready) return;
            stopping.Token.ThrowIfCancellationRequested();
            try
            {
                await LoadAndRecoverAsync(stopping.Token);
                foreach (var pending in _operations.Values.Where(operation => operation.KestrelRecovery is { Completed: false }))
                {
                    using var responsibility = await _work.AdmitAsync(stopping.Token);
                    HoldKestrelRecovery(pending.OperationId, responsibility);
                }
                if (_operations.Values.Any(operation => operation.Revocation is not null))
                    recovery.Run(HoldPendingRevocationAsync);
                _ready = true;
            }
            catch (OperationCanceledException error) when (ct.IsCancellationRequested) { recovery.Fail(error); throw; }
            catch (Exception error)
            {
                recovery.Fail(error);
                _logger.LogError(error, "Certificate operation startup recovery is unavailable; certificate work is quarantined.");
            }
        }
        finally { _gate.Release(); }
    }
    public Task StopAsync(CancellationToken ct) => _work.StopAsync(ct);
    public void Dispose() => _work.Dispose();
    private void RequireReady()
    { if (!_ready) throw new ModuleUnavailableException("module-load-failed", 30, "Certificate operation startup recovery is not complete."); }
    private static PersistedOperation[] ReadLedger(string path)
    {
        return ValidateLedger(PinnedJsonLedger.Read<PersistedOperation[]>(path, Json, out _, allowDataLink: true) ?? []);
    }

    // Offline purge must not follow the host's data link or start recovery. A completed
    // renewal may still own the only durable instruction to deploy the new leaf.
    internal static HashSet<Guid>? SettledRenewalsForPurge(string path, out string? stamp)
    {
        var options = new JsonSerializerOptions(Json) { AllowDuplicateProperties = false };
        var records = ValidateLedger(PinnedJsonLedger.Read<PersistedOperation[]>(path, options, out stamp) ?? []);
        if (records.Any(item => Pending(item) || item.NginxRenewal != null || item.Challenges is { Length: > 0 }
            || item.ProblemCode == ChallengeOwnershipProblem || item.Order != null && item.KestrelRecovery is not { Completed: true }
            || item.ProtectedOrderKey != null
            || item.ProtectedRenewalBaseline != null)) return null;
        return records.Where(item => item.Kind == "renew").Select(item => item.OperationId).ToHashSet();
    }

    private static PersistedOperation[] ValidateLedger(PersistedOperation[] records)
    {
        var ids = new HashSet<Guid>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in records)
        {
            if (item == null || item.OperationId == Guid.Empty || !ids.Add(item.OperationId) ||
                string.IsNullOrWhiteSpace(item.IdempotencyKey) || !keys.Add(item.IdempotencyKey) ||
                !Enum.IsDefined(item.State) || string.IsNullOrWhiteSpace(item.Kind) ||
                (item.State is CertificateOperationState.Queued or CertificateOperationState.Running) != (item.CompletedAt == null))
                throw new InvalidDataException("Ambiguous certificate operation history.");
            if (item.PendingAttempt is { } policy)
            {
                policy.Validate();
                if (item.Kind != "renew" || item.CertificateId == Guid.Empty || item.ProblemCode == InterruptedProblem ||
                    item.State is not (CertificateOperationState.Succeeded or CertificateOperationState.Failed) ||
                    item.State == CertificateOperationState.Failed && string.IsNullOrWhiteSpace(item.ProblemCode))
                    throw new InvalidDataException("Invalid pending renewal attempt.");
            }
        }
        return records;
    }

    private static bool Pending(PersistedOperation item) =>
        item.State is CertificateOperationState.Queued or CertificateOperationState.Running ||
        item.KestrelRecovery is { Completed: false } || item.Revocation is not null || item.PendingAttempt is not null;

    internal static IReadOnlyList<Guid> ReadPending(IHostEnvironment environment) =>
        ReadLedger(Path.Combine(environment.ContentRootPath, "data", "certificate-operations.json"))
            .Where(Pending).Select(o => o.OperationId).ToArray();

    internal static async Task<bool> CanRunOfflineAsync(IHostEnvironment environment, IConfiguration configuration)
    {
        try
        {
            var records = ReadLedger(Path.Combine(environment.ContentRootPath, "data", "certificate-operations.json"));
            if (records.Any(Pending)) return false;
            await new HostOperationJournal(environment, configuration).VerifyHistoryAsync(records.Select(Entry), default);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or InvalidCastException)
        {
            return false;
        }
    }

    private static CertificateOperationJournalEntry Entry(PersistedOperation item) =>
        new(item.ToDto(), item.IdempotencyKey, item.Actor);

    // Creation retries have a freshly proposed certificate ID; it cannot be part of their request identity.
    internal static string RequestScope(string requestKey, Guid certificateId, string kind, string? actor) =>
        JsonSerializer.Serialize(new[] { actor ?? "", kind, kind is "issue" or "create-self-signed" ? "" : certificateId.ToString("D"), requestKey });

    private static string WebsiteRequestScope(Guid websitePublicationId, string? actor) =>
        RequestScope(websitePublicationId.ToString("D"), Guid.Empty, "website-issue", actor);

    public Task<CertificateOperationDto> StartAsync(string idempotencyKey, Guid certificateId, string kind, string? actor,
        Func<CancellationToken, Task<string>> action, CancellationToken applicationStopping, CancellationToken admissionCancellation,
        bool automaticRenewal = false, string? deletionRevision = null) =>
        StartCoreAsync(idempotencyKey, certificateId, kind, actor, (_, ct) => action(ct), applicationStopping,
            admissionCancellation, automaticRenewal, deletionRevision: deletionRevision);

    internal Task<CertificateOperationDto> StartOrderAsync(string idempotencyKey, Guid certificateId, string kind, string? actor,
        Func<Func<AcmeOrderIdentity, Task>, Func<WebRootChallengeFile, Task>, Func<string, Task>?, CancellationToken, Task<string>> action,
        CancellationToken applicationStopping,
        CancellationToken admissionCancellation, bool automaticRenewal = false, Guid? websitePublicationId = null) =>
        StartCoreAsync(idempotencyKey, certificateId, kind, actor,
            (id, ct) => action(identity => RecordOrderAsync(id, identity), file => RecordChallengeAsync(id, file),
                _protection is null ? null : key => RecordOrderKeyAsync(id, key), ct),
            applicationStopping, admissionCancellation, automaticRenewal, websitePublicationId);

    private async Task<CertificateOperationDto> StartCoreAsync(string idempotencyKey, Guid certificateId, string kind, string? actor,
        Func<Guid, CancellationToken, Task<string>> action, CancellationToken applicationStopping, CancellationToken admissionCancellation,
        bool automaticRenewal = false, Guid? websitePublicationId = null, string? deletionRevision = null)
    {
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(applicationStopping, admissionCancellation);
        var key = websitePublicationId is { } publicationId ? WebsiteRequestScope(publicationId, actor) : RequestScope(idempotencyKey, certificateId, kind, actor);
        await _gate.WaitAsync(admission.Token);
        try
        {
            RequireReady();
            if (FindExistingRequest(key, certificateId, automaticRenewal) is { } replay) return replay.Replay(deletionRevision);
            if (HasUnconfirmedChallengeCleanup()) return ChallengeCleanupConflict(certificateId, kind, automaticRenewal);
            if (HasPendingRevocation(certificateId)) return RevocationConflict(certificateId, kind);
            if (HasPendingKestrelRecovery(certificateId)) return KestrelRecoveryConflict(certificateId, kind);
        }
        finally { _gate.Release(); }
        using var work = await _work.AdmitAsync(admission.Token);
        PersistedOperation operation;
        await _gate.WaitAsync(admission.Token);
        try
        {
            RequireReady();
            if (FindExistingRequest(key, certificateId, automaticRenewal) is { } existing)
            {
                _logger.LogInformation("Certificate operation request reused. OperationId={OperationId} CertificateId={CertificateId} Kind={Kind}",
                    existing.OperationId, certificateId, kind);
                return existing.Replay(deletionRevision);
            }
            if (HasUnconfirmedChallengeCleanup()) return ChallengeCleanupConflict(certificateId, kind, automaticRenewal);
            if (HasPendingRevocation(certificateId)) return RevocationConflict(certificateId, kind);
            if (HasPendingKestrelRecovery(certificateId)) return KestrelRecoveryConflict(certificateId, kind);
            admission.Token.ThrowIfCancellationRequested();
            work.Token.ThrowIfCancellationRequested();
            operation = new PersistedOperation(Guid.NewGuid(), key, certificateId, kind, actor, CertificateOperationState.Queued, "queued", "", null, null,
                WebsitePublicationId: websitePublicationId, DeletionRevision: deletionRevision);
            _operations.Add(operation.OperationId, operation);
            _byIdempotency.Add(key, operation.OperationId);
            try { await SaveAsync(admission.Token); }
            catch (Exception error) { work.Fail(error); throw; }
            _logger.LogInformation("Certificate operation queued. OperationId={OperationId} CertificateId={CertificateId} Kind={Kind} Actor={Actor}",
                operation.OperationId, certificateId, kind, actor);
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(applicationStopping, work.Token);
            _cancellations[operation.OperationId] = cancellation;
            work.Run(_ => RunAsync(operation.OperationId, operation.CertificateId, kind, ct => action(operation.OperationId, ct), cancellation));
        }
        finally { _gate.Release(); }
        return operation.ToDto();
    }

    private bool HasUnconfirmedChallengeCleanup() =>
        _operations.Values.Any(operation => operation.ProblemCode == ChallengeOwnershipProblem);

    private static CertificateOperationDto ChallengeCleanupConflict(Guid certificateId, string kind, bool automaticRenewal)
    {
        if (automaticRenewal) throw RenewalCleanupBlocker();
        return new CertificateOperationDto(Guid.Empty, certificateId, kind, CertificateOperationState.Failed, "validation", ChallengeOwnershipProblem, null, null);
    }

    private static ModuleUnavailableException RenewalCleanupBlocker() =>
        new("module-recovery-blocked", 30, "The certificate renewal scan is pending confirmation of WebRoot cleanup.");

    internal async Task<CertificateOperationDto?> GetWebsiteIssueAsync(Guid websitePublicationId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { RequireReady(); return _operations.Values.SingleOrDefault(operation => operation.WebsitePublicationId == websitePublicationId)?.ToDto(); }
        finally { _gate.Release(); }
    }

    private async Task RecordChallengeAsync(Guid id, WebRootChallengeFile file)
    {
        await _gate.WaitAsync();
        try
        {
            var operation = _operations[id];
            if (operation.State != CertificateOperationState.Running || (operation.Challenges?.Length ?? 0) >= 100
                || _operations.Values.Any(item => item.Challenges?.Any(challenge => challenge.Token == file.Token) == true))
                throw new CertificateOperationException("certificate.challenge_ownership_unconfirmed");
            _operations[id] = operation with { Challenges = [.. operation.Challenges ?? [], file] };
            try { await SaveLedgerAsync(CancellationToken.None); }
            catch (Exception error) { _operations[id] = operation; throw new ResidentWorkCompletionException(error); }
        }
        finally { _gate.Release(); }
    }

    public async Task<CertificateOperationDto?> FindRequestAsync(string requestKey, Guid certificateId, string kind, string? actor,
        CancellationToken cancellationToken, bool automaticRenewal = false, Guid? websitePublicationId = null, string? deletionRevision = null)
    {
        var key = websitePublicationId is { } publicationId ? WebsiteRequestScope(publicationId, actor) : RequestScope(requestKey, certificateId, kind, actor);
        await _gate.WaitAsync(cancellationToken);
        try { RequireReady(); return FindExistingRequest(key, certificateId, automaticRenewal)?.Replay(deletionRevision); }
        finally { _gate.Release(); }
    }

    private PersistedOperation? FindExistingRequest(string key, Guid certificateId, bool automaticRenewal)
    {
        if (_byIdempotency.TryGetValue(key, out var id)) return _operations[id];
        if (!automaticRenewal) return null;

        // A later scan can use a new key while a renewal is in flight or its CA outcome is still unknown.
        var renewals = _operations.Values.Where(operation => operation.Kind == "renew" && operation.CertificateId == certificateId);
        if (renewals.FirstOrDefault(operation => operation.State is CertificateOperationState.Queued or CertificateOperationState.Running) is { } active)
            return active;
        var lastKnownOrUnresolved = renewals.Where(operation => operation.State == CertificateOperationState.Succeeded
            || RequiresOrderReconciliation(operation)).MaxBy(operation => operation.CompletedAt);
        return lastKnownOrUnresolved is { } last && RequiresOrderReconciliation(last) ? last : null;
    }

    private static bool RequiresOrderReconciliation(PersistedOperation operation) =>
        operation.ProblemCode is InterruptedProblem or ChallengeOwnershipProblem
        || operation.State == CertificateOperationState.Cancelled && operation.Order is not null;

    public async Task<CertificateOperationDto?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try { RequireReady(); return _operations.GetValueOrDefault(id)?.ToDto(); }
        finally { _gate.Release(); }
    }

    // Coalesced hint only. Startup and periodic reads always use the current store.
    private readonly SemaphoreSlim _certificateChanges = new(0, 1);
    internal Task WaitForCertificateChangeAsync(TimeSpan delay, CancellationToken ct) => _certificateChanges.WaitAsync(delay, ct);

    internal async Task<bool> ConfirmedRemovalAsync(Guid certificateId, DateTimeOffset since, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            RequireReady();
            return _operations.Values.Any(item => item.CertificateId == certificateId && item.Kind == "delete" &&
                item.State == CertificateOperationState.Succeeded && item.CompletedAt >= since);
        }
        finally { _gate.Release(); }
    }

    internal async Task<bool> ScanOperationsSettledAsync(string requestKey, IReadOnlyList<Guid> attached, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            RequireReady();
            var records = ReadLedger(_path).ToDictionary(item => item.OperationId);
            // An interrupted scan can have an admitted renewal before its ID was attached.
            // An attached ID can also be a prior (including manual) renewal reused by admission.
            var ids = _operations.Values.Concat(records.Values)
                .Where(item => item.Kind == "renew" && item.Actor == AutomaticRenewalActor
                    && item.IdempotencyKey == RequestScope(requestKey, item.CertificateId, "renew", AutomaticRenewalActor))
                .Select(item => item.OperationId).Union(attached);
            return ids.All(id => _operations.TryGetValue(id, out var item) && item.Kind == "renew" && !Pending(item)
                && records.TryGetValue(id, out var saved) && saved.Kind == item.Kind && saved.State == item.State
                && saved.CertificateId == item.CertificateId && saved.IdempotencyKey == item.IdempotencyKey && !Pending(saved));
        }
        finally { _gate.Release(); }
    }

    internal async Task<IReadOnlyList<CertificateOperationDto>> GetRenewalsForScanAsync(
        string requestKey, IReadOnlyList<Guid> attached, CancellationToken ct)
    {
        var attachedIds = attached.ToHashSet();
        await _gate.WaitAsync(ct);
        try
        {
            RequireReady();
            if (HasUnconfirmedChallengeCleanup()) throw RenewalCleanupBlocker();
            if (attachedIds.Any(id => !_operations.TryGetValue(id, out var saved) || saved.Kind != "renew"))
                throw new InvalidDataException("Missing renewal receipt for scan.");
            return _operations.Values.Where(operation => operation.Kind == "renew"
                && (attachedIds.Contains(operation.OperationId) || operation.Actor == AutomaticRenewalActor
                    && operation.IdempotencyKey == RequestScope(requestKey, operation.CertificateId, "renew", AutomaticRenewalActor)))
                .Select(operation => operation.ToDto()).ToArray();
        }
        finally { _gate.Release(); }
    }

    internal async ValueTask<IModuleWorkLease> AdmitOrderObservationAsync(CancellationToken ct) => await _work.AdmitAsync(ct);

    internal async Task<CertificateOrderObservationDto?> ObserveOrderUnderLeaseAsync(Guid id, Func<IAcmeService> resolveAcme, CancellationToken ct)
    {
        PersistedOperation? operation;
        await _gate.WaitAsync(ct);
        try { RequireReady(); operation = _operations.GetValueOrDefault(id); }
        finally { _gate.Release(); }
        if (operation is null) return null;
        if (!RequiresOrderReconciliation(operation) || operation.Order is null)
            return new CertificateOrderObservationDto(operation.ToDto(), "identity-unavailable");

        var status = await resolveAcme().ObserveOrderAsync(operation.Order, ct);
        return new CertificateOrderObservationDto(operation.ToDto(), status);
    }

    private async Task RecordOrderAsync(Guid id, AcmeOrderIdentity identity)
    {
        await _gate.WaitAsync();
        try
        {
            var operation = _operations[id];
            if (operation.State != CertificateOperationState.Running || operation.Order is not null)
                throw new ResidentWorkCompletionException(new InvalidOperationException("Invalid ACME order checkpoint."));
            _operations[id] = operation with { Order = identity };
            try { await SaveLedgerAsync(CancellationToken.None); }
            catch (Exception error)
            {
                _operations[id] = operation;
                throw new ResidentWorkCompletionException(error);
            }
        }
        finally { _gate.Release(); }
    }

    private async Task RecordOrderKeyAsync(Guid id, string privateKey, RenewalRecoveryBaseline? baseline = null)
    {
        await _gate.WaitAsync();
        try
        {
            var operation = _operations[id];
            try
            {
                if (operation.State != CertificateOperationState.Running || operation.Order is not { } order
                    || operation.ProtectedOrderKey is not null || privateKey.Length is 0 or > 16384)
                    throw new InvalidOperationException("Invalid ACME certificate key checkpoint.");
                var protector = OrderKeyProtector(_protection!, id, operation.CertificateId, order);
                _operations[id] = operation with { ProtectedOrderKey = protector.Protect(privateKey),
                    ProtectedRenewalBaseline = baseline is null ? null
                        : protector.CreateProtector("renewal-baseline").Protect(JsonSerializer.Serialize(baseline, Json)) };
                await SaveLedgerAsync(CancellationToken.None);
            }
            catch (Exception error)
            {
                _operations[id] = operation;
                throw new ResidentWorkCompletionException(error);
            }
        }
        finally { _gate.Release(); }
    }

    internal static IDataProtector OrderKeyProtector(IDataProtectionProvider protection, Guid operationId, Guid certificateId,
        AcmeOrderIdentity order) => protection.CreateProtector("RelaxKonOS.Certificate.AcmeOrderKey.v1", operationId.ToString("D"),
            certificateId.ToString("D"), order.Directory.AbsoluteUri, order.Account.AbsoluteUri, order.AccountThumbprint, order.Order.AbsoluteUri);

    public async Task<CertificateRenewalInfoDto> GetRenewalInfoAsync(Guid certificateId, bool automaticEnabled, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RequireReady();
            var retry = await _renewalAttempts.GetScheduleAsync(certificateId, cancellationToken);
            var attempts = _operations.Values.Where(operation => operation.CertificateId == certificateId && operation.Kind == "renew")
                .Reverse().Take(5).Select(operation => new CertificateRenewalAttemptDto(operation.Actor == AutomaticRenewalActor, operation.ToDto())).ToArray();
            return new CertificateRenewalInfoDto(automaticEnabled, retry.ConsecutiveFailures, retry.RetryAfter, retry.Exhausted, attempts);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<CertificateRenewalAttemptDto>> GetRenewalHistoryAsync(Guid certificateId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { RequireReady(); return _operations.Values.Where(o => o.CertificateId == certificateId && o.Kind == "renew")
            .Reverse().Select(o => new CertificateRenewalAttemptDto(o.Actor == AutomaticRenewalActor, o.ToDto())).ToArray(); }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<CertificateRenewalRunDto>> GetManualRenewalRunsAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { RequireReady(); return _operations.Values.Where(o => o.Kind == "renew" && o.Actor != AutomaticRenewalActor)
            .Select(o => new CertificateRenewalRunDto(o.OperationId, o.StartedAt ?? o.CompletedAt ?? DateTimeOffset.UtcNow,
                o.CompletedAt, false, o.State == CertificateOperationState.Succeeded ? 1 : 0,
                o.State == CertificateOperationState.Failed ? 1 : 0,
                o.State is CertificateOperationState.Queued or CertificateOperationState.Running ? 1 : 0,
                o.State == CertificateOperationState.Cancelled ? 1 : 0)).ToArray(); }
        finally { _gate.Release(); }
    }

    public async Task<CertificateOperationDto?> CancelAsync(Guid id, Func<Task<bool>> canCancel, CancellationToken cancellationToken)
    {
        CancellationTokenSource? source = null;
        CertificateOperationDto? result;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!await canCancel()) throw new UnauthorizedAccessException();
            RequireReady();
            if (!_operations.TryGetValue(id, out var operation)) return null;
            if (operation.ProblemCode == ChallengeOwnershipProblem || operation.Revocation is not null) return operation.ToDto();
            if (operation.State is CertificateOperationState.Succeeded or CertificateOperationState.Failed or CertificateOperationState.Cancelled) return operation.ToDto();
            _cancellations.TryGetValue(id, out source);
            _operations[id] = operation with { Stage = "cancel-requested" };
            try { await SaveAsync(cancellationToken); }
            catch { _operations[id] = operation; throw; }
            result = _operations[id].ToDto();
        }
        finally { _gate.Release(); }
        try { source?.Cancel(); } catch (ObjectDisposedException) { /* The actual task already completed. */ }
        return result;
    }

    private async Task RunAsync(Guid id, Guid certificateId, string kind, Func<CancellationToken, Task<string>> action, CancellationTokenSource linked)
    {
        try
        {
            // Persistence failures are ownership failures, not business failures to retry with another terminal write.
            if (!await MarkRunningAsync(id, CancellationToken.None)) return;
            _logger.LogInformation("Certificate operation started. OperationId={OperationId} CertificateId={CertificateId}", id, certificateId);
            var state = CertificateOperationState.Failed;
            string problem;
            try
            {
                var certificateGate = _certificateGates.GetOrAdd(certificateId, static _ => new SemaphoreSlim(1, 1));
                await certificateGate.WaitAsync(linked.Token);
                try
                {
                    linked.Token.ThrowIfCancellationRequested();
                    problem = await IsRevocationBlockedAsync(id, certificateId) ? RevocationRecoveryProblem
                        : await IsKestrelRecoveryBlockedAsync(certificateId) ? KestrelRecoveryPending : await action(linked.Token);
                }
                finally { certificateGate.Release(); }
                if (kind == "revoke" && await HasRevocationCheckpointAsync(id))
                {
                    if (problem.Length != 0)
                    {
                        await HoldPendingRevocationAsync(linked.Token);
                        return;
                    }
                    state = CertificateOperationState.Succeeded;
                }
                else
                {
                    state = linked.IsCancellationRequested ? CertificateOperationState.Cancelled : string.IsNullOrEmpty(problem) ? CertificateOperationState.Succeeded : CertificateOperationState.Failed;
                    if (linked.IsCancellationRequested) problem = "certificate.operation_cancelled";
                }
            }
            catch (CertificateChallengeCleanupException error)
            {
                if (error.InnerException is AggregateException failures
                    && failures.InnerExceptions.Any(failure => failure is CertificateOperationException { ProblemCode: ChallengeOwnershipProblem }))
                {
                    await _gate.WaitAsync();
                    try
                    {
                        _operations[id] = MarkChallengeCleanupPending(_operations[id]);
                        await SaveAsync(CancellationToken.None);
                    }
                    finally { _gate.Release(); }
                }
                throw;
            }
            catch (ResidentWorkCompletionException) { throw; }
            catch (CertificateOperationException error) { problem = error.ProblemCode; }
            catch (OperationCanceledException) { state = CertificateOperationState.Cancelled; problem = "certificate.operation_cancelled"; }
            catch (Exception error) { _logger.LogError(error, "Certificate operation failed. OperationId={OperationId}", id); problem = "certificate.operation_failed"; }
            if (state != CertificateOperationState.Succeeded && kind == "revoke" && await HasRevocationCheckpointAsync(id))
            {
                await HoldPendingRevocationAsync(linked.Token);
                return;
            }
            await CompleteAsync(id, state, problem, CancellationToken.None);
        }
        finally { _cancellations.TryRemove(id, out _); linked.Dispose(); }
    }

    private async Task<bool> MarkRunningAsync(Guid id, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var operation = _operations[id];
            if (operation.State == CertificateOperationState.Cancelled) return false;
            var stage = operation is { Kind: "revoke", Stage: "cancel-requested" } ? operation.Stage : "running";
            _operations[id] = operation with { State = CertificateOperationState.Running, Stage = stage, StartedAt = DateTimeOffset.UtcNow };
            try { await SaveAsync(ct); }
            catch { _operations[id] = operation; throw; }
            return true;
        }
        finally { _gate.Release(); }
    }

    private async Task CompleteAsync(Guid id, CertificateOperationState state, string problemCode, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var operation = _operations[id];
            if (operation.State == CertificateOperationState.Cancelled && state != CertificateOperationState.Cancelled) return;
            var interrupted = problemCode == InterruptedProblem;
            var completed = operation with { State = state, Stage = interrupted ? "interrupted" : state.ToString().ToLowerInvariant(),
                ProblemCode = problemCode, CompletedAt = DateTimeOffset.UtcNow,
                PendingAttempt = operation.Kind == "renew" && !interrupted &&
                    state is CertificateOperationState.Failed or CertificateOperationState.Succeeded ? _renewalAttempts.Policy : null,
                Order = interrupted || state == CertificateOperationState.Cancelled ? operation.Order : null, Challenges = null, Revocation = null,
                ProtectedOrderKey = interrupted ? operation.ProtectedOrderKey : null,
                ProtectedRenewalBaseline = interrupted ? operation.ProtectedRenewalBaseline : null,
                NginxRenewal = state == CertificateOperationState.Succeeded ? operation.NginxRenewal : null };
            _operations[id] = completed;
            try
            {
                await SaveAsync(ct);
                if (state == CertificateOperationState.Succeeded && _certificateChanges.CurrentCount == 0) _certificateChanges.Release();
                if (completed.NginxRenewal is not null && _nginxRenewalsChanged.CurrentCount == 0) _nginxRenewalsChanged.Release();
                _logger.LogInformation("Certificate operation completed. OperationId={OperationId} CertificateId={CertificateId} Kind={Kind} State={State} ProblemCode={ProblemCode}",
                    id, completed.CertificateId, completed.Kind, state, problemCode);
                if (completed.PendingAttempt is not null) await FlushAttemptsAsync(ct);
            }
            catch
            {
                // A terminal file write may have committed. Never overwrite it with a stale running entry.
                if (completed.PendingAttempt is not null) _ready = false;
                else _operations[id] = operation;
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    // Under _gate, finish only the local writes. The original CA action must never run on replay.
    private async Task FlushAttemptsAsync(CancellationToken ct)
    {
        var pending = _operations.Values.Where(o => o.PendingAttempt is not null).OrderBy(o => o.CompletedAt).ToArray();
        if (pending.Length == 0) return;
        foreach (var op in pending)
        {
            if (op.State == CertificateOperationState.Failed)
                await _certificates.UpdateRenewalOutcomeAsync(op.CertificateId, null, op.ProblemCode, ct);
            await _renewalAttempts.RecordAsync(op.ToDto(), op.PendingAttempt!, ct);
        }
        foreach (var op in pending) _operations[op.OperationId] = op with { PendingAttempt = null };
        try { await SaveLedgerAsync(ct); }
        catch
        {
            foreach (var op in pending) _operations[op.OperationId] = op;
            throw;
        }
    }

    private async Task LoadAndRecoverAsync(CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var history = ReadLedger(_path);
            await _journal.VerifyHistoryAsync(history.Select(Entry), ct);
            if (history.Length == 0) return;
            foreach (var item in history)
            {
                PersistedOperation recovered;
                try
                {
                    foreach (var challenge in item.Challenges ?? [])
                        await (_challengeFiles ?? throw new InvalidOperationException("WebRoot cleanup ownership is unavailable.")).RemoveOwnedAsync(challenge, ct);
                    recovered = item.Revocation is not null ? await RecoverRevocationAsync(item, ct)
                        : item.State is CertificateOperationState.Queued or CertificateOperationState.Running
                        ? item with { State = CertificateOperationState.Failed, Stage = "interrupted", ProblemCode = InterruptedProblem, CompletedAt = DateTimeOffset.UtcNow,
                            Challenges = null, NginxRenewal = null }
                        : item;
                }
                catch (CertificateOperationException error) when (error.ProblemCode == ChallengeOwnershipProblem)
                {
                    recovered = MarkChallengeCleanupPending(item);
                }
                if (recovered.KestrelRecovery is { Completed: false } checkpoint && await IsKestrelRecoveryCommittedAsync(checkpoint, ct))
                    recovered = CompleteKestrelRecovery(recovered, checkpoint);
                _operations[recovered.OperationId] = recovered;
                _byIdempotency[recovered.IdempotencyKey] = recovered.OperationId;
            }
            await SaveAsync(ct);
            await FlushAttemptsAsync(ct);
        }
        catch (JsonException error) { throw new InvalidOperationException("Certificate operation ledger is invalid; its responsibility cannot be established.", error); }
    }

    private static PersistedOperation MarkChallengeCleanupPending(PersistedOperation operation) =>
        operation with { State = CertificateOperationState.Running, Stage = "challenge-cleanup-required",
            ProblemCode = ChallengeOwnershipProblem, CompletedAt = null };

    private async Task SaveAsync(CancellationToken ct)
    {
        await SaveLedgerAsync(ct);
        await _journal.UpsertAsync(_operations.Values.Select(Entry), ct);
    }

    private Task SaveLedgerAsync(CancellationToken ct) =>
        PinnedJsonLedger.SaveAsync(_path, _operations.Values, Json, ct, allowDataLink: true);

    private sealed record PersistedOperation(Guid OperationId, string IdempotencyKey, Guid CertificateId, string Kind, string? Actor,
        CertificateOperationState State, string Stage, string ProblemCode, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AcmeOrderIdentity? Order = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WebRootChallengeFile[]? Challenges = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? WebsitePublicationId = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RevocationCheckpoint? Revocation = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] NginxRenewalCheckpoint? NginxRenewal = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ProtectedOrderKey = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ProtectedRenewalBaseline = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] KestrelRecoveryCheckpoint? KestrelRecovery = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RenewalAttemptPolicy? PendingAttempt = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DeletionRevision = null)
    {
        public CertificateOperationDto Replay(string? revision) => DeletionRevision == revision ? ToDto()
            : new(Guid.Empty, CertificateId, Kind, CertificateOperationState.Failed, "validation", "certificate.removal_changed", null, null);

        public CertificateOperationDto ToDto() => new(OperationId, CertificateId, Kind, State, Stage, ProblemCode, StartedAt, CompletedAt);
    }
}

internal sealed class CertificateChallengeCleanupException(IReadOnlyList<Exception> failures)
    : InvalidOperationException("Certificate challenge cleanup is unconfirmed.", new AggregateException(failures));

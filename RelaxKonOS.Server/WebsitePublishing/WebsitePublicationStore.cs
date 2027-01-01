using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Protocol.WebsitePublishing;
using RelaxKonOS.ServerModule.WebServer.Contracts;

namespace RelaxKonOS.Server.WebsitePublishing;

/// <summary>Crash-safe, secret-free authority for website-publishing work. Active work is never replayed on restart.</summary>
internal sealed class WebsitePublicationStore
{
    private const int RetainedOperations = 200;
    private readonly object _gate = new();
    private readonly string _path;
    private readonly IDataProtector _protector;
    private byte[]? _committed;
    private sealed record Envelope(byte[] Ciphertext);
    private readonly Dictionary<Guid, Entry> _entries = [];
    private bool _unavailable;
    private static readonly JsonSerializerOptions Json = new(RelaxKonOsJsonOptions.Default)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    internal sealed record Entry(WebsitePublicationOperationDto Operation, string ActorReference, string IdempotencyReference,
        string RequestReference, WebsiteBootstrapBinding? Binding = null);

    public WebsitePublicationStore(IHostEnvironment environment, IDataProtectionProvider keys)
    {
        _path = Path.Combine(environment.ContentRootPath, "data", "website-publications.json");
        _protector = keys.CreateProtector("RelaxKonOS.WebsitePublication.Ledger.v1", Path.GetFullPath(_path));
        try
        {
            _committed = ReadLedger();
            if (_committed is null) return;
            var envelope = JsonSerializer.Deserialize<Envelope>(_committed, Json) ?? throw new JsonException();
            var payload = _protector.Unprotect(envelope.Ciphertext);
            foreach (var entry in JsonSerializer.Deserialize<Entry[]>(payload, Json) ?? throw new JsonException())
            {
                if (!Valid(entry) || !_entries.TryAdd(entry.Operation.OperationId, entry)) throw new JsonException();
            }
        }
        catch { _unavailable = true; }
    }

    public static bool Active(WebsitePublicationOperationDto operation) => operation.State is WebsitePublicationState.Queued or WebsitePublicationState.Running;

    public WebsitePublicationOperationDto Start(PublishWebsiteRequest request, string actor, string idempotencyKey, Action validateNew, out bool created)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var actorReference = Reference(actor);
            var idempotencyReference = Reference(actorReference + "\n" + idempotencyKey);
            var requestReference = Reference(RequestIdentity(request));
            var existing = _entries.Values.FirstOrDefault(entry => entry.IdempotencyReference == idempotencyReference);
            if (existing is not null)
            {
                if (existing.RequestReference != requestReference) throw new WebsitePublicationException("website.idempotency_conflict", 400);
                created = false;
                return existing.Operation;
            }
            if (_entries.Values.Any(entry => HasUnverifiedSite(entry.Operation) && ConflictsWith(entry.Operation, request)))
                throw new WebsitePublicationException("website.recheck_required");
            if (_entries.Values.Any(entry => Active(entry.Operation) && ConflictsWith(entry.Operation, request)))
                throw new WebsitePublicationException("website.operation_conflict");

            validateNew();
            var now = DateTimeOffset.UtcNow;
            var operation = new WebsitePublicationOperationDto(Guid.NewGuid(), request.ApplicationId, request.WebServerId, request.Domain,
                null, request.CertificateId, null, WebsitePublicationState.Queued, WebsitePublicationStage.Queued, "", null, [], now, null, null);
            _entries.Add(operation.OperationId, new Entry(operation, actorReference, idempotencyReference, requestReference));
            Commit();
            created = true;
            return operation;
        }
    }

    public WebsitePublicationOperationDto? Get(Guid operationId)
    {
        lock (_gate) { EnsureAvailable(); return _entries.GetValueOrDefault(operationId)?.Operation; }
    }

    internal WebsitePublicationOperationDto? GetOwned(Guid operationId, string actor)
    {
        lock (_gate)
        {
            EnsureAvailable();
            return _entries.TryGetValue(operationId, out var entry) && entry.ActorReference == Reference(actor)
                ? entry.Operation : null;
        }
    }

    internal WebsiteBootstrapBinding? GetBootstrapBinding(Guid operationId)
    {
        lock (_gate) { EnsureAvailable(); return _entries.GetValueOrDefault(operationId)?.Binding; }
    }

    internal Guid RecordBootstrapBinding(Guid operationId, WebsiteBootstrapBinding binding)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var before = _entries.GetValueOrDefault(operationId) ?? throw new WebsitePublicationException("website.operation_not_found", 404);
            if (before.Binding is not null || before.Operation.BootstrapResumeStartedAt is not null)
                throw new WebsitePublicationException("website.recheck_required");
            var id = Guid.NewGuid();
            var updated = before with
            {
                Operation = Active(before.Operation)
                    ? before.Operation with { BootstrapBindingOperationId = id, Stage = WebsitePublicationStage.Configuring }
                    : before.Operation with { BootstrapBindingOperationId = id, BootstrapResumeStartedAt = DateTimeOffset.UtcNow },
                Binding = binding,
            };
            if (!Valid(updated)) throw new WebsitePublicationException("website.operation_store_unavailable", 503);
            _entries[operationId] = updated;
            Commit();
            return id;
        }
    }

    public IReadOnlyList<WebsitePublicationOperationDto> History(Guid applicationId, int maximum, string actor)
        => History(operation => operation.ApplicationId == applicationId, maximum, actor);

    internal IReadOnlyList<WebsitePublicationOperationDto> HistoryForSite(string siteId, int maximum, string actor)
        => History(operation => operation.SiteId == siteId, maximum, actor);

    private IReadOnlyList<WebsitePublicationOperationDto> History(Func<WebsitePublicationOperationDto, bool> match, int maximum, string actor)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var owner = Reference(actor);
            return _entries.Values.Where(entry => entry.ActorReference == owner).Select(entry => entry.Operation).Where(match)
                .OrderByDescending(operation => operation.CreatedAt).Take(Math.Clamp(maximum, 1, 100)).ToArray();
        }
    }

    public WebsitePublicationOperationDto Update(Guid operationId, Func<WebsitePublicationOperationDto, WebsitePublicationOperationDto> update)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var before = _entries.GetValueOrDefault(operationId) ?? throw new WebsitePublicationException("website.operation_not_found", 404);
            var after = update(before.Operation);
            var updated = before with { Operation = after };
            if (!Valid(updated)) throw new WebsitePublicationException("website.operation_store_unavailable", 503);
            _entries[operationId] = updated;
            Commit();
            return after;
        }
    }

    /// <summary>
    /// Read-only view of publications with ongoing work or unconfirmed compensation.
    /// Only the coordinator can reconcile active operations.
    /// </summary>
    public IReadOnlyList<WebsitePublicationOperationDto> Pending()
    {
        lock (_gate)
        {
            EnsureAvailable();
            return _entries.Values.Select(entry => entry.Operation).Where(RequiresOwner).ToArray();
        }
    }

    public IReadOnlyList<WebsitePublicationOperationDto> InterruptActive()
    {
        lock (_gate)
        {
            EnsureAvailable();
            var interrupted = _entries.Values.Where(entry => Active(entry.Operation)).Select(entry => entry.Operation).ToArray();
            if (interrupted.Length == 0) return [];
            var now = DateTimeOffset.UtcNow;
            foreach (var operation in interrupted)
            {
                _entries[operation.OperationId] = _entries[operation.OperationId] with { Operation = operation with
                {
                    State = WebsitePublicationState.Interrupted, Stage = WebsitePublicationStage.Interrupted,
                    InterruptedFromStage = operation.Stage,
                    ProblemCode = "website.operation_interrupted",
                    RecoveryProblemCode = operation.Stage == WebsitePublicationStage.Configuring || HasUnverifiedSite(operation)
                        || operation.BootstrapBindingOperationId is not null
                        ? WebsitePublicationProblems.SiteApplicationUnverified : "website.recheck_required",
                    CompletedAt = now,
                } };
            }
            Commit();
            return interrupted;
        }
    }

    private static bool RequiresOwner(WebsitePublicationOperationDto operation) =>
        Active(operation) || HasUnverifiedSite(operation);

    private static bool ConflictsWith(WebsitePublicationOperationDto operation, PublishWebsiteRequest request) =>
        operation.ApplicationId == request.ApplicationId
        || (operation.WebServerId == request.WebServerId && operation.Domain == request.Domain);

    private static bool HasUnverifiedSite(WebsitePublicationOperationDto operation) =>
        operation.ProblemCode == WebsitePublicationProblems.AssociationRecoveryFailed || operation.RecoveryProblemCode == WebsitePublicationProblems.SiteApplicationUnverified;

    private byte[]? ReadLedger()
    {
        try
        {
            if ((File.GetAttributes(_path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("Invalid publication ledger path.");
            return File.ReadAllBytes(_path);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private void Commit()
    {
        try
        {
            var obligations = _entries.Values.Where(entry => RequiresOwner(entry.Operation)).ToArray();
            var history = _entries.Values.Where(entry => !RequiresOwner(entry.Operation))
                .OrderByDescending(entry => entry.Operation.CreatedAt).Take(Math.Max(0, RetainedOperations - obligations.Length));
            var retained = obligations.Concat(history).OrderBy(entry => entry.Operation.CreatedAt).ToArray();
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var encrypted = _protector.Protect(JsonSerializer.SerializeToUtf8Bytes(retained, Json));
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(encrypted), Json);
            var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var created = false;
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    stream.Write(bytes);
                    stream.Flush(flushToDisk: true);
                }
                var current = ReadLedger();
                if (_committed is null ? current != null : current == null || !_committed.AsSpan().SequenceEqual(current))
                    throw new IOException("Publication ledger changed outside its owner.");
                File.Move(temporary, _path, overwrite: _committed != null);
                created = false;
                _committed = bytes;
            }
            finally { if (created) File.Delete(temporary); }
            _entries.Clear();
            foreach (var entry in retained) _entries.Add(entry.Operation.OperationId, entry);
        }
        catch
        {
            _unavailable = true;
            throw new WebsitePublicationException("website.operation_store_unavailable", 503);
        }
    }

    private void EnsureAvailable()
    {
        if (_unavailable) throw new WebsitePublicationException("website.operation_store_unavailable", 503);
    }

    private static string RequestIdentity(PublishWebsiteRequest request) => string.Join('|', request.ApplicationId.ToString("D"), request.WebServerId,
        request.Domain, request.CertificateId?.ToString("D") ?? "-", request.ContactEmail ?? "-", request.AcceptedTerms, request.PublicReachabilityConfirmed, request.Confirmed);
    private static string Reference(string value) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static bool Valid(Entry entry) => entry.Operation is { } operation
        && operation.OperationId != Guid.Empty && operation.ApplicationId != Guid.Empty
        && !string.IsNullOrWhiteSpace(operation.WebServerId) && operation.WebServerId.Length <= 128
        && !string.IsNullOrWhiteSpace(operation.Domain) && operation.Domain.Length <= 253
        && operation.SiteId is null or { Length: > 0 and <= 128 }
        && operation.BootstrapCleanupOperationId != Guid.Empty
        && (operation.BootstrapCleanedAt is null || operation.BootstrapCleanupOperationId is not null)
        && (operation.InterruptedFromStage is null || Enum.IsDefined(operation.InterruptedFromStage.Value))
        && (operation.BootstrapResumedAt is null || operation.BootstrapResumeStartedAt is not null)
        && (entry.Binding is null ? operation.BootstrapBindingOperationId is null
            : operation.BootstrapBindingOperationId is { } id && id != Guid.Empty && id != operation.OperationId
                && entry.Binding.ConfigurationSha256.Length == 64
                && !string.IsNullOrEmpty(entry.Binding.CertificateFingerprint)
                && entry.Binding.Site is { HttpsEnabled: true, AcmeHttp01: true } site
                && site.Id == operation.SiteId && site.ServerId == operation.WebServerId && site.CertificateId == operation.CertificateId
                && site.Bindings is [{ Port: 80 } binding] && binding.Domain == operation.Domain)
        && Enum.IsDefined(operation.State) && Enum.IsDefined(operation.Stage) && operation.CreatedAt != default
        && operation.Checks is not null && operation.Checks.Count <= 8
        && operation.Checks.All(check => !string.IsNullOrWhiteSpace(check.Name) && check.Name.Length <= 32 && check.Observer.Length <= 32 && Enum.IsDefined(check.State))
        && entry.ActorReference.Length == 64 && entry.IdempotencyReference.Length == 64 && entry.RequestReference.Length == 64;
}

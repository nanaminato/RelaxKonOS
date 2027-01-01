using System.Collections.Concurrent;
using Microsoft.AspNetCore.DataProtection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.ServerModule.WebServer.Contracts;

namespace RelaxKonOS.Server.WebServer;

internal sealed record WebServerOperationResult(string ProblemCode, string? SnapshotId = null, bool NativeCompletionConfirmed = false)
{
    public static readonly WebServerOperationResult Success = new("");
}

/// <summary>Allows a long-running web-server operation to publish a durable, client-visible stage.</summary>
internal interface IWebServerOperationProgress
{
    Guid OperationId { get; }
    Task ReportAsync(string stage, CancellationToken cancellationToken);
}

/// <summary>Durable idempotency ledger for host-global web-server changes.
/// It contains only operation metadata and stable problem codes, never config content or command output.</summary>
internal sealed partial class WebServerOperationStore : IHostedService, IDisposable
{
    internal const string NativeReloadDispatchStage = "native-reload-dispatch";
    internal const string NativeReloadConfirmedStage = "native-reload-confirmed";
    internal const string DirectReloadDispatchStage = "direct-reload-dispatch";
    internal const string DirectReloadConfirmedStage = "direct-reload-confirmed";
    internal const string DirectReloadUnconfirmedStage = "direct-reload-recovery-required";
    internal const string NativeLifecycleDispatchStage = "native-lifecycle-dispatch";
    internal const string NativeLifecycleConfirmedStage = "native-lifecycle-confirmed";
    internal const string NativeRecoveryRequired = NginxReloadOutcome.RecoveryRequired;
    private const string IntegrationStaging = "integration-staging";
    private const string IntegrationCleanupRequired = "webserver.integration_cleanup_required";
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<Guid, PersistedOperation> _operations = [];
    private readonly Dictionary<string, Guid> _byIdempotency = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _cancellations = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _instanceGates = new(StringComparer.Ordinal);
    private readonly HostOperationJournal _journal;
    private readonly ResidentBackgroundWorkOwner _workOwner;
    private readonly IPrivilegedNginxOperations? _nativeOperations;
    private readonly WebServerMetadataRepository? _metadata;
    private readonly INativeSiteRecovery? _siteRecovery;
    private readonly IDataProtectionProvider? _publicationKeys;
    private bool _ready;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    private readonly ILogger<WebServerOperationStore> _logger;

    public WebServerOperationStore(IHostEnvironment environment, HostOperationJournal journal, ILogger<WebServerOperationStore> logger, IResidentModuleWorkLeaseSource leases,
        IPrivilegedNginxOperations? nativeOperations = null, WebServerMetadataRepository? metadata = null,
        INativeSiteRecovery? siteRecovery = null, IDataProtectionProvider? publicationKeys = null)
    {
        _path = LedgerPath(environment);
        _journal = journal;
        _logger = logger;
        _workOwner = new ResidentBackgroundWorkOwner(leases, RelaxKonOS.Server.Startup.ServerModules.WebServerId);
        _nativeOperations = nativeOperations;
        _metadata = metadata;
        _siteRecovery = siteRecovery;
        _publicationKeys = publicationKeys;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using var recovery = await _workOwner.AdmitAsync(cancellationToken);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, recovery.Token);
        await _gate.WaitAsync(stopping.Token);
        try
        {
            if (_ready) return;
            try
            {
                await LoadAndRecoverAsync(stopping.Token);
                foreach (var operation in _operations.Values.Where(item => item.ProblemCode == IntegrationCleanupRequired))
                {
                    using var continuation = await _workOwner.AdmitAsync(stopping.Token);
                    continuation.Run(token => ReconcileIntegrationStagingAsync(operation.OperationId, token));
                }
                foreach (var operation in _operations.Values.Where(item => item.ProblemCode == NativeRecoveryRequired))
                {
                    using var continuation = await _workOwner.AdmitAsync(stopping.Token);
                    continuation.Run(async token =>
                    {
                        if (operation.Integration is not null && operation.Compensation is not null)
                            await ReconcileIntegrationCompensationAsync(operation, token);
                        else if (await ReconcileNativeReloadAsync(operation.OperationId, token))
                            await RetireNativeReceiptsAsync([operation.OperationId], token);
                    });
                }
                var pendingRetirements = _operations.Values.Where(item => item.NativeReceiptRetirementPending)
                    .Select(item => item.OperationId).ToArray();
                if (pendingRetirements.Length != 0)
                {
                    using var retirement = await _workOwner.AdmitAsync(stopping.Token);
                    retirement.Run(token => RetireNativeReceiptsAsync(pendingRetirements, token));
                }
                stopping.Token.ThrowIfCancellationRequested();
                _ready = true;
            }
            catch (Exception error)
            {
                recovery.QuarantineStartupFailure(error);
                if (error is OperationCanceledException && cancellationToken.IsCancellationRequested) throw;
                _logger.LogError(error, "Web-server operation startup recovery failed; operation admission remains closed.");
            }
        }
        finally { _gate.Release(); }
    }

    private void RequireReady()
    {
        if (!_ready)
            throw new ModuleUnavailableException("module-load-failed", 30, "Web-server operation startup recovery is not complete.");
    }

    public Task StopAsync(CancellationToken cancellationToken) => _workOwner.StopAsync(cancellationToken);
    public void Dispose() => _workOwner.Dispose();

    public async Task<WebServerOperationDto> StartAsync(string idempotencyKey, string instanceId, string kind, WebServerAdmission admission,
        Func<CancellationToken, Task<WebServerOperationResult>> action, CancellationToken applicationStopping)
        => await StartAsync(idempotencyKey, instanceId, kind, admission, (_, cancellationToken) => action(cancellationToken), applicationStopping);

    internal Task<WebServerOperationDto> StartScopedAsync<TExecution>(string idempotencyKey, string instanceId, string kind, WebServerAdmission admission,
        IServiceScopeFactory scopes, Func<TExecution, OperationProgress, CancellationToken, Task<WebServerOperationResult>> action, CancellationToken applicationStopping)
        where TExecution : notnull =>
        StartAsync(idempotencyKey, instanceId, kind, admission, async (progress, ct) =>
        {
            var scope = scopes.CreateAsyncScope();
            try { return await action(scope.ServiceProvider.GetRequiredService<TExecution>(), progress, ct); }
            finally
            {
                try { await scope.DisposeAsync(); }
                catch (Exception error) { throw new ExecutionCleanupException(error); }
            }
        }, applicationStopping);

    private async Task<WebServerOperationDto> StartAsync(string idempotencyKey, string instanceId, string kind, WebServerAdmission admission,
        Func<OperationProgress, CancellationToken, Task<WebServerOperationResult>> action, CancellationToken applicationStopping)
    {
        var key = $"{kind}:{instanceId}:{idempotencyKey}";
        using var work = await _workOwner.AdmitAsync(applicationStopping);
        await _gate.WaitAsync(applicationStopping);
        try
        {
            RequireReady();
            var actor = admission.Owner;
            if (string.IsNullOrWhiteSpace(actor) || !await admission.CurrentAsync())
                return new WebServerOperationDto(Guid.Empty, instanceId, kind, WebServerOperationState.Failed, "validation",
                    "webserver.admission_denied", null, null, DateTimeOffset.UtcNow);
            if (_byIdempotency.TryGetValue(key, out var existingId))
            {
                var existing = _operations[existingId];
                return string.Equals(existing.Actor, actor, StringComparison.Ordinal) ? existing.ToDto()
                    : new WebServerOperationDto(Guid.Empty, instanceId, kind, WebServerOperationState.Failed, "validation",
                        "webserver.idempotency_conflict", null, null, DateTimeOffset.UtcNow);
            }

            if (HasActiveSiteChange() || HasPendingPublication(instanceId) || _operations.Values.Any(operation => operation.InstanceId == instanceId
                && (operation.ProblemCode is NativeRecoveryRequired or IntegrationCleanupRequired
                    || operation is { Integration: not null, Stage: NativeReloadDispatchStage }
                    || operation.Stage is DirectReloadDispatchStage or DirectReloadConfirmedStage
                    || operation.Stage is NativeLifecycleDispatchStage or NativeLifecycleConfirmedStage
                    || operation is { WebRoot: not null, State: WebServerOperationState.Running })))
                return new WebServerOperationDto(Guid.Empty, instanceId, kind, WebServerOperationState.Failed, "validation",
                    NativeRecoveryRequired, null, null, DateTimeOffset.UtcNow);

            work.Token.ThrowIfCancellationRequested();
            var operation = new PersistedOperation(Guid.NewGuid(), key, instanceId, kind, actor, WebServerOperationState.Queued,
                "queued", "", null, null, null);
            _operations.Add(operation.OperationId, operation);
            _byIdempotency.Add(key, operation.OperationId);
            try { await SaveAsync(CancellationToken.None); }
            catch (Exception error) { work.Fail(error); throw; }
            var cancellation = new CancellationTokenSource();
            _cancellations[operation.OperationId] = cancellation;
            work.Run(stopping => RunAsync(operation.OperationId, instanceId, action, applicationStopping, stopping, cancellation));
            _logger.LogInformation("Web-server operation queued. OperationId={OperationId}, Kind={Kind}, InstanceId={InstanceId}, Actor={Actor}", operation.OperationId, kind, instanceId, actor ?? "<anonymous>");
            return operation.ToDto();
        }
        finally { _gate.Release(); }
    }

    public async Task<WebServerOperationDto?> FindRequestAsync(string idempotencyKey, string instanceId, string kind,
        string? actor, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RequireReady();
            if (!_byIdempotency.TryGetValue($"{kind}:{instanceId}:{idempotencyKey}", out var id)) return null;
            var operation = _operations[id];
            return string.Equals(operation.Actor, actor, StringComparison.Ordinal) ? operation.ToDto() : null;
        }
        finally { _gate.Release(); }
    }

    public async Task<WebServerOperationDto?> GetAsync(Guid operationId, string actor, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try { RequireReady(); return _operations.GetValueOrDefault(operationId) is { SiteChange: null, Publication: null } item
            && item.Actor == actor && !string.IsNullOrEmpty(actor) ? item.ToDto() : null; }
        finally { _gate.Release(); }
    }

    public async Task<WebServerOperationDto?> CancelAsync(Guid operationId, string actor, Func<Task<bool>> current, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RequireReady();
            if (!_operations.TryGetValue(operationId, out var operation) || operation.SiteChange != null || operation.Publication != null
                || string.IsNullOrEmpty(actor) || operation.Actor != actor || !await current()) return null;
            if (_cancellations.TryGetValue(operationId, out var source))
                _ = source.CancelAsync();
            return operation.ToDto();
        }
        finally { _gate.Release(); }
    }

    private async Task RunAsync(Guid operationId, string instanceId, Func<OperationProgress, CancellationToken, Task<WebServerOperationResult>> action,
        CancellationToken applicationStopping, CancellationToken workStopping, CancellationTokenSource cancellation)
    {
        using var progress = new OperationProgress(this, operationId);
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(applicationStopping, workStopping, cancellation.Token);
            var state = WebServerOperationState.Failed;
            var result = new WebServerOperationResult("webserver.operation_failed");
            bool? retireReconciledReceipt = null;
            if (!linked.IsCancellationRequested && !await SetRunningAsync(operationId, CancellationToken.None)) return;
            try
            {
                linked.Token.ThrowIfCancellationRequested();
                var instanceGate = _instanceGates.GetOrAdd(instanceId, static _ => new SemaphoreSlim(1, 1));
                await instanceGate.WaitAsync(linked.Token);
                try
                {
                    result = await action(progress, linked.Token);
                    if (result.ProblemCode == NativeRecoveryRequired)
                    {
                        await PreserveUnknownNativeOperationAsync(operationId);
                        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(applicationStopping, workStopping);
                        retireReconciledReceipt = await ReconcileNativeReloadAsync(operationId, shutdown.Token);
                    }
                }
                finally { instanceGate.Release(); }
                state = string.IsNullOrEmpty(result.ProblemCode) ? WebServerOperationState.Succeeded : WebServerOperationState.Failed;
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
            catch (Exception exception) when (exception is not (NginxProcessCleanupException or NginxWebRootCleanupException or NginxIntegrationCleanupException
                or ExecutionCleanupException or ResidentWorkCompletionException))
            {
                _logger.LogError(exception, "Web-server operation failed unexpectedly. OperationId={OperationId}, InstanceId={InstanceId}", operationId, instanceId);
            }
            if (retireReconciledReceipt is { } retire)
            {
                if (retire) await RetireNativeReceiptsAsync([operationId], workStopping);
                return;
            }
            if (linked.IsCancellationRequested && !result.NativeCompletionConfirmed)
            {
                // Shutdown leaves the original active receipt for startup reconciliation.
                if (applicationStopping.IsCancellationRequested || workStopping.IsCancellationRequested) return;
                if (result.ProblemCode != NginxWebServerManager.UnverifiedSiteReload)
                {
                    state = WebServerOperationState.Cancelled;
                    result = new WebServerOperationResult("webserver.operation_cancelled", result.SnapshotId);
                }
            }
            if (await CompleteAsync(operationId, state, result.ProblemCode, result.SnapshotId))
                await RetireNativeReceiptsAsync([operationId], workStopping);
        }
        finally
        {
            await _gate.WaitAsync();
            try { _cancellations.TryRemove(operationId, out _); cancellation.Dispose(); }
            finally { _gate.Release(); }
        }
    }

    private async Task<bool> ReconcileNativeReloadAsync(Guid operationId, CancellationToken stoppingToken)
    {
        try
        {
            var operation = await ReadOperationAsync(operationId, stoppingToken);
            if (operation.Stage == DirectReloadUnconfirmedStage)
            {
                if (!OperatingSystem.IsWindows() || operation.Kind != "reload" || _nativeOperations == null)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
                    return false;
                }
                while (!await NginxWebServerManager.WindowsReloadAsync(_nativeOperations, operationId, query: true, stoppingToken))
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                // The Windows helper replaces its one proof on the next tracked
                // dispatch. There is no per-operation systemd receipt to retire.
                return await CompleteAsync(operationId, WebServerOperationState.Succeeded, "", null);
            }
            if (operation.WebRoot is not null) return await ReconcileWebRootAsync(operation, stoppingToken);
            var integration = operation.Integration;
            var lifecycle = NativeLifecycleAction(operation.Kind);
            while (!stoppingToken.IsCancellationRequested)
            {
                if (integration is not null && (await ReadOperationAsync(operationId, stoppingToken)).Compensation is not null)
                    return false;
                var result = _nativeOperations is null
                    ? null : await _nativeOperations.QueryReloadReceiptAsync(operationId, stoppingToken, lifecycle);
                if (integration is not null && _nativeOperations is not null
                    && !await NginxWebServerManager.CleanIntegrationStageAsync(_nativeOperations, operationId, stoppingToken))
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                    continue;
                }
                if (result is { Success: true, NginxReloadReceipt: { } receipt } && receipt.OperationId == operationId
                    && (integration is null || receipt.Succeeded && _metadata is not null
                        && await NginxWebServerManager.ConfirmIntegrationAsync(_metadata, integration, operation.InstanceId, stoppingToken)))
                {
                    var state = receipt.Succeeded ? WebServerOperationState.Succeeded : WebServerOperationState.Failed;
                    var problem = receipt.Succeeded ? "" : lifecycle is null ? "webserver.reload_failed" : $"webserver.{operation.Kind}_failed";
                    return await CompleteAsync(operationId, state, problem, null, nativeEvidence: true);
                }
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        return false;
    }

    private async Task ReconcileIntegrationStagingAsync(Guid id, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (_nativeOperations is not null && await NginxWebServerManager.CleanIntegrationStageAsync(_nativeOperations, id, ct))
                {
                    await CompleteAsync(id, WebServerOperationState.Failed, "webserver.operation_interrupted", null);
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task<PersistedOperation> ReadOperationAsync(Guid id, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return _operations[id]; }
        finally { _gate.Release(); }
    }

    private async Task PreserveUnknownNativeOperationAsync(Guid id)
    {
        await _gate.WaitAsync();
        try
        {
            _operations[id] = MarkNativeUnconfirmed(_operations[id]);
            try { await SaveAsync(CancellationToken.None); }
            catch (Exception error) { throw new ResidentWorkCompletionException(error); }
        }
        finally { _gate.Release(); }
    }

    private async Task<bool> SetRunningAsync(Guid id, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var operation = _operations[id];
            if (operation.State == WebServerOperationState.Cancelled) return false;
            _operations[id] = operation with { State = WebServerOperationState.Running, Stage = "running", StartedAt = DateTimeOffset.UtcNow };
            await SaveAsync(ct);
            _logger.LogInformation("Web-server operation started. OperationId={OperationId}, Kind={Kind}, InstanceId={InstanceId}", id, operation.Kind, operation.InstanceId);
            return true;
        }
        finally { _gate.Release(); }
    }

    private async Task<bool> CompleteAsync(Guid id, WebServerOperationState state, string problemCode, string? snapshotId,
        bool nativeEvidence = false)
    {
        await _gate.WaitAsync();
        try
        {
            var operation = _operations[id];
            if (operation.State == WebServerOperationState.Cancelled && state != WebServerOperationState.Cancelled) return false;
            var retireReceipt = nativeEvidence || operation.Stage is NativeReloadConfirmedStage or NativeLifecycleConfirmedStage
                || operation.WebRoot is { Receipts.Length: > 0 };
            _operations[id] = operation with
            {
                State = state, Stage = state.ToString().ToLowerInvariant(), ProblemCode = problemCode,
                SnapshotId = snapshotId ?? operation.SnapshotId, CompletedAt = DateTimeOffset.UtcNow,
                NativeReceiptRetirementPending = retireReceipt,
                Integration = null,
                WebRootReceiptIds = operation.WebRoot?.Receipts,
                WebRoot = null,
            };
            try { await SaveAsync(CancellationToken.None); }
            catch (Exception error) { throw new ResidentWorkCompletionException(error); }
            _logger.LogInformation("Web-server operation state persisted. OperationId={OperationId}, State={State}, Problem={Problem}, SnapshotId={SnapshotId}", id, state, problemCode, snapshotId ?? operation.SnapshotId);
            return retireReceipt;
        }
        finally { _gate.Release(); }
    }

    private async Task RetireNativeReceiptsAsync(Guid[] ids, CancellationToken stoppingToken)
    {
        if (_nativeOperations is null) return;
        var pending = ids.ToList();
        try
        {
            while (pending.Count != 0 && !stoppingToken.IsCancellationRequested)
            {
                for (var index = 0; index < pending.Count && !stoppingToken.IsCancellationRequested;)
                {
                    if (await TryRetireNativeReceiptAsync(pending[index], stoppingToken)) pending.RemoveAt(index);
                    else index++;
                }
                if (pending.Count != 0) await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private async Task<bool> TryRetireNativeReceiptAsync(Guid id, CancellationToken stoppingToken)
    {
        var original = await ReadOperationAsync(id, stoppingToken);
        var receipts = original.WebRootReceiptIds ?? [id];
        foreach (var receipt in receipts)
            if (!(await _nativeOperations!.RetireReloadReceiptAsync(receipt, stoppingToken)).Success) return false;
        if (original.WebRootReceiptIds is null && original.Compensation is { } compensation
            && !(await _nativeOperations!.RetireReloadReceiptAsync(compensation.Id, stoppingToken)).Success)
            return false;

        await _gate.WaitAsync();
        try
        {
            _operations[id] = _operations[id] with { NativeReceiptRetirementPending = false };
            try { await SaveAsync(CancellationToken.None); }
            catch (Exception error) { throw new ResidentWorkCompletionException(error); }
        }
        finally { _gate.Release(); }
        return true;
    }

    private async Task ReportStageAsync(Guid id, string stage, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!_operations.TryGetValue(id, out var operation)
                || operation.State is WebServerOperationState.Succeeded or WebServerOperationState.Failed or WebServerOperationState.Cancelled)
                return;
            _operations[id] = operation with { Stage = stage };
            try { await SaveAsync(CancellationToken.None); }
            catch (Exception error) { throw new ResidentWorkCompletionException(error); }
        }
        finally { _gate.Release(); }
    }

    private async Task CheckpointIntegrationAsync(Guid id, NginxIntegrationCheckpoint checkpoint, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _operations[id] = _operations[id] with
            {
                Stage = IntegrationStaging, SnapshotId = checkpoint.Snapshot.Id, Integration = checkpoint,
            };
            try { await SaveAsync(CancellationToken.None); }
            catch (Exception error) { throw new ResidentWorkCompletionException(error); }
        }
        finally { _gate.Release(); }
    }

    private static string LedgerPath(IHostEnvironment environment) =>
        Path.Combine(environment.ContentRootPath, "data", "webserver-operations.json");

    internal static IReadOnlyList<WebServerOperationDto> ReadPending(IHostEnvironment environment) =>
        ReadLedger(LedgerPath(environment))
            .Where(operation => operation.NativeReceiptRetirementPending
                || operation.State is WebServerOperationState.Queued or WebServerOperationState.Running)
            .Select(operation => operation.ToDto()).ToArray();

    internal static bool SettledForPurge(string path, out string? stamp)
    {
        var options = new JsonSerializerOptions(Json) { AllowDuplicateProperties = false };
        var entries = PinnedJsonLedger.Read<PersistedOperation[]>(path, options, out stamp) ?? [];
        var ids = new HashSet<Guid>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        return entries.All(item => item != null && item.OperationId != Guid.Empty && ids.Add(item.OperationId)
            && !string.IsNullOrWhiteSpace(item.IdempotencyKey) && keys.Add(item.IdempotencyKey)
            && !string.IsNullOrWhiteSpace(item.InstanceId) && !string.IsNullOrWhiteSpace(item.Kind)
            && item.State is WebServerOperationState.Succeeded or WebServerOperationState.Failed or WebServerOperationState.Cancelled
            && item.CompletedAt != null && !item.NativeReceiptRetirementPending
            && item.ProblemCode is not (NativeRecoveryRequired or IntegrationCleanupRequired or "nginx.recovery_required")
            && item.Integration == null && item.WebRoot == null && ValidPublication(item)
            && (item.SiteChange == null || SiteState(item.SiteChange.Stage) == item.State));
    }

    private static PersistedOperation[] ReadLedger(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<PersistedOperation[]>(File.ReadAllText(path), Json)
                ?? throw new InvalidDataException("The web-server ledger must contain an operation array.");
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    private async Task LoadAndRecoverAsync(CancellationToken ct)
    {
        var items = ReadLedger(_path);
        if (items.Length == 0) return;
        _operations.Clear();
        _byIdempotency.Clear();
        foreach (var item in items)
        {
            if (!ValidPublication(item)) throw new InvalidDataException("Inconsistent publication receipt.");
            var recovered = item switch
            {
                { State: WebServerOperationState.Running, Publication: not null } => UnconfirmedPublication(item),
                { State: WebServerOperationState.Running, SiteChange: not null } => await InspectSiteRecoveryAsync(item, ct),
                { State: WebServerOperationState.Running, WebRoot: not null } => MarkNativeUnconfirmed(item),
                { State: WebServerOperationState.Running, Stage: NativeReloadDispatchStage or NativeReloadConfirmedStage } => MarkNativeUnconfirmed(item),
                { State: WebServerOperationState.Running, Stage: NativeLifecycleDispatchStage or NativeLifecycleConfirmedStage } => MarkNativeUnconfirmed(item),
                { State: WebServerOperationState.Running, Stage: DirectReloadDispatchStage } => MarkNativeUnconfirmed(item),
                { State: WebServerOperationState.Running, Stage: DirectReloadConfirmedStage } =>
                    item with { State = WebServerOperationState.Succeeded, Stage = "succeeded", CompletedAt = DateTimeOffset.UtcNow },
                { State: WebServerOperationState.Running, Stage: IntegrationStaging } =>
                    item with { ProblemCode = IntegrationCleanupRequired },
                { ProblemCode: NativeRecoveryRequired } => item,
                { State: WebServerOperationState.Queued or WebServerOperationState.Running } =>
                    item with
                    {
                        State = WebServerOperationState.Failed, Stage = "interrupted", ProblemCode = "webserver.operation_interrupted",
                        CompletedAt = DateTimeOffset.UtcNow,
                    },
                _ => item,
            };
            _operations.Add(recovered.OperationId, recovered);
            _byIdempotency.Add(recovered.IdempotencyKey, recovered.OperationId);
        }
        await SaveAsync(ct);
    }

    private static PersistedOperation MarkNativeUnconfirmed(PersistedOperation operation) =>
        operation with { Stage = operation.Stage is DirectReloadDispatchStage or DirectReloadUnconfirmedStage
            ? DirectReloadUnconfirmedStage : "native-recovery-required", ProblemCode = NativeRecoveryRequired };

    internal static NginxSystemServiceAction? NativeLifecycleAction(string kind) => kind switch
    {
        "start" => NginxSystemServiceAction.Start,
        "stop" => NginxSystemServiceAction.Stop,
        "restart" => NginxSystemServiceAction.Restart,
        _ => null,
    };

    private async Task SaveAsync(CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        var temp = _path + ".tmp";
        await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(output, _operations.Values, Json, ct);
            output.Flush(flushToDisk: true);
        }
        File.Move(temp, _path, true);
        if (OperatingSystem.IsLinux())
        {
            LinuxDirectorySync.Flush(directory);
            LinuxDirectorySync.Flush(Path.GetDirectoryName(directory)!);
        }
        await _journal.UpsertWebAsync(_operations.Values.Select(operation => new WebServerOperationJournalEntry(operation.ToDto(), operation.IdempotencyKey, operation.Actor)), ct);
    }

    private sealed record PersistedOperation(Guid OperationId, string IdempotencyKey, string InstanceId, string Kind, string? Actor,
        WebServerOperationState State, string Stage, string ProblemCode, string? SnapshotId, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt,
        bool NativeReceiptRetirementPending = false, NginxIntegrationCheckpoint? Integration = null,
        NamedCompensation? Compensation = null, NginxWebRootCheckpoint? WebRoot = null, Guid[]? WebRootReceiptIds = null,
        NativeSiteCheckpoint? SiteChange = null, NginxPublicationReceipt? Publication = null, string? PublicationCheckpoint = null)
    {
        public WebServerOperationDto ToDto() => new(OperationId, InstanceId, Kind, State, Stage, ProblemCode, SnapshotId, StartedAt, CompletedAt,
            Compensation?.Id);
    }

    private sealed class ExecutionCleanupException(Exception inner) : InvalidOperationException("Web-server execution scope did not drain.", inner);

    internal sealed partial class OperationProgress(WebServerOperationStore owner, Guid operationId) : IWebServerOperationProgress, IDisposable
    {
        private IDisposable? _execution;

        public Guid OperationId => operationId;

        // The durable owner outlives both the executor call and its DI scope.
        internal void HoldExecution(IDisposable lease)
        {
            if (_execution is not null)
            {
                lease.Dispose();
                throw new InvalidOperationException("This WebServer operation already holds execution code.");
            }
            _execution = lease;
        }

        public void Dispose() => _execution?.Dispose();

        public Task ReportAsync(string stage, CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(stage);
            return owner.ReportStageAsync(operationId, stage, cancellationToken);
        }

        internal Task CheckpointIntegrationAsync(NginxIntegrationCheckpoint checkpoint, CancellationToken ct) =>
            owner.CheckpointIntegrationAsync(operationId, checkpoint, ct);
    }
}

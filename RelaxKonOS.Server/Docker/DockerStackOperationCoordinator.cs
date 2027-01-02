using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Docker;

/// <summary>
/// Owns the lifecycle of every durable Compose stack operation. It lets an operation survive the HTTP request and the
/// phone that started it, and it is the single authority for idempotency and for serializing changes to
/// one project while other projects keep working.
///
/// The outcome is always derived from the Engine, never from the Compose source: after every command the
/// coordinator observes the project's containers and reports what is actually there. A deployment that
/// returns non-zero but leaves services running is a partial failure, not a failure, and a whole-project
/// atomic rollback is never claimed.
/// </summary>
internal sealed class DockerStackOperationCoordinator(
    DockerStackOperationStore operations,
    IServiceScopeFactory scopes,
    IOptions<DockerComposeOptions> options,
    IHostApplicationLifetime lifetime,
    IOperationalEventPublisher eventPublisher,
    ILogger<DockerStackOperationCoordinator> logger, IResidentModuleWorkLeaseSource leases,
    DockerComposeExecution? execution = null) : IHostedService, IDisposable
{
    private readonly DockerComposeExecution _outcomeExecution = execution ?? DockerComposeExecution.Shared;
    private readonly ResidentBackgroundWorkOwner _workOwner = new(leases, RelaxKonOS.Server.Startup.ServerModules.DockerId);
    internal bool HasResponsibility => _workOwner.HasResponsibility;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _cancellations = new();
    private readonly ConcurrentDictionary<Guid, Task> _running = new();
    private static readonly TimeSpan ObservationRetryDelay = TimeSpan.FromSeconds(5);
    private bool _ready;
    private bool _stopping;

    /// <summary>Queues a deployment (or an update, which is the same Compose call), or returns the
    /// operation already bound to this idempotency key.</summary>
    public async Task<DockerStackOperationDto> DeployAsync(Func<Task<bool>> canQueue, DockerStackDeployRequest request, string actor, string key, CancellationToken ct = default)
    {
        if (request.Definition == null) throw new DockerStackException(DockerStackProblem.InvalidCompose, 400);
        if (string.IsNullOrWhiteSpace(request.DefinitionVersion)) throw new DockerStackException(DockerStackProblem.DefinitionChanged, 428);
        var definition = request.Definition;
        Preflight(definition);
        DockerApplicationResourcePolicy.RequireUnmanagedProject(definition.Name);
        // The approval the operator gave is bound to one exact document. A submission whose source no
        // longer matches the preview it carries is refused instead of being applied silently.
        if (!DockerStackValidation.MatchesDraft(definition.Name, definition.ComposeYaml, request.DefinitionVersion))
            throw new DockerStackException(DockerStackProblem.DefinitionChanged, 409);

        return await StartOperationAsync(canQueue, DockerStackOperationKind.Deploy, definition.Name, request, actor, key,
            DockerStackValidation.Reference($"{DockerStackOperationKind.Deploy}|{definition.Name}|{request.DefinitionVersion}"), ct);
    }

    internal async Task PreflightManagedAsync(ManagedComposePlan plan, CancellationToken ct)
    {
        using var work = await _workOwner.AdmitAsync(ct);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, work.Token);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IDockerComposeService>().PreviewManagedAsync(plan, cancellation.Token);
        }
        catch (DockerComposeCleanupException error)
        {
            work.Fail(error);
            throw;
        }
    }

    internal Task<DockerStackOperationDto> DeployManagedAsync(ManagedComposePlan plan,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> environment,
        Guid applicationOperationId, string credentialRevision, CancellationToken ct = default, ManagedComposeRetention? retained = null)
    {
        if (applicationOperationId == Guid.Empty || string.IsNullOrWhiteSpace(credentialRevision))
            throw new DockerStackException(DockerStackProblem.IdempotencyRequired, 400);
        var values = environment.ToDictionary(service => service.Key,
            service => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(service.Value, StringComparer.Ordinal),
            StringComparer.Ordinal);
        var definition = plan.RenderDeployment(out _, values);
        var version = DockerStackValidation.DefinitionVersion(definition.Name, definition.ComposeYaml);
        return StartOperationAsync(null, DockerStackOperationKind.Deploy, definition.Name, null, ManagedActor(plan.InstanceId),
            applicationOperationId.ToString("N"), ManagedRequestReference(version, DockerStackValidation.Reference(credentialRevision)),
            ct, new ManagedDeployment(plan, values, Reinstall: retained));
    }

    internal Task<DockerStackOperationDto> RetainManagedAsync(ManagedComposeRetention target,
        Guid applicationOperationId, string proofReference, CancellationToken ct) =>
        StartOperationAsync(null, DockerStackOperationKind.Delete, target.Plan.Project, null, ManagedActor(target.Plan.InstanceId),
            applicationOperationId.ToString("N"), RetentionReference(target.Revision.InputReference, proofReference),
            ct, new ManagedDeployment(target.Plan, null, target));

    internal DockerStackOperationDto? GetRetentionByRequest(Guid instanceId, Guid applicationOperationId, string planReference,
        string proofReference) => operations.FindIdempotent(DockerStackOperationKind.Delete, ManagedActor(instanceId),
            applicationOperationId.ToString("N"), RetentionReference(planReference, proofReference))?.Operation;

    private static string RetentionReference(string planReference, string proofReference) =>
        DockerStackValidation.Reference($"managed-retain|{planReference}|{proofReference}");

    internal DockerStackOperationDto? GetManagedByRequest(Guid instanceId, Guid applicationOperationId, string planReference,
        string credentialReference) => operations.FindIdempotent(DockerStackOperationKind.Deploy, ManagedActor(instanceId),
            applicationOperationId.ToString("N"), ManagedRequestReference(planReference, credentialReference))?.Operation;

    private static string ManagedRequestReference(string planReference, string credentialReference) =>
        DockerStackValidation.Reference($"managed-deploy|{planReference}|{credentialReference}");

    private static string ManagedActor(Guid instanceId) => $"container-application:{instanceId:N}";

    private sealed record ManagedDeployment(ManagedComposePlan Plan,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? Environment, ManagedComposeRetention? Retention = null,
        ManagedComposeRetention? Reinstall = null);

    /// <summary>Queues a whole-project lifecycle action.</summary>
    public async Task<DockerStackOperationDto> ApplyActionAsync(Func<Task<bool>> canQueue, string name, DockerStackOperationKind kind, string expectedRevision, bool confirmed, string actor, string key, CancellationToken ct = default)
    {
        if (!DockerStackValidation.IsValidProjectName(name))
            throw new DockerStackException(DockerStackProblem.InvalidName, 400);
        DockerApplicationResourcePolicy.RequireUnmanagedProject(name);
        if (!confirmed)
            throw new DockerStackException(DockerStackProblem.ConfirmationRequired, 400);
        if (!DockerStackValidation.IsValidReference(expectedRevision))
            throw new DockerStackException(DockerStackProblem.DefinitionChanged, 428);
        if (kind is not (DockerStackOperationKind.Start or DockerStackOperationKind.Stop or
            DockerStackOperationKind.Restart or DockerStackOperationKind.Delete or DockerStackOperationKind.Discard))
            throw new DockerStackException(DockerStackProblem.ValidationFailed, 400);
        return await StartOperationAsync(canQueue, kind, name, null, actor, key,
            DockerStackValidation.Reference($"{kind}|{name}|{expectedRevision}"), ct, actionRevision: expectedRevision);
    }

    internal async Task<DockerProjectImpact> InspectActionAsync(string name, DockerStackOperationKind kind, CancellationToken ct = default)
    {
        using var work = await _workOwner.AdmitAsync(ct);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, work.Token);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var compose = scope.ServiceProvider.GetRequiredService<IDockerComposeService>();
            return kind == DockerStackOperationKind.Discard
                ? await compose.InspectDiscardAsync(name, cancellation.Token)
                : await compose.InspectActionAsync(name, cancellation.Token);
        }
        catch (DockerComposeCleanupException error)
        {
            work.Fail(error);
            throw;
        }
    }

    internal DockerStackOperationDto? ReplayAction(string name, DockerStackOperationKind kind,
        string revision, string actor, string key)
    {
        ValidateKey(key);
        return operations.FindIdempotent(kind, actor, key,
            DockerStackValidation.Reference($"{kind}|{name}|{revision}"))?.Operation;
    }

    public DockerStackOperationDto? Get(Guid operationId) => operations.Get(operationId)?.Operation;

    public bool HoldsCleanupResponsibility(Guid operationId) => operations.Get(operationId) is { CleanupPending: true };

    public DockerStackOperationDto? GetByRequest(string actor, string key)
    {
        ValidateKey(key);
        return operations.FindRequest(actor, key)?.Operation;
    }

    public DockerStackOperationDto? GetActive(string project) => operations.GetActive(project)?.Operation;

    public IReadOnlyList<DockerStackOperationDto> History(string project, int limit)
    {
        if (!DockerStackValidation.IsValidProjectName(project))
            throw new DockerStackException(DockerStackProblem.InvalidName, 400);
        return [.. operations.History(project, limit).Select(entry => entry.Operation)];
    }

    public DockerStackOperationDiagnosticsDto Diagnostics(Guid operationId) =>
        new(operations.Diagnostics(operationId), operations.DiagnosticsTruncated(operationId));

    /// <summary>Requests cancellation. Only the worker acknowledges it and releases its resources.</summary>
    public DockerStackOperationDto Cancel(Guid operationId, string key)
    {
        ValidateKey(key);
        lock (_gate)
        {
            var entry = operations.Get(operationId) ?? throw new DockerStackException(DockerStackProblem.OperationNotFound, 404);
            DockerApplicationResourcePolicy.RequireUnmanagedProject(entry.Operation.ProjectName);
            if (!DockerStackOperationStore.Active(entry.Operation)) return entry.Operation;
            if (!entry.Operation.Cancellable || !_cancellations.TryGetValue(operationId, out var source))
                throw new DockerStackException(DockerStackProblem.NotCancellable);

            var requested = operations.Update(operationId, operation => operation with { Cancellable = false }, "cancel-requested", cleanupPending: true);
            source.Cancel();
            return requested;
        }
    }

    private async Task<DockerStackOperationDto> StartOperationAsync(Func<Task<bool>>? canQueue, DockerStackOperationKind kind, string project, DockerStackDeployRequest? draft,
        string actor, string key, string requestReference, CancellationToken ct, ManagedDeployment? managed = null, string? actionRevision = null)
    {
        ValidateKey(key);
        ct.ThrowIfCancellationRequested();
        if (operations.FindIdempotent(kind, actor, key, requestReference) is { } previous) return previous.Operation;
        using var work = await _workOwner.AdmitAsync(ct);
        // Managed deployments already belong to an admitted application operation.
        // Never capture the originating HTTP context in the durable worker.
        if (managed == null && (canQueue == null || !await canQueue()))
            throw new UnauthorizedAccessException();
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (!_ready || lifetime.ApplicationStopping.IsCancellationRequested)
                throw new DockerStackException(DockerStackProblem.StoreUnavailable, 503);
            work.Token.ThrowIfCancellationRequested();
            var replay = operations.FindIdempotent(kind, actor, key, requestReference);
            if (replay is not null) return replay.Operation;
            // The ceiling is decided before the record is written, so a rejected request never leaves a
            // queued operation behind that nothing will ever run.
            if (_running.Count >= Math.Max(1, options.Value.MaximumConcurrentOperations))
                throw new DockerStackException(DockerStackProblem.OperationConflict);

            var admission = LocalEngineWrites.TryChange() ?? throw new DockerStackException(DockerStackProblem.OperationConflict);
            var transferred = false;
            try
            {
                StackOperationEntry entry;
                bool created;
                try { entry = operations.Create(project, kind, actor, key, requestReference, out created); }
                catch (Exception error) when (error is not DockerStackException rejected || rejected.ProblemCode == DockerStackProblem.StoreUnavailable)
                { work.Fail(error); throw; }
                if (created)
                {
                    var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping, work.Token);
                    _cancellations[entry.Operation.OperationId] = cancellation;
                    _running[entry.Operation.OperationId] = work.Completion;
                    work.Run(stopping => RunAsync(entry.Operation, kind, project, draft, managed, actionRevision, cancellation, stopping, admission));
                    transferred = true;
                }
                return entry.Operation;
            }
            finally
            {
                if (!transferred) admission.Dispose();
            }
        }
    }

    private async Task RunAsync(DockerStackOperationDto operation, DockerStackOperationKind kind, string project,
        DockerStackDeployRequest? draft, ManagedDeployment? managed, string? actionRevision, CancellationTokenSource cancellation, CancellationToken workStopping,
        IDisposable admission)
    {
        var id = operation.OperationId;
        try
        {
            Outcome? outcome;
            // Keep the slot through asynchronous CLI and scope cleanup.
            // Retrying a read-only observation must not starve new builds.
            using (admission)
            await using (var scope = scopes.CreateAsyncScope())
            {
                var compose = scope.ServiceProvider.GetRequiredService<IDockerComposeService>();
                outcome = await ExecuteAsync(compose, id, kind, project, draft, managed, actionRevision, cancellation, workStopping);
            }
            if (cancellation.IsCancellationRequested)
                operations.Update(id, current => current.Stage == DockerStackOperationStage.Applying
                    ? current with { Stage = DockerStackOperationStage.Observing }
                    : current, "cleanup-drained", cleanupPending: false, executionPending: false);
            else if (outcome is { AwaitingObservation: true })
                operations.Update(id, current => current, "execution-drained", executionPending: false);
            if (outcome is { AwaitingObservation: true })
            {
                using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(workStopping, lifetime.ApplicationStopping);
                IReadOnlyList<DockerStackServiceDto>? observed;
                do
                {
                    await Task.Delay(ObservationRetryDelay, shutdown.Token);
                    observed = await TryObserveProjectAsync(id, project, shutdown.Token);
                } while (observed is null);
                shutdown.Token.ThrowIfCancellationRequested();
                outcome = outcome with { Observed = observed, Recovery = RecoveryCode(kind, observed) };
            }
            if (outcome is not null)
                Complete(id, outcome.State, outcome.Problem, outcome.Recovery, outcome.Messages, outcome.Observed);
        }
        catch (DockerComposeCleanupException)
        {
            RecordUnverifiedCleanup(id);
            throw;
        }
        catch (OperationCanceledException) when (workStopping.IsCancellationRequested || lifetime.ApplicationStopping.IsCancellationRequested)
        {
            // The durable active receipt remains available to startup reconciliation.
        }
        finally
        {
            lock (_gate) { _cancellations.TryRemove(id, out _); cancellation.Dispose(); }
            _running.TryRemove(id, out _);
        }
    }

    private void RecordUnverifiedCleanup(Guid operationId) =>
        operations.Update(operationId, current => current with { Cancellable = false }, "cleanup-unverified",
            ["Compose process or output cleanup could not be verified"], cleanupPending: true);

    private sealed record Outcome(DockerStackOperationState State, string? Problem, string? Recovery,
        IReadOnlyList<string> Messages, IReadOnlyList<DockerStackServiceDto>? Observed = null, bool AwaitingObservation = false);

    private async Task<Outcome?> ExecuteAsync(IDockerComposeService compose, Guid id, DockerStackOperationKind kind, string project,
        DockerStackDeployRequest? draft, ManagedDeployment? managed, string? actionRevision, CancellationTokenSource cancellation, CancellationToken workStopping)
    {
        var messages = new List<string>();
        var mutationMayHaveStarted = false;
        try
        {
            cancellation.Token.ThrowIfCancellationRequested();
            try
            {
                operations.Update(id, current => current with
                {
                    State = DockerStackOperationState.Running,
                    Stage = DockerStackOperationStage.Preflight,
                    StartedAt = DateTimeOffset.UtcNow,
                }, "started", executionPending: true);
            }
            catch (Exception error) { throw new ResidentWorkCompletionException(error); }

            IReadOnlyList<string> desired = [];
            if (managed is not null)
                desired = [.. managed.Plan.Services.Select(service => service.Id)];
            else if (kind == DockerStackOperationKind.Deploy)
            {
                operations.Update(id, current => current with { Stage = DockerStackOperationStage.Parsing }, "stage");
                var preview = await compose.PreviewAsync(draft!.Definition, cancellation.Token);
                if (preview.DefinitionVersion != draft.DefinitionVersion)
                    throw new DockerStackException(DockerStackProblem.DefinitionChanged);
                desired = [.. preview.Services.Select(service => service.Service)];
                messages.Add($"parsed {preview.Services.Count} service(s) from the definition");
            }

            operations.Update(id, current => current with { Stage = DockerStackOperationStage.Applying }, "stage");
            cancellation.Token.ThrowIfCancellationRequested();
            if (managed?.Reinstall is { } retained)
                await retained.CheckAsync(detached: true, cancellation.Token);
            mutationMayHaveStarted = true;
            var result = managed?.Retention is { } retention
                ? await retention.DetachAsync(cancellation.Token)
                : managed is not null
                ? await compose.DeployManagedAsync(managed.Plan, managed.Environment!, cancellation.Token)
                : kind == DockerStackOperationKind.Deploy
                ? await compose.DeployAsync(draft!, cancellation.Token)
                : await compose.ApplyActionAsync(project, kind, actionRevision!, cancellation.Token);
            messages.AddRange(result.Messages);

            cancellation.Token.ThrowIfCancellationRequested();
            operations.Update(id, current => current with { Stage = DockerStackOperationStage.Observing }, "stage");
            var observed = await TryObserveAsync(compose, project, cancellation.Token);
            if (observed is null)
                return AwaitObservation(id, messages);
            Observe(id, observed);

            using var policy = _outcomeExecution.Acquire<IDockerStackOutcomePolicy>(DockerComposeExecution.StackOutcomeEntryType);
            var (state, problem, recovery) = policy.Executor.Classify(kind, result, desired, observed);
            if (state == DockerStackOperationState.PartialFailed) messages.Add("some services are not in their desired state; the project was left as observed");
            return new Outcome(state, problem, recovery, messages);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // A process that is stopping has not failed: it leaves the operation active so the next
            // startup reconciles it against the Engine instead of reporting a phantom outcome.
            var stopping = lifetime.ApplicationStopping.IsCancellationRequested || workStopping.IsCancellationRequested;
            if (stopping) return null;
            using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(workStopping, lifetime.ApplicationStopping);
            var observed = mutationMayHaveStarted
                ? await TryObserveAsync(compose, project, shutdown.Token)
                : await SafeObserveAsync(compose, project);
            if (observed is null) return AwaitObservation(id, messages);
            return new Outcome(DockerStackOperationState.Cancelled, DockerStackProblem.Cancelled, null, messages, observed);
        }
        catch (DockerStackException failure)
        {
            var observed = await SafeObserveAsync(compose, project);
            if (kind == DockerStackOperationKind.Discard && failure.ProblemCode == DockerStackProblem.PartialFailure)
                return new Outcome(DockerStackOperationState.PartialFailed, failure.ProblemCode, null, messages, observed);
            // A live project seen during a preflight refusal is not evidence of a partial write.
            var state = mutationMayHaveStarted && failure.ProblemCode != DockerStackProblem.DefinitionChanged && observed.Count > 0
                ? DockerStackOperationState.PartialFailed : DockerStackOperationState.Failed;
            return new Outcome(state, failure.ProblemCode, state == DockerStackOperationState.PartialFailed ? DockerStackProblem.PartialFailure : null, messages, observed);
        }
        catch (Exception exception) when (exception is not (ResidentWorkCompletionException or DockerComposeCleanupException))
        {
            logger.LogWarning("Stack operation {OperationId} for project {Project} failed before an outcome could be classified. {ExceptionType}",
                id, project, exception.GetType().Name);
            var observed = await SafeObserveAsync(compose, project);
            var state = mutationMayHaveStarted && observed.Count > 0 ? DockerStackOperationState.PartialFailed : DockerStackOperationState.Failed;
            return new Outcome(state, DockerStackProblem.ComposeFailed, state == DockerStackOperationState.PartialFailed ? DockerStackProblem.PartialFailure : null, messages, observed);
        }
    }

    private Outcome AwaitObservation(Guid id, List<string> messages)
    {
        messages.Add("Engine observation was unavailable after dispatch; recovery only observes the project");
        lock (_gate) operations.Update(id, current => current with
        {
            Stage = DockerStackOperationStage.Observing,
            Cancellable = false,
        }, "observation-unavailable", messages);
        return new Outcome(DockerStackOperationState.Interrupted, DockerStackProblem.Interrupted, null, messages, AwaitingObservation: true);
    }

    private static async Task<IReadOnlyList<DockerStackServiceDto>> SafeObserveAsync(IDockerComposeService compose, string project)
    {
        try { return await compose.ListServicesAsync(project, CancellationToken.None); }
        catch (Exception error) when (error is not DockerComposeCleanupException) { return []; }
    }

    private void Observe(Guid id, IReadOnlyList<DockerStackServiceDto> observed) =>
        operations.Update(id, current => current with { Services = observed }, "observed");

    private void Complete(Guid id, DockerStackOperationState state, string? problem, string? recovery,
        IReadOnlyList<string> messages, IReadOnlyList<DockerStackServiceDto>? observed = null)
    {
        try
        {
            var stage = state switch
            {
                DockerStackOperationState.Succeeded => DockerStackOperationStage.Completed,
                DockerStackOperationState.Cancelled => DockerStackOperationStage.Cancelled,
                DockerStackOperationState.Interrupted => DockerStackOperationStage.Interrupted,
                _ => DockerStackOperationStage.Failed,
            };
            var terminal = operations.Update(id, operation => operation with
            {
                State = state,
                Stage = stage,
                ProblemCode = problem,
                RecoveryProblemCode = recovery,
                CompletedAt = DateTimeOffset.UtcNow,
                Cancellable = false,
                Services = observed ?? operation.Services,
            }, "completed", messages);
            operations.Alerts.Publish(terminal, eventPublisher, logger);
        }
        catch (Exception exception) { throw new ResidentWorkCompletionException(exception); }
    }

    private static void Preflight(DockerStackDefinitionDto definition)
    {
        if (!DockerStackValidation.IsValidProjectName(definition.Name))
            throw new DockerStackException(DockerStackProblem.InvalidName, 400);
        if (string.IsNullOrWhiteSpace(definition.ComposeYaml))
            throw new DockerStackException(DockerStackProblem.InvalidCompose, 400);
        if (!DockerComposeSubsetValidation.IsSupported(definition.ComposeYaml, out var problem))
            throw new DockerStackException(problem, 400);
    }

    private static void ValidateKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128 || key.Any(character => character < 33 || character > 126))
            throw new DockerStackException(DockerStackProblem.IdempotencyRequired, 400);
    }

    /// <summary>
    /// Startup never replays active operations. Unconfirmed command and observation scopes stay protected.
    /// Operations whose prior scope drained can be reconciled against the Engine.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!operations.Supported) return;
        using var recoveryWork = await _workOwner.AdmitAsync(cancellationToken);
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, recoveryWork.Token);
        List<StackOperationEntry> awaitingEngine;
        bool awaitingCleanup;
        try
        {
            var active = operations.Read().Where(entry => DockerStackOperationStore.Active(entry.Operation)).ToArray();
            awaitingCleanup = active.Any(RequiresCleanupEvidence);
            awaitingEngine = await ReconcileAsync(active.Where(entry => !RequiresCleanupEvidence(entry)), startup.Token);
        }
        catch (OperationCanceledException) when (startup.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            recoveryWork.Fail(error);
            logger.LogError(error, "Compose startup recovery did not complete; its work remains quarantined.");
            return;
        }
        lock (_gate)
        {
            if (_stopping) return;
            startup.Token.ThrowIfCancellationRequested();
            if (awaitingEngine.Count != 0 || awaitingCleanup) recoveryWork.Run(ct => RetryRecoveryAsync(awaitingEngine, awaitingCleanup, ct));
            _ready = true;
        }
    }

    private static bool RequiresCleanupEvidence(StackOperationEntry entry) =>
        entry.Operation.State == DockerStackOperationState.Running
        && (entry.ExecutionPending is not false || entry.CleanupPending || entry.Operation.Stage == DockerStackOperationStage.Applying);

    private async Task RetryRecoveryAsync(List<StackOperationEntry> awaitingEngine, bool awaitingCleanup, CancellationToken ct)
    {
        try
        {
            while (awaitingEngine.Count != 0)
            {
                await Task.Delay(ObservationRetryDelay, ct);
                awaitingEngine = await ReconcileAsync(awaitingEngine, ct);
            }
            if (awaitingCleanup) await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error)
        {
            logger.LogError(error, "Compose recovery could not continue; its work remains quarantined.");
            throw;
        }
    }

    private async Task<List<StackOperationEntry>> ReconcileAsync(IEnumerable<StackOperationEntry> entries, CancellationToken ct)
    {
        List<StackOperationEntry> awaitingEngine = [];
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            var operation = entry.Operation;
            IReadOnlyList<DockerStackServiceDto> observed = [];
            if (operation.State == DockerStackOperationState.Running)
            {
                IReadOnlyList<DockerStackServiceDto>? snapshot;
                try { snapshot = await TryObserveProjectAsync(operation.OperationId, operation.ProjectName, ct); }
                catch (DockerComposeCleanupException)
                {
                    RecordUnverifiedCleanup(operation.OperationId);
                    throw;
                }
                if (snapshot is null)
                {
                    awaitingEngine.Add(entry);
                    continue;
                }
                observed = snapshot;
            }
            ct.ThrowIfCancellationRequested();
            var message = operation.State == DockerStackOperationState.Running
                ? "the server restarted while this operation was active; the project was observed, not replayed"
                : "the server restarted before this operation started; it was not replayed";
            Complete(operation.OperationId, DockerStackOperationState.Interrupted, DockerStackProblem.Interrupted,
                RecoveryCode(operation.Kind, observed), [message], observed);
        }
        return awaitingEngine;
    }

    private async Task<IReadOnlyList<DockerStackServiceDto>?> TryObserveProjectAsync(Guid id, string project, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        operations.Update(id, current => current, "observation-started", executionPending: true);
        IReadOnlyList<DockerStackServiceDto>? observed = null;
        await using (var scope = scopes.CreateAsyncScope())
        {
            try { observed = await TryObserveAsync(scope.ServiceProvider.GetRequiredService<IDockerComposeService>(), project, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
        operations.Update(id, current => current, "observation-drained", executionPending: false);
        ct.ThrowIfCancellationRequested();
        return observed;
    }

    private static async Task<IReadOnlyList<DockerStackServiceDto>?> TryObserveAsync(IDockerComposeService compose, string project, CancellationToken ct)
    {
        try { return await compose.ListServicesAsync(project, ct); }
        catch (DockerStackException error) when (error.ProblemCode == DockerStackProblem.EngineUnavailable) { return null; }
    }

    private string? RecoveryCode(DockerStackOperationKind kind, IReadOnlyList<DockerStackServiceDto> observed)
    {
        using var policy = _outcomeExecution.Acquire<IDockerStackOutcomePolicy>(DockerComposeExecution.StackOutcomeEntryType);
        return policy.Executor.RecoveryCode(kind, observed);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _stopping = true;
            _ready = false;
        }
        await _workOwner.StopAsync(cancellationToken);
    }
    public void Dispose() => _workOwner.Dispose();
}

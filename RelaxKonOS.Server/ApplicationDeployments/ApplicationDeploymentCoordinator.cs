using RelaxKonOS.Server.Storage;
using System.Collections.Concurrent;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.ApplicationDeployments;

/// <summary>
/// Owns the lifecycle of every deployment operation. It is the only caller of
/// <see cref="ApplicationDeploymentService"/>, it is what makes an operation durable across a process
/// restart, and it is the single authority for idempotency and for serializing changes to one
/// application while other applications keep working.
/// </summary>
internal sealed class ApplicationDeploymentCoordinator(
    ApplicationDeploymentOperationStore operations,
    ApplicationDeploymentCatalogStore catalog,
    ApplicationDeploymentService service,
    ApplicationDeploymentOptions options,
    ApplicationDeploymentLiveLogs logs,
    IHostApplicationLifetime lifetime,
    IOperationalEventPublisher eventPublisher,
    ILogger<ApplicationDeploymentCoordinator> logger,
    ApplicationManagedComposeDispatch managedCompose) : IHostedService
{
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _cancellations = new();
    private readonly ConcurrentDictionary<Guid, Task> _running = new();
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource> _pendingInstallReceipts = new();
    private bool _ready;
    private readonly CancellationTokenSource _stopRecovery = new();
    private Task _recovery = Task.CompletedTask;

    internal static IDisposable RequireEngine() => LocalEngineWrites.TryChange()
        ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);

    /// <summary>
    /// Queues one operation, or returns the operation already bound to this idempotency key. The same
    /// key with a different request conflicts instead of silently reusing an unrelated result.
    /// </summary>
    public DeploymentOperationDto Start(DeploymentRequest request, string actor, string key, bool awaitInstallReceipt = false)
    {
        ValidateKey(key);

        var fingerprint = ApplicationDeploymentService.Fingerprint(request);

        lock (_gate)
        {
            if (!_ready || lifetime.ApplicationStopping.IsCancellationRequested)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.StoreUnavailable, 503);
            // A committed ordinary deletion no longer has a definition. Its original operation
            // remains addressable only by the same actor, key, target and request.
            if (request.Kind == DeploymentOperationKind.Delete
                && operations.FindIdempotent(request.ApplicationId, request.Kind, actor, key, fingerprint) is { } deletion)
                return deletion.Operation;
            return catalog.WithApplication(request.ApplicationId, application =>
            {
                var replay = operations.FindIdempotent(application.Id, request.Kind, actor, key, fingerprint);
                if (replay is not null) return replay.Operation;
                if (operations.HasUnresolvedOutcome(application.Id))
                    throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
                if (request.ExpectedUpdatedAt is { } expected && (expected == default || application.UpdatedAt != expected))
                    throw new ApplicationDeploymentException(expected == default ? ApplicationDeploymentProblemCodes.InvalidRequest : ApplicationDeploymentProblemCodes.DefinitionConflict, expected == default ? 400 : 409);
                service.RequireStagedArchive(request);
                ApplicationDeploymentService.ValidateCatalogLifecycle(application, request);
                if (request.CatalogUpdate is { } update)
                    ApplicationCatalogUpdates.Validate(application, application.CurrentRevisionId is { } revisionId ? catalog.FindRevision(revisionId) : null, update);
                // The concurrency ceiling is decided before the record is written, so a rejected request
                // never leaves a queued operation behind that nothing will ever run.
                if (_running.Count >= Math.Max(1, options.MaximumConcurrentOperations))
                    throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);

                var admission = RequireEngine();
                var transferred = false;
                try
                {
                    var entry = operations.Create(application.Id, application.Name, request.Kind, actor, key, fingerprint,
                        ApplicationDeploymentService.Resources(application.Id), out var created);
                    if (created)
                    {
                        var retainedLifecycle = request.Kind == DeploymentOperationKind.Reinstall
                            || request.Kind == DeploymentOperationKind.Delete && application.CatalogTemplateId is not null;
                        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
                        TaskCompletionSource? receipt = null;
                        if (request.ManagedComposeInstall || awaitInstallReceipt)
                        {
                            receipt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            _pendingInstallReceipts[entry.Operation.OperationId] = receipt;
                        }
                        _cancellations[entry.Operation.OperationId] = cancellation;
                        _running[entry.Operation.OperationId] = Task.Run(async () =>
                        {
                            using (admission)
                                await RunAsync(entry.Operation, request, actor, cancellation, retainedLifecycle, receipt?.Task);
                        }, CancellationToken.None);
                        transferred = true;
                    }
                    return entry.Operation;
                }
                finally
                {
                    if (!transferred) admission.Dispose();
                }
            });
        }
    }

    internal DeploymentOperationDto FindCatalogInstall(DeploymentRequest request, string actor, string key) =>
        operations.FindIdempotent(request.ApplicationId, DeploymentOperationKind.Deploy, actor, key,
            ApplicationDeploymentService.Fingerprint(request))?.Operation
        ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);

    internal void ReleaseCatalogInstall(Guid operationId) =>
        _pendingInstallReceipts.GetValueOrDefault(operationId)?.TrySetResult();

    internal void AbortCatalogInstall(Guid operationId)
    {
        lock (_gate)
            if (_pendingInstallReceipts.ContainsKey(operationId) && _cancellations.TryGetValue(operationId, out var cancellation))
                cancellation.Cancel();
    }

    public DeploymentOperationDto? Get(Guid operationId) => operations.Get(operationId)?.Operation;

    public DeploymentOperationDto? GetActive(Guid applicationId) => operations.GetActive(applicationId)?.Operation;

    /// <summary>Requests cancellation. Only the worker acknowledges it and releases its resources.</summary>
    public DeploymentOperationDto Cancel(Guid operationId, string key)
    {
        ValidateKey(key);
        lock (_gate)
        {
            var entry = operations.Get(operationId)
                ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.OperationNotFound, 404);
            if (!ApplicationDeploymentOperationStore.Active(entry.Operation)) return entry.Operation;
            if (!entry.Operation.Cancellable || !_cancellations.TryGetValue(operationId, out var source))
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.NotCancellable);

            var requested = operations.Update(operationId, operation => operation with { Cancellable = false }, "cancel-requested");
            source.Cancel();
            return requested;
        }
    }

    private async Task RunAsync(DeploymentOperationDto operation, DeploymentRequest request, string actor,
        CancellationTokenSource cancellation, bool retainedLifecycle, Task? installReceipt)
    {
        var id = operation.OperationId;
        try
        {
            if (installReceipt is not null) await installReceipt.WaitAsync(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            operations.Update(id, current => current with
            {
                State = DeploymentOperationState.Running,
                Stage = DeploymentStage.Preflight,
                StartedAt = DateTimeOffset.UtcNow,
            }, "started");

            await service.StartAsync(id, request, actor, new Reporter(operations, logs, _gate, id, cancellation.Token), cancellation.Token);
            Complete(id, DeploymentOperationState.Succeeded, null, null);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (CompleteUnresolvedCompose(id)) return;
            // A process that is stopping has not failed: it leaves the operation interrupted so the
            // next startup reconciles it instead of reporting a phantom failure.
            var stopping = lifetime.ApplicationStopping.IsCancellationRequested;
            var stage = retainedLifecycle && stopping ? operations.Get(id)?.Operation.Stage : null;
            var unresolved = stage is DeploymentStage.Creating or DeploymentStage.HealthChecking or DeploymentStage.Activating
                or DeploymentStage.Deactivating or DeploymentStage.CleaningUp or DeploymentStage.Completed;
            Complete(id, stopping ? DeploymentOperationState.Interrupted : DeploymentOperationState.Cancelled,
                unresolved ? ApplicationDeploymentProblemCodes.Interrupted : null,
                unresolved ? ApplicationDeploymentService.RetainedOutcomeUnknown
                    : stopping ? ApplicationDeploymentProblemCodes.Interrupted : ApplicationDeploymentProblemCodes.Cancelled);
        }
        catch (UnverifiedCreationException)
        {
            Complete(id, DeploymentOperationState.Interrupted, ApplicationDeploymentProblemCodes.Interrupted,
                retainedLifecycle ? ApplicationDeploymentService.RetainedOutcomeUnknown : ApplicationDeploymentProblemCodes.CandidateUnverified);
        }
        catch (DeploymentFailure failure)
        {
            if (CompleteUnresolvedCompose(id)) return;
            Complete(id, DeploymentOperationState.Failed, failure.ProblemCode, failure.RecoveryProblemCode,
                failure.Diagnostics, failure.DiagnosticsTruncated);
        }
        catch (ApplicationDeploymentException exception)
        {
            if (CompleteUnresolvedCompose(id)) return;
            Complete(id, DeploymentOperationState.Failed, exception.ProblemCode, null,
                exception.Diagnostics, exception.DiagnosticsTruncated);
        }
        catch
        {
            if (CompleteUnresolvedCompose(id)) return;
            Complete(id, DeploymentOperationState.Failed, ApplicationDeploymentProblemCodes.Failed, null);
        }
        finally
        {
            lock (_gate)
            {
                _pendingInstallReceipts.TryRemove(id, out _);
                _cancellations.TryRemove(id, out _);
                cancellation.Dispose();
            }
            _running.TryRemove(id, out _);
        }
    }

    private bool CompleteUnresolvedCompose(Guid id)
    {
        try
        {
            if (operations.Get(id) is not { Compose: not null } entry) return false;
            ReconcileCompose(entry);
            return true;
        }
        catch (ApplicationDeploymentException exception) when (exception.ProblemCode == ApplicationDeploymentProblemCodes.StoreUnavailable)
        {
            return true;
        }
    }

    private DockerStackOperationDto? ObserveCompose(DeploymentEntry entry)
    {
        try { return managedCompose.ObserveOriginal(entry); }
        catch (Exception error) when (error is ApplicationDeploymentException or DockerStackException)
        {
            logger.LogWarning("Unable to verify the original Compose receipt for application operation {OperationId}.",
                entry.Operation.OperationId);
            return null;
        }
    }

    private void ReconcileCompose(DeploymentEntry entry)
    {
        ObserveCompose(entry);
        KeepComposeFenced(entry);
    }

    private void KeepComposeFenced(DeploymentEntry entry)
    {
        if (ApplicationDeploymentOperationStore.Active(entry.Operation))
            Complete(entry.Operation.OperationId, DeploymentOperationState.Interrupted, ApplicationDeploymentProblemCodes.Interrupted,
                ApplicationManagedComposeDispatch.OutcomeUnknown);
    }

    /// <param name="diagnostics">Output of the step that produced this outcome. The store sanitizes and
    /// bounds it, so the operation carries a readable explanation of a failure, not just a code.</param>
    /// <param name="diagnosticsTruncated">True when that output already lost its head upstream.</param>
    private void Complete(Guid id, DeploymentOperationState state, string? problem, string? recovery,
        IReadOnlyList<string>? diagnostics = null, bool diagnosticsTruncated = false)
    {
        try
        {
            if (state != DeploymentOperationState.Succeeded && operations.Get(id) is { Operation.Kind: DeploymentOperationKind.Delete } entry
                && service.CommittedDeletion(entry))
            {
                state = DeploymentOperationState.Succeeded;
                problem = recovery = null;
                diagnostics = null;
                diagnosticsTruncated = false;
            }
            var stage = state switch
            {
                DeploymentOperationState.Succeeded => DeploymentStage.Completed,
                DeploymentOperationState.Cancelled => DeploymentStage.Cancelled,
                DeploymentOperationState.Interrupted => DeploymentStage.Interrupted,
                _ => DeploymentStage.Failed,
            };
            logs.Append(id, problem ?? recovery ?? string.Empty, stage);
            logs.Complete(id);
            var tail = logs.Snapshot(id);
            diagnostics ??= tail.Lines.Select(x => x.Stage is { } s ? $"[{s}] {x.Message}" : x.Message).ToArray();
            diagnosticsTruncated |= tail.Truncated;
            var terminal = operations.Update(id, operation => operation with
            {
                State = state,
                Stage = state switch
                {
                    DeploymentOperationState.Succeeded => DeploymentStage.Completed,
                    DeploymentOperationState.Cancelled => DeploymentStage.Cancelled,
                    DeploymentOperationState.Interrupted => DeploymentStage.Interrupted,
                    _ => DeploymentStage.Failed,
                },
                Progress = null,
                ProblemCode = problem,
                RecoveryProblemCode = recovery,
                CompletedAt = DateTimeOffset.UtcNow,
                Cancellable = false,
            }, "completed", diagnostics, diagnosticsTruncated);
            operations.Alerts.Publish(terminal, eventPublisher, logger);
            if (terminal is { Kind: DeploymentOperationKind.Delete, State: DeploymentOperationState.Succeeded })
                catalog.AcknowledgeDeletions([terminal]);
        }
        catch (Exception exception) when (exception is ApplicationDeploymentException or InvalidOperationException)
        {
            // The store has failed closed. The durable Running record is what the next startup
            // reconciles, so the operation is not lost by failing to write its outcome now.
        }
    }

    private static void ValidateKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128 || key.Any(character => character < 33 || character > 126))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.IdempotencyRequired, 400);
    }

    /// <summary>
    /// Startup reconciliation. An operation that was queued or running when the process stopped is
    /// never replayed — a half-applied deployment must not be resumed blindly — so residue is removed,
    /// the previous instance is restored where possible, and the outcome is recorded as interrupted.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        DeploymentEntry[] entries;
        try
        {
            entries = operations.Read();
            if (entries.Any(e => e.Operation.Kind == DeploymentOperationKind.Delete))
                catalog.AcknowledgeDeletions(entries.Select(e => e.Operation));
        }
        catch (ApplicationDeploymentException) { return; }

        List<DeploymentEntry> deferred = [];
        foreach (var entry in entries.Where(x => ApplicationDeploymentOperationStore.Active(x.Operation)
            || x.Operation.RecoveryProblemCode is ApplicationManagedComposeDispatch.OutcomeUnknown
                or ApplicationDeploymentProblemCodes.CandidateUnverified))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (entry.Operation.Kind == DeploymentOperationKind.Delete && service.CommittedDeletion(entry))
                {
                    Complete(entry.Operation.OperationId, DeploymentOperationState.Succeeded, null, null);
                    continue;
                }
            }
            catch (ApplicationDeploymentException)
            {
                // No Docker actions or new terminal result while the commit evidence is unreadable.
                logger.LogWarning("Cannot verify pending deployment deletion {OperationId}.", entry.Operation.OperationId);
                continue;
            }
            if (entry.Compose is not null)
            {
                var receipt = ObserveCompose(entry);
                try
                {
                    if (receipt is not null && await service.RecoverManagedComposeAsync(entry, receipt, cancellationToken))
                    {
                        Complete(entry.Operation.OperationId, DeploymentOperationState.Succeeded, null, null);
                        continue;
                    }
                }
                catch (Exception error) when (error is ApplicationDeploymentException or DockerStackException or Docker.DockerReadException)
                {
                    logger.LogWarning("Managed Compose resources could not be verified for application operation {OperationId}.",
                        entry.Operation.OperationId);
                }
                KeepComposeFenced(entry);
                continue;
            }
            if (!await TryRecoverAsync(entry, cancellationToken))
                deferred.Add(entry);
        }
        // The original operation still fences mutations of its own application.
        // A busy engine must not delay host startup or fabricate a failed outcome.
        if (deferred.Count != 0)
            _recovery = RecoverWhenAvailableAsync(deferred);
        lock (_gate) _ready = true;
    }

    private async Task RecoverWhenAvailableAsync(List<DeploymentEntry> entries)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(_stopRecovery.Token, lifetime.ApplicationStopping);
        try
        {
            foreach (var entry in entries)
            {
                while (true)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500), stopping.Token);
                    if (await TryRecoverAsync(entry, stopping.Token)) break;
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
    }

    private async Task<bool> TryRecoverAsync(DeploymentEntry entry, CancellationToken cancellationToken)
    {
        // A queued record means the process stopped before its worker was ever launched, so no
        // side effect exists and there is nothing to recover.
        var recovery = new ApplicationDeploymentRecovery(DeploymentOperationState.Interrupted,
            ApplicationDeploymentProblemCodes.Interrupted, null);
        var rechecking = entry.Operation.RecoveryProblemCode == ApplicationDeploymentProblemCodes.CandidateUnverified;
        if (entry.Operation.State == DeploymentOperationState.Running || rechecking)
        {
            // Recovery may remove an uncommitted candidate or restore the
            // previous container. Do not issue those writes during a build.
            using var admission = LocalEngineWrites.TryChange();
            if (admission == null) return false;
            try { recovery = await service.RecoverAsync(entry, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch
            {
                recovery = rechecking || entry.CandidateContainerId is not null
                    ? ApplicationDeploymentService.UnverifiedCandidate
                    : new ApplicationDeploymentRecovery(DeploymentOperationState.Failed, ApplicationDeploymentProblemCodes.Interrupted,
                        ApplicationDeploymentProblemCodes.RecoveryUnknown);
            }
            if (rechecking && recovery == ApplicationDeploymentService.UnverifiedCandidate) return true;
        }
        if (recovery.State is not (DeploymentOperationState.Succeeded or DeploymentOperationState.Failed
            or DeploymentOperationState.Interrupted))
            recovery = new ApplicationDeploymentRecovery(DeploymentOperationState.Failed, ApplicationDeploymentProblemCodes.Interrupted,
                ApplicationDeploymentProblemCodes.RecoveryUnknown);

        Complete(entry.Operation.OperationId, recovery.State, recovery.ProblemCode, recovery.RecoveryProblemCode);
        return true;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate) _ready = false;
        _stopRecovery.Cancel();
        try { await Task.WhenAll(_running.Values.Append(_recovery)).WaitAsync(cancellationToken); }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// Persists in-stage progress. It writes nothing once cancellation has been requested, so a
    /// cancelled operation cannot be given a stage after its cancel request was recorded.
    ///
    /// The ledger and the gate arrive as constructor arguments rather than being reached through the
    /// owner, because a nested type cannot read its enclosing type's primary-constructor parameters.
    /// </summary>
    private sealed class Reporter(
        ApplicationDeploymentOperationStore operations,
        ApplicationDeploymentLiveLogs logs,
        object gate,
        Guid id,
        CancellationToken workerToken) : IApplicationDeploymentProgress
    {
        public Task ReportAsync(ApplicationDeploymentProgress progress, CancellationToken cancellationToken = default)
        {
            lock (gate)
            {
                workerToken.ThrowIfCancellationRequested();
                cancellationToken.ThrowIfCancellationRequested();
                operations.Update(id, progress.ApplyTo, "stage", candidateContainerId: progress.CandidateContainerId);
                logs.Append(id, string.Empty, progress.Stage);
            }
            return Task.CompletedTask;
        }
    }
}

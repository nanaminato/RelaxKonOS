using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Proxy.Mihomo;
using RelaxKonOS.Server.Git;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.ApplicationDeployments;

/// <summary>A typed deployment request. It is what a fingerprint is computed over and what the
/// worker executes — never the raw client JSON.</summary>
internal sealed record DeploymentRequest(
    Guid ApplicationId,
    DeploymentOperationKind Kind,
    DeploymentSourceInputDto? Source = null,
    Guid? RevisionId = null,
    bool Force = false,
    bool DeleteVolumes = false,
    UpdateCatalogApplicationRequest? CatalogUpdate = null,
    DateTimeOffset? ExpectedUpdatedAt = null,
    bool ManagedComposeInstall = false,
    bool DeleteConfirmed = false,
    BusinessRemovalScope? DeletionScope = null,
    string? RequestOwner = null);

/// <summary>
/// Executes one deployment operation against the local Docker Engine. It owns the stage sequence,
/// records every external side effect around the ledger, and performs a best-effort rollback whose
/// outcome is reported separately from the original failure.
/// </summary>
internal sealed class ApplicationDeploymentService(
    ApplicationDeploymentCatalogStore catalog,
    ApplicationDeploymentSecretStore secrets,
    ApplicationDeploymentStagingStore staging,
    ApplicationDeploymentRuntime runtime,
    IApplicationDeploymentProxyIntegration proxy,
    ApplicationDeploymentOptions options,
    IHostEnvironment environment,
    ApplicationDeploymentLiveLogs liveLogs,
    IDeploymentImageBuildSource imageBuilds,
    ILogger<ApplicationDeploymentService> logger,
    ApplicationArchiveExecution archiveExecution,
    ApplicationManagedComposeInstall? managedCompose = null)
{
    /// <summary>Read-only secret delivery path inside the workload container.</summary>
    public const string SecretsMountPath = "/run/relaxkonos/secrets";
    internal const string RetainedOutcomeUnknown = "application-deployment.retained_outcome_unknown";
    internal Func<ApplicationDeploymentRuntime, CancellationToken, Task<LocalDockerInventoryReader>> OpenDeploymentInventory { get; init; } =
        (deletion, ct) => deletion.OpenRetainedVolumeEngineAsync(ct);
    private readonly object _buildContextsGate = new();
    private readonly HashSet<string> _activeBuildContexts = new(StringComparer.Ordinal);

    internal void RequireStagedArchive(DeploymentRequest request)
    {
        if (request.Source?.ArchiveReferenceId is { } reference)
            staging.RequireOwner(reference.Trim(), request.RequestOwner
                ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.FileReferenceUnavailable, 409));
    }

    /// <summary>
    /// A canonical fingerprint of the typed request. Two requests sharing an idempotency key must
    /// produce the same fingerprint; any difference must conflict instead of reusing silently.
    /// </summary>
    public static string Fingerprint(DeploymentRequest request)
    {
        var parts = new List<string>
        {
            request.ApplicationId.ToString("D"),
            request.Kind.ToString(),
            request.RevisionId?.ToString("D") ?? "-",
            request.Force ? "force" : "-",
            request.DeleteVolumes ? "purge" : "-",
        };
        if (request.Source is { } source) parts.Add(Canonical(source));
        if (request.RequestOwner != null) parts.Add(request.RequestOwner);
        parts.Add(request.ExpectedUpdatedAt?.ToString("O") ?? "-");
        if (request.CatalogUpdate is { } update) parts.Add(System.Text.Json.JsonSerializer.Serialize(update));
        if (request.Kind == DeploymentOperationKind.Delete)
        {
            parts.Add(request.DeleteConfirmed ? "confirmed" : "unconfirmed");
            if (request.DeletionScope is { } scope)
                parts.Add($"{scope.UserId:N}/{scope.WorkspaceId:N}");
        }
        if (request.ManagedComposeInstall) parts.Add("managed-compose-install");
        return ApplicationDeploymentValidation.Reference(string.Join('\u001e', parts));
    }

    /// <summary>Cancellation is offered only before the activation or recovery critical section.</summary>
    public bool Cancel(DeploymentOperationDto operation) => operation.Cancellable;

    internal static void ValidateCatalogLifecycle(ApplicationRecord application, DeploymentRequest request)
    {
        if (request.Kind is (DeploymentOperationKind.Start or DeploymentOperationKind.Stop or DeploymentOperationKind.Restart
                or DeploymentOperationKind.Rollback or DeploymentOperationKind.Reinstall)
            && request.ExpectedUpdatedAt.GetValueOrDefault() == default)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
        if (request.Kind == DeploymentOperationKind.Delete)
        {
            if (request.DeletionScope is not { } scope || scope.UserId == Guid.Empty || scope.WorkspaceId == Guid.Empty ||
                scope.SessionId == Guid.Empty || scope.DeviceId == Guid.Empty)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.PermissionDenied, 403);
            if (!request.DeleteConfirmed)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ConfirmationRequired, 400);
            if (request.ExpectedUpdatedAt is not { } reviewed || reviewed == default)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
        }
        var managedLifecycle = application.ManagedCompose && request.Kind is (DeploymentOperationKind.Delete or DeploymentOperationKind.Reinstall)
            && !request.ManagedComposeInstall && request.CatalogUpdate is null && application.CurrentRevisionId is not null
            && application.ManagedComposeProof is not null;
        if (!managedLifecycle && (application.ManagedCompose != request.ManagedComposeInstall
            || application.ManagedCompose && (request.Kind != DeploymentOperationKind.Deploy || request.CatalogUpdate is not null)))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.NotSupported, 409);
        if (request.Kind == DeploymentOperationKind.Reinstall)
        {
            if (application.CatalogTemplateId is null || application.DesiredState != ApplicationDesiredState.Retained
                || application.CurrentRevisionId is null || request.RevisionId != application.CurrentRevisionId)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DefinitionConflict);
        }
        else if (application.DesiredState == ApplicationDesiredState.Retained
            || application.CatalogTemplateId is not null && (request.Kind == DeploymentOperationKind.Rollback
                || request.Kind == DeploymentOperationKind.Delete && (request.DeleteVolumes || application.SiteId is not null)))
        {
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.NotSupported, 409);
        }

        if (application.CatalogTemplateId is { } catalogId && request.Kind == DeploymentOperationKind.Deploy && request.CatalogUpdate is null)
        {
            if (application.CurrentRevisionId is not null)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.NotSupported, 409);
            var release = ApplicationCatalog.Require(catalogId, application.CatalogTemplateVersion);
            if (request.Source != new DeploymentSourceInputDto(ImageReference: release.ImageReference))
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.CatalogTemplateInvalid, 409);
        }
    }

    public async Task StartAsync(Guid operationId, DeploymentRequest request, string actor, IApplicationDeploymentProgress progress, CancellationToken cancellationToken)
    {
        var application = catalog.Find(request.ApplicationId)
            ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ApplicationNotFound, 404);
        if (request.ExpectedUpdatedAt is { } expected && application.UpdatedAt != expected)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DefinitionConflict);
        ValidateCatalogLifecycle(application, request);
        if (application.ManagedCompose)
        {
            if (managedCompose is null || !options.EnableManagedComposePreview)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.NotSupported, 409);
            if (request.Kind == DeploymentOperationKind.Delete)
                await managedCompose.RetainAsync(application, operationId, progress, cancellationToken);
            else
                await managedCompose.DeployAsync(application, operationId, actor, progress, cancellationToken);
            return;
        }
        if (request.CatalogUpdate is { } update)
        {
            var target = ApplicationCatalogUpdates.Validate(application, application.CurrentRevisionId is { } id ? catalog.FindRevision(id) : null, update);
            application = application with { CatalogTemplateId = target.Id, CatalogTemplateVersion = target.Version };
            request = request with { Source = new DeploymentSourceInputDto(ImageReference: target.ImageReference) };
        }
        switch (request.Kind)
        {
            case DeploymentOperationKind.Deploy:
                await DeployAsync(application, operationId, request, actor, progress, cancellationToken);
                return;
            case DeploymentOperationKind.Rollback:
                await RollbackAsync(application, operationId, request, progress, cancellationToken);
                return;
            case DeploymentOperationKind.Start or DeploymentOperationKind.Stop or DeploymentOperationKind.Restart:
                await ApplyLifecycleAsync(application, operationId, request, progress, cancellationToken);
                return;
            case DeploymentOperationKind.Delete:
                try { await DeleteAsync(application, operationId, progress, request, cancellationToken); }
                catch (DockerReadException)
                {
                    throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.EngineUnavailable);
                }
                return;
            case DeploymentOperationKind.Reinstall:
                await ReinstallAsync(application, operationId, progress, cancellationToken);
                return;
            default:
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.NotSupported, 400);
        }
    }

    internal Task<bool> RecoverManagedComposeAsync(DeploymentEntry entry, DockerStackOperationDto receipt, CancellationToken ct) =>
        managedCompose?.RecoverAsync(entry, receipt, ct) ?? Task.FromResult(false);

    internal static readonly ApplicationDeploymentRecovery UnverifiedCandidate =
        new(DeploymentOperationState.Interrupted, ApplicationDeploymentProblemCodes.Interrupted,
            ApplicationDeploymentProblemCodes.CandidateUnverified);

    /// <summary>
    /// Startup reconciliation. An operation that was running when the process stopped is never
    /// replayed: residue is removed, the previous instance is restored when possible, and the outcome
    /// is reported as a recovery result rather than overwriting the interrupted state.
    /// </summary>
    internal async Task<ApplicationDeploymentRecovery> RecoverAsync(DeploymentEntry entry, CancellationToken cancellationToken)
    {
        var operation = entry.Operation;
        var application = catalog.Find(operation.ApplicationId);
        if (application is null && entry.CandidateContainerId is not null) return UnverifiedCandidate;
        if (application is null)
            return new ApplicationDeploymentRecovery(DeploymentOperationState.Failed, ApplicationDeploymentProblemCodes.ApplicationNotFound, ApplicationDeploymentProblemCodes.RecoveryUnknown);

        try
        {
            if (application.CatalogTemplateId is not null && operation.Kind is DeploymentOperationKind.Delete or DeploymentOperationKind.Reinstall)
            {
                // The prior container command can still have an unknown outcome after a process exit.
                // Preserve the original receipt and data, and never issue another command from recovery.
                return new ApplicationDeploymentRecovery(DeploymentOperationState.Interrupted, ApplicationDeploymentProblemCodes.Interrupted,
                    RetainedOutcomeUnknown);
            }

            if (application.PublishedRoute is not null && entry.CandidateContainerId is { } activated
                && application.ContainerId == activated && application.CurrentRevisionId == operation.TargetRevisionId)
            {
                // The catalog may already have committed while the previous worker or route
                // backups still exist. Do not misreport the current candidate as a restored worker.
                var owned = await runtime.FindApplicationContainersAsync(application.Id, cancellationToken);
                if (owned.Count != 1 || owned[0].Id != activated
                    || await runtime.FindBoundContainerAsync(application, cancellationToken) is not { State: "running" }
                    || !await proxy.MatchesPublishedAsync(application, cancellationToken)) return UnverifiedCandidate;
                return new ApplicationDeploymentRecovery(DeploymentOperationState.Succeeded, null, null);
            }
            if (!await ReconcileCandidateAsync(entry, application, cancellationToken)) return UnverifiedCandidate;

            var canonical = await runtime.FindBoundContainerAsync(application, cancellationToken, recovering: true);
            if (canonical is null)
            {
                var previous = await runtime.FindBoundContainerAsync(application, cancellationToken, previous: true);
                if (previous is null)
                {
                    if (application.ContainerId is not null) return UnverifiedCandidate;
                    catalog.BindRuntime(application.Id, null, null, ApplicationDesiredState.Stopped);
                    return new ApplicationDeploymentRecovery(DeploymentOperationState.Interrupted,
                        ApplicationDeploymentProblemCodes.Interrupted, ApplicationDeploymentProblemCodes.OrphanedResources);
                }
                var renamed = await runtime.RenameAsync(previous.Id, ApplicationDeploymentValidation.ContainerName(application.Id), cancellationToken);
                if (!renamed.Success) return UnverifiedCandidate;
                canonical = await runtime.FindBoundContainerAsync(application, cancellationToken);
                if (canonical?.Id != previous.Id) return UnverifiedCandidate;
            }

            // The original binding is still authoritative. An unsuccessful restart must not lift
            // the write fence or produce a receipt claiming that the worker was restored.
            if (application.DesiredState == ApplicationDesiredState.Running && !canonical.State.Equals("running", StringComparison.OrdinalIgnoreCase))
            {
                var started = await runtime.StartAsync(canonical.Id, cancellationToken);
                if (!started.Success) return UnverifiedCandidate;
                var observed = await runtime.FindBoundContainerAsync(application, cancellationToken);
                if (observed?.Id != canonical.Id || !observed.State.Equals("running", StringComparison.OrdinalIgnoreCase))
                    return UnverifiedCandidate;
            }

            catalog.BindRuntime(application.Id, canonical.Names, canonical.Id, null);
            return new ApplicationDeploymentRecovery(DeploymentOperationState.Interrupted, ApplicationDeploymentProblemCodes.Interrupted, ApplicationDeploymentProblemCodes.PreviousInstanceRestored);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            logger.LogWarning(exception, "Recovery of an interrupted deployment operation did not complete. OperationId={OperationId}", operation.OperationId);
            if (entry.CandidateContainerId is not null) return UnverifiedCandidate;
            return new ApplicationDeploymentRecovery(DeploymentOperationState.Failed, ApplicationDeploymentProblemCodes.Interrupted, ApplicationDeploymentProblemCodes.RecoveryUnknown);
        }
    }

    private async Task<bool> ReconcileCandidateAsync(DeploymentEntry entry, ApplicationRecord application, CancellationToken ct)
    {
        var operation = entry.Operation;
        try
        {
            var candidate = await runtime.FindOwnedContainerAsync(application.Id,
                ApplicationDeploymentValidation.CandidateContainerName(application.Id), ct,
                operation.OperationId, operation.TargetRevisionId);
            if (candidate is null)
            {
                // A candidate renamed out of our namespace is not evidence of removal.
                return entry.CandidateContainerId is not { } original || application.ContainerId == original
                    || !await runtime.HasContainerAsync(original, ct);
            }
            if (candidate.Id != entry.CandidateContainerId || operation.TargetRevisionId is not { } revisionId
                || revisionId == application.CurrentRevisionId || catalog.FindRevision(revisionId) is not { } revision
                || revision.ApplicationId != application.Id || revision.Number != operation.TargetRevisionNumber)
                return false;
            if (!await runtime.CleanCandidateAsync(revision, operation.OperationId, candidate.Id, false, ct)) return false;
            secrets.ReleaseMaterialized(application.Id, revisionId);
            return true;
        }
        catch (Exception error) when (IsExpected(error) || error is DockerReadException)
        {
            logger.LogWarning("Candidate verification did not finish for deployment {OperationId}.", operation.OperationId);
            return false;
        }
    }

    private async Task DeployAsync(ApplicationRecord application, Guid operationId, DeploymentRequest request, string actor,
        IApplicationDeploymentProgress progress, CancellationToken cancellationToken)
    {
        await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Preflight, null, true), cancellationToken);
        var platform = await runtime.PreflightEngineAsync(cancellationToken);
        if (application.CatalogTemplateId is not null) ApplicationDeploymentRuntime.RequireCatalogPlatform(platform);
        EnsureExecutableDefinition(application);

        if (request.Source is not { } source)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
        await CheckPublishingPortAsync(runtime, application, application, cancellationToken);
        var inputReference = ApplicationDeploymentValidation.Reference(Canonical(source));
        var template = ApplicationTemplateCatalog.Require(application.SourceKind);
        var plan = template.Validate(source, application, options, inputReference);
        // A git build is an alternative image source: it replaces the build stage, it is not a
        // fallback. When the Git module is absent the request fails with its own problem instead of
        // silently building an archive nobody asked for.
        string? gitImageReference = null;
        GitBuildOperationDto? gitBuild = null;
        if (source.GitBuildId is { } buildId)
        {
            if (template is not ImageTemplate || !Guid.TryParse(actor, out var owner))
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
            var build = imageBuilds.Resolve(owner, buildId);
            if (build.Status == DeploymentImageBuildStatus.Unavailable)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.GitBuildUnavailable, 503);
            if (build.Status != DeploymentImageBuildStatus.Available || build.Operation is not { ImageReference.Length: > 0 } operation)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ImageNotFound, 409);
            gitBuild = operation;
            gitImageReference = operation.ImageReference;
            if (gitImageReference != plan.ImageReference)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ImageReferenceInvalid, 400);
        }

        await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Preparing, null, true), cancellationToken);
        var entryPoint = "image default";
        if (template is not ImageTemplate)
        {
            entryPoint = await BuildArchiveImageAsync(application, plan, operationId,
                request.RequestOwner ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.FileReferenceUnavailable, 409),
                progress, cancellationToken);
        }
        else if (gitImageReference is null)
        {
            await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Pulling, null, true), cancellationToken);
            await PullImageAsync(plan, operationId, cancellationToken);
        }

        var identity = await runtime.ResolveImageIdentityAsync(plan.ImageReference, platform, cancellationToken);
        if (identity.ImageId is null)
            throw new ApplicationDeploymentException(
                template is ImageTemplate ? ApplicationDeploymentProblemCodes.ImageNotFound : ApplicationDeploymentProblemCodes.BuildFailed, 409);
        if (request.CatalogUpdate?.ExpectedRevisionId is { } predecessorId
            && catalog.FindRevision(predecessorId)?.ImageId == identity.ImageId)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.CatalogUpdateAlreadyCurrent, 409);
        if (gitBuild is not null && !string.Equals(identity.ImageId, gitBuild.ImageId, StringComparison.Ordinal))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ImageReferenceInvalid, 409);

        var revision = catalog.AddRevision(new RevisionRecord(
            Guid.NewGuid(), application.Id, 0, application.SourceKind, template.TemplateVersion,
            inputReference, identity.Reference ?? plan.ImageReference, identity.ImageId, platform,
            plan.BaseImage, application.WorkloadKind, application.ReadinessLevel, application.HealthCheckPath,
            entryPoint, plan.Arguments, application.ContainerPort, application.HostPort, application.BindAddress,
            application.Limits, application.Volumes, application.Configuration,
            application.SiteId,
            ApplicationDeploymentValidation.Reference(actor), DateTimeOffset.UtcNow,
            application.CatalogTemplateId, application.CatalogTemplateVersion,
            gitBuild?.Id, gitBuild?.RepositoryUrl, gitBuild?.Reference, gitBuild?.CommitSha,
            gitBuild?.ContextDirectory, gitBuild?.Dockerfile), out _);

        await ActivateRevisionAsync(runtime, application, operationId, revision, progress, cancellationToken, rollback: false);
    }

    private async Task CheckPublishingPortAsync(ApplicationDeploymentRuntime execution, ApplicationRecord application, ApplicationRecord target, CancellationToken ct)
    {
        if (execution.ProbeBindAddress(target.BindAddress, target.HostPort) is not { } conflict) return;
        // A replacement can reuse the listener of its own running, verified current revision.
        if (application.CurrentRevisionId is not { } currentId || catalog.FindRevision(currentId) is not { } current
            || current.BindAddress != target.BindAddress || current.HostPort != target.HostPort
            || await execution.FindBoundContainerAsync(application, ct) is not { State: "running" })
            throw conflict;
    }

    private async Task RollbackAsync(ApplicationRecord application, Guid operationId, DeploymentRequest request,
        IApplicationDeploymentProgress progress, CancellationToken cancellationToken)
    {
        await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Preflight, null, true), cancellationToken);
        await runtime.PreflightEngineAsync(cancellationToken);
        if (request.RevisionId is not { } revisionId)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.RevisionNotFound, 404);
        var revision = catalog.ReadRevisions(application.Id).FirstOrDefault(x => x.Id == revisionId)
            ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.RevisionNotFound, 404);
        if (revision.Id == application.CurrentRevisionId)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.AlreadyActive, 409);
        var definition = EffectiveDefinition(application, revision);
        EnsureExecutableDefinition(definition);

        // The old image, its start definition, and its secret versions must all still exist.
        if (revision.ImageId is { Length: > 0 } imageId && !await runtime.ImageExistsAsync(imageId, cancellationToken))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ImageNotFound, 409);
        foreach (var entry in revision.Configuration.Where(entry => entry.IsSecret))
            if (!secrets.Has(application.Id, entry.Name, entry.SecretVersion))
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.SecretVersionMissing, 409);
        await CheckPublishingPortAsync(runtime, application, definition, cancellationToken);

        await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Preparing, null, true), cancellationToken);
        await ActivateRevisionAsync(runtime, application, operationId, revision, progress, cancellationToken, rollback: true);
    }

    /// <summary>
    /// The shared stop-and-replace flow and the only place that touches the running instance. Every
    /// side effect is recorded around the ledger, and every failure path attempts a restore.
    /// </summary>
    private async Task ActivateRevisionAsync(ApplicationDeploymentRuntime execution, ApplicationRecord application, Guid operationId, RevisionRecord revision,
        IApplicationDeploymentProgress progress, CancellationToken cancellationToken, bool rollback, bool retained = false)
    {
        var definition = EffectiveDefinition(application, revision);
        var routes = await proxy.PrepareAsync(application, definition, cancellationToken);
        var previous = await execution.FindBoundContainerAsync(application, cancellationToken);
        if (rollback && previous is null)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftContainerMissing);
        var previousWasRunning = previous is not null && previous.State.Equals("running", StringComparison.OrdinalIgnoreCase);
        string? candidateId = null;
        var previousRenamed = false;
        var candidateRenamed = false;
        var committed = false;

        if (retained)
        {
            if (previous is not null || (await execution.FindApplicationContainersAsync(application.Id, cancellationToken)).Count != 0)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
            await execution.RequireRetainedVolumesAsync(application.Id, revision.Volumes, cancellationToken);
        }

        await progress.ReportAsync(ApplicationDeploymentProgress.Creating(revision, cancellable: true), cancellationToken);
        if (retained)
            await CheckDeploymentEngineAsync(execution, application.RetainedEngine, application.Id, cancellationToken);
        else
            foreach (var volume in revision.Volumes)
                await execution.EnsureVolumeAsync(definition, revision, operationId, volume.Name, cancellationToken);

        // Failed preparation owns no existing inputs and has not touched the previous worker.
        // Compensation must never unlink a conflicting directory or restart an untouched worker.
        var secretsDirectory = revision.Configuration.Any(entry => entry.IsSecret)
            ? secrets.Materialize(application.Id, revision.Id, revision.Configuration)
            : null;
        try
        {
            if (previousWasRunning) await StopOrThrowAsync(previous!.Id, cancellationToken);

            var created = await execution.CreateContainerAsync(definition, revision,
                ApplicationDeploymentValidation.CandidateContainerName(application.Id),
                BuildEnvironment(definition, revision), operationId, ApplicationDeploymentValidation.RoleCandidate,
                secretsDirectory, cancellationToken);
            if (created.OutcomeUnknown) throw new UnverifiedCreationException();
            if (!created.Success || created.ContainerId is null)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ContainerCreateFailed, 409);

            // The name can be reused between create and the very first inspection. Record the
            // CLI receipt first. Never compensate using an ID obtained from a replacement.
            try
            {
                await progress.ReportAsync(ApplicationDeploymentProgress.Creating(revision, cancellable: true)
                    with { CandidateContainerId = created.ContainerId }, cancellationToken);
                var inspected = await execution.FindOwnedContainerAsync(application.Id,
                    ApplicationDeploymentValidation.CandidateContainerName(application.Id), cancellationToken, operationId, revision.Id);
                if (inspected?.Id != created.ContainerId) throw new UnverifiedCreationException();
                candidateId = created.ContainerId;
            }
            catch (Exception error) when (IsExpected(error) || error is DockerReadException or OperationCanceledException)
            {
                throw new UnverifiedCreationException(error);
            }
            // Preserve the old binding for interruption recovery until activation commits.

            var started = await execution.StartAsync(candidateId, cancellationToken);
            if (!started.Success) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ContainerStartFailed, 409);

            await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.HealthChecking, null, true), cancellationToken);
            if (!await WaitForReadyAsync(execution, definition, candidateId, operationId, cancellationToken))
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.HealthCheckTimeout, 409);

            // Activation is the critical section: cancellation is no longer offered from here on.
            await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Activating, null, false), cancellationToken);
            var canonicalName = ApplicationDeploymentValidation.ContainerName(application.Id);
            // Acquire the canonical name before submitting a route change. A restart that sees
            // an uncommitted canonical candidate preserves it until the live route is verified.
            if (previous is not null)
            {
                var renamedPrevious = await execution.RenameAsync(previous.Id,
                    ApplicationDeploymentValidation.PreviousContainerName(application.Id), cancellationToken);
                if (!renamedPrevious.Success) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ActivationFailed, 409);
                previousRenamed = true;
            }
            var renamed = await execution.RenameAsync(candidateId, canonicalName, cancellationToken);
            if (!renamed.Success) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ContainerCreateFailed, 409);
            candidateRenamed = true;

            if (retained)
            {
                var canonical = await execution.FindOwnedContainerAsync(application.Id, canonicalName,
                    cancellationToken, operationId, revision.Id);
                if (canonical?.Id != candidateId || canonical.State != "running") throw new UnverifiedCreationException();
                await CheckDeploymentEngineAsync(execution, application.RetainedEngine, null, cancellationToken);
            }
            var retired = application.CurrentRevisionId;
            void Commit(Protocol.WebServers.WebServerSiteDto? site)
            {
                catalog.Activate(application.Id, revision.Id, DateTimeOffset.UtcNow, (canonicalName, candidateId), site,
                    routes is null && !retained ? null : application);
                committed = true;
            }

            if (routes is not null) await proxy.PublishAsync(application, routes, Commit, cancellationToken);
            if (previous is not null)
            {
                var removed = await execution.RemoveStoppedAsync(previous.Id, committed ? CancellationToken.None : cancellationToken);
                if (!removed.Success) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ContainerRemoveFailed, 409);
            }
            if (routes is null) Commit(null);
            if (retired is { } retiredRevision && retiredRevision != revision.Id)
                secrets.ReleaseMaterialized(application.Id, retiredRevision);

            execution.LogOperation(rollback ? "rollback" : "deploy", operationId,
                ("Application", application.Name), ("Revision", revision.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Completed, null, false), cancellationToken);
        }
        catch (Exception error) when (committed)
        {
            // Never undo a durable activation because old-worker cleanup or progress reporting failed.
            throw new UnverifiedCreationException(error);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller requested cancellation before activation's critical section. Cleanup must
            // not inherit that cancelled token or it would leave the candidate and a stopped old
            // instance behind.
            var recovery = await RestorePreviousAsync(execution, application, previous, previousWasRunning, candidateId, previousRenamed, operationId, candidateRenamed,
                revision, CancellationToken.None);
            if (recovery != ApplicationDeploymentProblemCodes.PreviousInstanceRestored)
                throw new UnverifiedCreationException();
            throw;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            var diagnostics = exception is ApplicationDeploymentException diagnosed ? diagnosed.Diagnostics : null;
            var diagnosticsTruncated = exception is ApplicationDeploymentException bounded && bounded.DiagnosticsTruncated;
            var problem = exception switch
            {
                ApplicationDeploymentException domainFailure => domainFailure.ProblemCode,
                _ => ApplicationDeploymentProblemCodes.Failed,
            };
            var recovery = await RestorePreviousAsync(execution, application, previous, previousWasRunning, candidateId, previousRenamed, operationId, candidateRenamed,
                revision, cancellationToken);
            logger.LogWarning("Deployment activation failed. ApplicationId={ApplicationId}, ProblemCode={ProblemCode}, Recovery={Recovery}",
                application.Id, problem, recovery);
            throw new DeploymentFailure(problem, recovery, diagnostics, diagnosticsTruncated);
        }
    }

    /// <summary>
    /// Best-effort restore of the previous instance. A failed recovery is reported on its own, so the
    /// original error is never replaced and a partial success is never presented as a success.
    /// </summary>
    private async Task<string> RestorePreviousAsync(
        ApplicationDeploymentRuntime execution, ApplicationRecord application, DockerContainerDto? previous, bool previousWasRunning, string? candidateId,
        bool previousRenamed, Guid operationId, bool candidateRenamed, RevisionRecord candidateRevision, CancellationToken cancellationToken)
    {
        try
        {
            if (application.DesiredState == ApplicationDesiredState.Retained)
                await CheckDeploymentEngineAsync(execution, application.RetainedEngine, null, cancellationToken);
            if (candidateId is { Length: > 0 })
            {
                if (!await execution.CleanCandidateAsync(candidateRevision, operationId, candidateId, candidateRenamed, cancellationToken))
                    return ApplicationDeploymentProblemCodes.RecoveryFailed;
            }

            if (previous is null)
            {
                // A failed reinstall has not committed an activation. Preserve the original
                // retention witness and never overwrite a concurrent catalog change.
                if (application.DesiredState == ApplicationDesiredState.Retained)
                {
                    if (catalog.Find(application.Id) != application) return ApplicationDeploymentProblemCodes.RecoveryFailed;
                }
                else catalog.BindRuntime(application.Id, null, null, ApplicationDesiredState.Stopped);
                secrets.ReleaseMaterialized(application.Id, candidateRevision.Id);
                return ApplicationDeploymentProblemCodes.PreviousInstanceRestored;
            }

            if (previousRenamed)
            {
                var restoredName = await execution.RenameAsync(previous.Id, ApplicationDeploymentValidation.ContainerName(application.Id), cancellationToken);
                if (!restoredName.Success) return ApplicationDeploymentProblemCodes.RecoveryFailed;
            }

            if (previousWasRunning)
            {
                var started = await execution.StartAsync(previous.Id, cancellationToken);
                if (!started.Success) return ApplicationDeploymentProblemCodes.RecoveryFailed;
            }
            var restored = await execution.FindBoundContainerAsync(application, cancellationToken);
            if (restored?.Id != previous.Id || (previousWasRunning
                ? restored.State != "running" : restored.State is not ("created" or "exited")))
                return ApplicationDeploymentProblemCodes.RecoveryFailed;
            catalog.BindRuntime(application.Id, restored.Names, restored.Id, null);
            // A failed cleanup must not prevent the previous instance from restarting.
            if (candidateRevision.Id != application.CurrentRevisionId)
                secrets.ReleaseMaterialized(application.Id, candidateRevision.Id);
            return ApplicationDeploymentProblemCodes.PreviousInstanceRestored;
        }
        catch (Exception exception) when (IsExpected(exception) || exception is DockerReadException)
        {
            logger.LogWarning(exception, "Restoring the previous instance failed. ApplicationId={ApplicationId}", application.Id);
            return ApplicationDeploymentProblemCodes.RecoveryFailed;
        }
    }

    private async Task ApplyLifecycleAsync(ApplicationRecord application, Guid operationId, DeploymentRequest request,
        IApplicationDeploymentProgress progress, CancellationToken cancellationToken)
    {
        await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Preflight, null, true), cancellationToken);
        try
        {
            await ExecuteLifecycleAsync(application, operationId, request, progress, cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is DockerReadException or IOException
            or TimeoutException or UnauthorizedAccessException or System.Text.Json.JsonException or OperationCanceledException)
        {
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.EngineUnavailable);
        }
    }

    private async Task ExecuteLifecycleAsync(ApplicationRecord application, Guid operationId, DeploymentRequest request,
        IApplicationDeploymentProgress progress, CancellationToken cancellationToken)
    {
        var execution = await runtime.PinLifecycleAsync(application, request.Kind, request.Force, cancellationToken);
        await execution.PreflightEngineAsync(cancellationToken);
        var container = await execution.FindBoundContainerAsync(application, cancellationToken)
            ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftContainerMissing, 409);
        var current = application.CurrentRevisionId is { } currentRevisionId ? catalog.FindRevision(currentRevisionId) : null;
        var definition = current is null ? application : EffectiveDefinition(application, current);

        if (request.Kind == DeploymentOperationKind.Stop)
        {
            await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Deactivating, null, false), cancellationToken);
            var stopped = await execution.StopAsync(container.Id, request.Force, cancellationToken);
            if (!stopped.Success) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ContainerStopFailed, 409);
            await execution.VerifyLifecycleAsync(cancellationToken);
            catalog.BindRuntime(application.Id, container.Names, container.Id, ApplicationDesiredState.Stopped);
            await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Completed, null, false), cancellationToken);
            return;
        }

        await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Activating, null, false), cancellationToken);
        if (request.Kind == DeploymentOperationKind.Restart)
        {
            var stopped = await execution.StopAsync(container.Id, request.Force, cancellationToken);
            if (!stopped.Success) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ContainerStopFailed, 409);
        }
        var started = await execution.StartAsync(container.Id, cancellationToken);
        if (!started.Success) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ContainerStartFailed, 409);

        await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.HealthChecking, null, false), cancellationToken);
        if (!await WaitForReadyAsync(execution, definition, container.Id, operationId, cancellationToken))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.HealthCheckTimeout, 409);

        await execution.VerifyLifecycleAsync(cancellationToken);
        catalog.BindRuntime(application.Id, container.Names, container.Id, ApplicationDesiredState.Running);
        await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Completed, null, false), cancellationToken);
    }

    private async Task<string> CheckDeploymentEngineAsync(ApplicationDeploymentRuntime target, string? expected,
        Guid? detached, CancellationToken ct)
    {
        try
        {
            using var reader = await OpenDeploymentInventory(target, ct);
            var engine = detached is { } id
                ? await reader.DetachedDeploymentAsync(id, ct, null)
                : await reader.DeploymentEngineAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (expected != null && engine != expected)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
            return engine;
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is DockerReadException or IOException
            or TimeoutException or UnauthorizedAccessException or System.Text.Json.JsonException or OperationCanceledException)
        {
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.EngineUnavailable);
        }
    }

    private async Task CaptureVolumeClaimsAsync(ApplicationDeploymentRuntime deletion, ApplicationRecord app,
        RevisionRecord revision, CancellationToken ct)
    {
        if (revision.Volumes.Length == 0) return;
        try
        {
            using var reader = await OpenDeploymentInventory(deletion, ct);
            var bindings = await reader.ReadMountedVolumesAsync(app, revision, app.ContainerId, null, ct);
            ct.ThrowIfCancellationRequested();
            catalog.RememberVolumes(app, bindings, secrets);
        }
        catch (Exception error) when (error is DockerReadException or IOException or InvalidOperationException
            or UnauthorizedAccessException or TimeoutException or FormatException or System.Text.Json.JsonException)
        {
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftUnownedResource);
        }
    }

    private async Task DeleteAsync(ApplicationRecord application, Guid operationId, IApplicationDeploymentProgress progress,
        DeploymentRequest request, CancellationToken cancellationToken)
    {
        await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Preflight, null, true), cancellationToken);
        // Removing managed resources requires a reachable engine, otherwise the record would be
        // dropped while its container kept running as an untracked orphan.
        var scope = request.DeletionScope ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.PermissionDenied, 403);
        var deletion = await runtime.PinDeletionAsync(application, cancellationToken);
        await deletion.PreflightEngineAsync(cancellationToken);

        var retentionEngine = application.ContainerId != null || application.CatalogTemplateId != null && application.CurrentRevisionId != null
            ? await CheckDeploymentEngineAsync(deletion, deletion.LifecycleEngine, null, cancellationToken) : null;
        var container = await deletion.FindBoundContainerAsync(application, cancellationToken);
        // An empty replacement engine cannot establish the provenance of a retained instance.
        if (retentionEngine != null && container == null)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftContainerMissing);
        var removable = new HashSet<string>(StringComparer.Ordinal);
        if (container is not null) removable.Add(container.Names);
        // A prefix or a copied application label never authorizes deletion of a second container.
        if ((await deletion.FindApplicationContainersAsync(application.Id, cancellationToken))
            .Any(item => !removable.Contains(item.Names)))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
        var retainedRevision = application.CatalogTemplateId is not null && application.CurrentRevisionId is { } revisionId
            ? catalog.FindRevision(revisionId) ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.RevisionNotFound, 409)
            : null;
        if (retainedRevision is not null)
        {
            if (retainedRevision.ApplicationId != application.Id)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
            secrets.CheckMaterialized(application.Id, retainedRevision.Id);
            await deletion.RequireRetainedVolumesAsync(application.Id, retainedRevision.Volumes, cancellationToken, removable);
            await CaptureVolumeClaimsAsync(deletion, application, retainedRevision, cancellationToken);
        }
        else
        {
            secrets.CheckRemoval(application);
            if (!request.DeleteVolumes && container != null && application.CurrentRevisionId is { } active)
            {
                var revision = catalog.FindRevision(active)
                    ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.RevisionNotFound);
                await CaptureVolumeClaimsAsync(deletion, application, revision, cancellationToken);
            }
        }

        var volumes = new List<string>();
        if (request.DeleteVolumes)
        {
            var declared = catalog.ReadRevisions(application.Id).SelectMany(revision => revision.Volumes)
                .Concat(application.Volumes).Select(volume => volume.Name).Distinct(StringComparer.Ordinal);
            foreach (var name in declared)
                if (await deletion.CheckVolumeRemovalAsync(application.Id, name, removable, cancellationToken))
                    volumes.Add(name);
        }

        using var inventory = volumes.Count == 0 ? null : await OpenDeploymentInventory(deletion, cancellationToken);
        DeploymentVolumeBinding[] purgeBindings = [];
        if (inventory != null)
        {
            try { purgeBindings = await inventory.CapturePurgeAsync(application.Id, volumes, cancellationToken); }
            catch (DockerReadException) { throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftUnownedResource); }
        }

        if (request.DeleteVolumes) catalog.CheckPurgeClaims(application.Id, purgeBindings, secrets);
        await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Deactivating, null, false), cancellationToken);
        if (application.PublishedRoute is not null)
            await proxy.WithDetachedRouteAsync(application, RemoveResourcesAsync, cancellationToken);
        else
            await RemoveResourcesAsync(application);

        async Task RemoveResourcesAsync(ApplicationRecord checkedApplication)
        {
            if (container is not null)
            {
                if ((await deletion.FindBoundContainerAsync(application, cancellationToken))?.Id != container.Id)
                    throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
                if (retentionEngine != null)
                    await CheckDeploymentEngineAsync(deletion, retentionEngine, null, cancellationToken);
                var stopped = await deletion.StopAsync(container.Id, force: true, cancellationToken);
                if (!stopped.Success)
                    throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ContainerStopFailed, 409);
                if ((await deletion.FindBoundContainerAsync(application, cancellationToken))?.Id != container.Id)
                    throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
                if (retentionEngine != null)
                    await CheckDeploymentEngineAsync(deletion, retentionEngine, null, cancellationToken);
                var removed = await deletion.RemoveStoppedAsync(container.Id, cancellationToken);
                if (!removed.Success) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ContainerRemoveFailed, 409);
            }

            await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.CleaningUp, null, false), cancellationToken);
            if (retainedRevision is not null)
            {
                await deletion.RequireRetainedVolumesAsync(application.Id, retainedRevision.Volumes, cancellationToken);
                await CheckDeploymentEngineAsync(deletion, retentionEngine, application.Id, cancellationToken);
                secrets.ReleaseMaterialized(application.Id, retainedRevision.Id);
                catalog.MarkRetained(checkedApplication, retentionEngine!);
                await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Completed, null, false), cancellationToken);
                return;
            }

            if (retentionEngine != null)
                await CheckDeploymentEngineAsync(deletion, retentionEngine, application.Id, cancellationToken);
            if (inventory != null)
            {
                try { await inventory.PurgeAsync(application.Id, purgeBindings, cancellationToken); }
                catch (DockerReadException) { throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftUnownedResource); }
            }

            lock (_buildContextsGate)
                archiveExecution.PruneBuildContexts(BuildRoot, _activeBuildContexts, application.Id);
            secrets.RemoveApplication(checkedApplication, operationId, Fingerprint(request), scope, request.DeleteVolumes);
            deletion.LogOperation("delete", operationId, ("Application", application.Name), ("Containers", removable.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            // Leave CleaningUp until the coordinator stores the terminal receipt.
        }
    }

    internal bool CommittedDeletion(DeploymentEntry entry) => secrets.CommittedDeletion(entry);

    private async Task ReinstallAsync(ApplicationRecord application, Guid operationId,
        IApplicationDeploymentProgress progress, CancellationToken cancellationToken)
    {
        await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Preflight, null, true), cancellationToken);
        await CheckDeploymentEngineAsync(runtime, application.RetainedEngine ??
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict), null, cancellationToken);
        var revision = catalog.FindRevision(application.CurrentRevisionId!.Value)
            ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.RevisionNotFound, 409);
        var claims = catalog.ReinstallClaims(application, revision, secrets);
        var execution = await runtime.PinReinstallAsync(application, revision, operationId, claims, secrets, cancellationToken);
        await CheckDeploymentEngineAsync(execution, application.RetainedEngine, application.Id, cancellationToken);
        var platform = await execution.PreflightEngineAsync(cancellationToken);
        ApplicationDeploymentRuntime.RequireCatalogPlatform(platform);
        var release = ApplicationCatalog.Require(application.CatalogTemplateId, application.CatalogTemplateVersion);
        if (release.ImageReference != revision.ImageReference || revision.ImageId is not { Length: > 0 }
            || (await execution.ResolveImageIdentityAsync(release.ImageReference, platform, cancellationToken)).ImageId != revision.ImageId)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ImageNotFound, 409);

        var definition = EffectiveDefinition(application, revision);
        EnsureExecutableDefinition(definition);
        await CheckPublishingPortAsync(execution, application, definition, cancellationToken);
        foreach (var entry in revision.Configuration.Where(entry => entry.IsSecret))
            if (!secrets.Has(application.Id, entry.Name, entry.SecretVersion))
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.SecretVersionMissing, 409);

        await ActivateRevisionAsync(execution, application, operationId, revision, progress, cancellationToken, rollback: false, retained: true);
    }

    private async Task<string> BuildArchiveImageAsync(ApplicationRecord application, DeploymentPlan plan, Guid operationId,
        string actor, IApplicationDeploymentProgress progress, CancellationToken cancellationToken)
    {
        var request = new RelaxKonOS.Server.Docker.DeploymentImageBuild(BuildRoot, application.Id, operationId, plan.ImageReference);
        var contextDirectory = request.ContextDirectory;
        lock (_buildContextsGate)
        {
            _activeBuildContexts.Add(contextDirectory);
        }
        try
        {
            string entryPoint;
            using (var archive = staging.Open(plan.ArchiveReferenceId!, actor))
                entryPoint = await archiveExecution.PrepareBuildContextAsync(archive.Stream, contextDirectory, plan,
                    application.WorkloadKind, application.ContainerPort, options, cancellationToken);
            await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Building, null, true), cancellationToken);
            var build = await runtime.BuildAsync(request, cancellationToken, line => liveLogs.Append(operationId, line));
            if (!build.Success)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.BuildFailed, 409, build.LogLines, build.LogTruncated);
            return entryPoint;
        }
        finally
        {
            lock (_buildContextsGate)
            {
                _activeBuildContexts.Remove(contextDirectory);
                archiveExecution.PruneBuildContexts(BuildRoot, _activeBuildContexts);
            }
        }
    }

    private async Task PullImageAsync(DeploymentPlan plan, Guid operationId, CancellationToken cancellationToken)
    {
        var pull = await runtime.PullAsync(plan.ImageReference, null, cancellationToken, line => liveLogs.Append(operationId, line));
        if (pull.Success) return;
        throw new ApplicationDeploymentException(pull.ProblemCode switch
        {
            "docker.not_installed" => ApplicationDeploymentProblemCodes.EngineNotInstalled,
            "docker.unavailable" => ApplicationDeploymentProblemCodes.EngineUnavailable,
            "docker.operation_timeout" => ApplicationDeploymentProblemCodes.RegistryUnreachable,
            "docker.permission_denied" => ApplicationDeploymentProblemCodes.RegistryAuthenticationFailed,
            _ => ApplicationDeploymentProblemCodes.ImageNotFound,
        }, 409, pull.LogLines, pull.LogTruncated);
    }

    /// <summary>
    /// Non-secret configuration becomes container environment; a secret becomes a read-only file
    /// under <see cref="SecretsMountPath"/> plus a <c>{NAME}_FILE</c> pointer, so its body never
    /// appears in the create request, the process list, or an inspect result.
    /// </summary>
    private static IReadOnlyList<string> BuildEnvironment(ApplicationRecord application, RevisionRecord revision)
    {
        var environment = new List<string>
        {
            $"RELAXKONOS_APPLICATION={application.Name}",
            $"RELAXKONOS_REVISION={revision.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            $"RELAXKONOS_READINESS={application.ReadinessLevel.ToString().ToLowerInvariant()}",
        };
        foreach (var entry in revision.Configuration)
        {
            if (entry.IsSecret)
            {
                environment.Add($"{entry.Name}_FILE={SecretsMountPath}/{entry.Name}");
                continue;
            }
            environment.Add($"{entry.Name}={entry.Value}");
        }
        return environment;
    }

    private async Task<bool> WaitForReadyAsync(ApplicationDeploymentRuntime execution, ApplicationRecord application, string containerId, Guid operationId,
        CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(options.HealthCheckTimeoutSeconds, 5, 3600));
        var interval = TimeSpan.FromSeconds(Math.Clamp(options.HealthCheckIntervalSeconds, 1, 30));
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await execution.IsReadyAsync(application, containerId, cancellationToken)) return true;

            // A container that already exited cannot become ready; fail fast instead of waiting.
            var details = await execution.InspectAsync(containerId, cancellationToken);
            if (details is not null && details.State is "exited" or "dead")
            {
                // docker start only confirms that the process was launched. If its entry point exits
                // immediately, waiting for the readiness deadline hides the real cause as a timeout.
                var output = await execution.LogsAsync(containerId, 200, cancellationToken);
                if (output is not null)
                    foreach (var line in output.Lines) liveLogs.Append(operationId, line, DeploymentStage.HealthChecking);
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.HealthCheckFailed, 409,
                    output?.Lines, output?.Truncated ?? false);
            }
            await Task.Delay(interval, cancellationToken);
        }
        return false;
    }

    /// <summary>A definition that cannot be executed is rejected before any host side effect.</summary>
    private static void EnsureExecutableDefinition(ApplicationRecord application)
    {
        if (application.ReadinessLevel == ApplicationReadinessLevel.Http
            && (application.HostPort is null || string.IsNullOrWhiteSpace(application.HealthCheckPath)))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
    }

    private async Task StopOrThrowAsync(string containerId, CancellationToken cancellationToken)
    {
        var stopped = await runtime.StopAsync(containerId, force: false, cancellationToken);
        if (!stopped.Success) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ContainerStopFailed, 409);
    }

    private static bool IsExpected(Exception exception) => exception
        is ApplicationDeploymentException or DeploymentFailure or IOException or InvalidOperationException or UnauthorizedAccessException;

    /// <summary>Execution uses the immutable revision snapshot. The mutable application record remains
    /// operator intent for the next release and must not leak into a rollback of an older revision.</summary>
    private static ApplicationRecord EffectiveDefinition(ApplicationRecord application, RevisionRecord revision) => application with
    {
        WorkloadKind = revision.WorkloadKind,
        ReadinessLevel = revision.ReadinessLevel,
        HealthCheckPath = revision.HealthCheckPath,
        ContainerPort = revision.ContainerPort,
        HostPort = revision.HostPort,
        BindAddress = revision.BindAddress,
        Limits = revision.Limits,
        Volumes = revision.Volumes,
        Configuration = revision.Configuration,
        SiteId = revision.SiteId,
    };

    private string DeploymentRoot => Path.Combine(environment.ContentRootPath, options.RootDirectory);
    private string BuildRoot => Path.Combine(DeploymentRoot, "build");

    /// <summary>Orders the request into a stable string so the fingerprint is reproducible.</summary>
    private static string Canonical(DeploymentSourceInputDto source) => string.Join('\u001e',
        source.ImageReference ?? "-", source.BaseImage ?? "-", source.ArchiveReferenceId ?? "-",
        source.RuntimeVersion ?? "-", source.ProgramEntry ?? "-",
        source.SelfContained ? "self-contained" : "framework-dependent",
        source.GitBuildId?.ToString("D") ?? "-",
        string.Join('\u001f', source.Arguments ?? []));

}

internal sealed class UnverifiedCreationException(Exception? inner = null)
    : Exception(ApplicationDeploymentProblemCodes.CandidateUnverified, inner);

/// <summary>A failure whose recovery outcome must be reported separately from the original error.</summary>
internal sealed class DeploymentFailure(string problemCode, string recoveryProblemCode,
    IReadOnlyList<string>? diagnostics = null, bool diagnosticsTruncated = false) : Exception(problemCode)
{
    public string ProblemCode { get; } = problemCode;
    // An unsuccessful compensation cannot release admission. Keep the initiating problem and
    // let startup re-inspect the original receipt, except for retained data which needs review.
    internal ApplicationDeploymentRecovery Outcome(bool retained) =>
        recoveryProblemCode == ApplicationDeploymentProblemCodes.RecoveryFailed
            ? new(DeploymentOperationState.Interrupted, ProblemCode, retained
                ? ApplicationDeploymentService.RetainedOutcomeUnknown : ApplicationDeploymentProblemCodes.CandidateUnverified)
            : new(DeploymentOperationState.Failed, ProblemCode, recoveryProblemCode);
    public IReadOnlyList<string>? Diagnostics { get; } = diagnostics;
    public bool DiagnosticsTruncated { get; } = diagnosticsTruncated;
}

/// <summary>Log sanitization shared with the proxy domain so no credential ever reaches the client.</summary>
internal static class ApplicationDeploymentLogSanitizer
{
    public const int MaximumLineLength = 512;
    public static string Sanitize(string? line) => ProxyLogSanitizer.Sanitize(line, MaximumLineLength);
}

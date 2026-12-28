using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.ApplicationDeployments;

/// <summary>
/// Owns the operator-facing definition of a deployment target: the templates that can be chosen, the
/// application record itself, its published revisions, its recent operations, and its logs. It never
/// starts a workload — that belongs to <see cref="ApplicationDeploymentService"/> behind the
/// operation coordinator — returns saved configuration values to the operator.
/// </summary>
internal sealed class ApplicationDeploymentManager(
    ApplicationDeploymentCatalogStore catalog,
    ApplicationDeploymentSecretStore secrets,
    ApplicationDeploymentOperationStore operations,
    ApplicationDeploymentRuntime runtime,
    ApplicationContainerObservation observation,
    ApplicationDeploymentOptions options,
    ApplicationDeploymentImageTagCatalog imageTags)
{
    public ApplicationDto ReadReceipt(ApplicationDto application) => application with
    {
        Configuration = Resolve(application.Id, application.Configuration)
    };

    public ApplicationRevisionDto ReadRevisionValues(ApplicationRevisionDto revision) => revision with
    {
        Configuration = Resolve(revision.ApplicationId, revision.Configuration)
    };

    private ApplicationConfigEntryDto[] Resolve(Guid id, IReadOnlyList<ApplicationConfigEntryDto> entries) =>
        [.. entries.Select(entry => entry.IsSecret
            ? entry with { Value = secrets.Reveal(id, entry.Name, entry.SecretVersion!.Value) } : entry)];

    public ApplicationDeploymentTemplateDto[] Templates() => ApplicationTemplateCatalog.DescribeAll(options);

    /// <summary>Returns recent public tags without ever sending credentials to a registry.</summary>
    public Task<ApplicationImageTagsDto> ImageTagsAsync(string repository, CancellationToken cancellationToken) =>
        imageTags.ListAsync(repository, cancellationToken);

    /// <summary>
    /// Share one listing and inspect each matching container to verify its binding. When the engine cannot be reached the observed state is
    /// reported as unknown rather than invented: an unreachable engine is not a stopped workload.
    /// </summary>
    public async Task<ApplicationDto[]> ListAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<DockerContainerDto>? containers;
        try { containers = await observation.ListAsync(cancellationToken); }
        catch (ApplicationDeploymentException) { containers = null; }

        var revisions = catalog.ReadRevisionsAll().ToDictionary(revision => revision.Id);
        var result = new List<ApplicationDto>();
        foreach (var application in catalog.ReadApplications())
        {
            var view = containers is null ? new ApplicationContainerObservation.RuntimeView(null, false, false)
                : await observation.InspectAsync(application, containers, cancellationToken);
            result.Add(ApplicationDeploymentMapper.Describe(application,
                application.CurrentRevisionId is { } currentId && revisions.TryGetValue(currentId, out var current) ? current : null,
                view.Container, view.EngineAvailable, view.Owned, secrets: null));
        }
        return result.ToArray();
    }

    public async Task<ApplicationDeploymentSnapshotDto> SnapshotAsync(Guid applicationId, CancellationToken cancellationToken)
    {
        var application = Require(applicationId);
        var view = await observation.ObserveAsync(application, cancellationToken);
        var revisions = catalog.ReadRevisions(applicationId);
        var current = revisions.FirstOrDefault(revision => revision.Id == application.CurrentRevisionId);
        var active = operations.GetActive(applicationId);
        return new ApplicationDeploymentSnapshotDto(
            ApplicationDeploymentMapper.Describe(application, current, view.Container, view.EngineAvailable, view.Owned, secrets: null),
            [.. revisions.Select(revision => ApplicationDeploymentMapper.Revision(revision, application.CurrentRevisionId, secrets: null))],
            Operations(applicationId, 50),
            active?.Operation);
    }

    public ApplicationRevisionDto[] Revisions(Guid applicationId)
    {
        var application = Require(applicationId);
        return [.. catalog.ReadRevisions(applicationId)
            .Select(revision => ApplicationDeploymentMapper.Revision(revision, application.CurrentRevisionId, secrets: null))];
    }

    public DeploymentOperationDto[] Operations(Guid applicationId, int maximum)
    {
        Require(applicationId);
        return [.. operations.Read()
            .Where(entry => entry.Operation.ApplicationId == applicationId)
            .OrderByDescending(entry => entry.Operation.CreatedAt)
            .Take(Math.Clamp(maximum, 1, 200))
            .Select(entry => entry.Operation)];
    }

    /// <summary>Container output with the same bounded, sanitized treatment the proxy domain uses.</summary>
    public async Task<DeploymentLogDto> LogsAsync(Guid applicationId, int tail, CancellationToken cancellationToken)
    {
        var application = Require(applicationId);
        var view = await observation.ObserveAsync(application, cancellationToken);
        if (!view.EngineAvailable || !view.Owned || view.Container is null || application.ManagedCompose)
            return new DeploymentLogDto(applicationId, null, application.CurrentRevisionId, [], false);

        var logs = await runtime.LogsAsync(view.Container.Id, tail, cancellationToken);
        return logs is null
            ? new DeploymentLogDto(applicationId, view.Container.Id, application.CurrentRevisionId, [], false)
            : new DeploymentLogDto(applicationId, view.Container.Id, application.CurrentRevisionId,
                [.. logs.Lines.Select(ApplicationDeploymentLogSanitizer.Sanitize)], logs.Truncated);
    }

    /// <summary>
    /// Bounded output of the step that produced an operation's outcome. An unknown operation and an
    /// operation that recorded no output both answer null, so the route reports them identically and
    /// a client never has to tell "nothing to show" apart from "does not exist".
    /// </summary>
    public DeploymentOperationDiagnosticsDto? OperationDiagnostics(Guid operationId)
    {
        var entry = operations.Get(operationId);
        if (entry?.Diagnostics is not { Length: > 0 } lines) return null;
        var operation = entry.Operation;
        return new DeploymentOperationDiagnosticsDto(operation.OperationId, operation.ApplicationId, operation.Kind, operation.Stage,
            operation.ProblemCode, lines, entry.DiagnosticsTruncated);
    }

    /// <summary>
    /// Creates the definition. The source archive or image is deliberately not part of it: a published
    /// revision binds the source, so the definition can be edited without implying a rebuild.
    /// </summary>
    public async Task<ApplicationDto> CreateAsync(CreateApplicationRequest request, string actor, CancellationToken cancellationToken,
        ApplicationCatalog.Entry? catalogTemplate = null, DefinitionWrite? write = null)
    {
        if (!Enum.IsDefined(request.SourceKind))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);

        cancellationToken.ThrowIfCancellationRequested();
        var identity = Guid.NewGuid();
        ApplicationRecord application;
        try
        {
            var volumes = Volumes(request.Volumes);
            var configuration = Configuration(identity, request.Configuration, allowExistingVersions: false);
            var definition = Validate(identity, request.Name, request.WorkloadKind, request.ReadinessLevel, request.HealthCheckPath,
                request.ContainerPort, request.HostPort, request.BindAddress, request.Limits, volumes, configuration, request.SiteId);
            cancellationToken.ThrowIfCancellationRequested();
            var now = DateTimeOffset.UtcNow;
            application = new ApplicationRecord(identity, definition.Name,
                ApplicationDeploymentValidation.Reference(actor), request.SourceKind, definition.WorkloadKind,
                ApplicationDesiredState.Stopped, definition.ReadinessLevel, definition.HealthCheckPath,
                definition.ContainerPort, definition.HostPort, definition.BindAddress, definition.Limits,
                volumes, configuration, null, null, null, null, definition.SiteId, null, now, now, null,
                catalogTemplate?.Id, catalogTemplate?.Version, catalogTemplate?.IsMultiService == true);
            catalog.Create(application, write);
        }
        catch
        {
            secrets.RemoveApplication(identity);
            throw;
        }
        return await DescribeCommittedAsync(application, cancellationToken);
    }

    internal async Task PreflightCatalogInstallAsync(CreateApplicationRequest definition, CancellationToken cancellationToken,
        bool managedCompose = false)
    {
        if (managedCompose) await runtime.PreflightManagedComposeAsync(cancellationToken);
        else ApplicationDeploymentRuntime.RequireCatalogPlatform(await runtime.PreflightEngineAsync(cancellationToken));
        if (runtime.ProbeBindAddress(definition.BindAddress ?? "127.0.0.1", definition.HostPort) is { } conflict)
            throw conflict;
    }

    /// <summary>
    /// Replaces the stored definition. Runtime-bound fields such as ports, limits, and mounts only take
    /// effect on the next deployment, because applying them means replacing the container instance.
    /// </summary>
    public async Task<ApplicationDto> UpdateAsync(Guid applicationId, UpdateApplicationRequest request, CancellationToken cancellationToken, DefinitionWrite? write = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var baseline = Require(applicationId);
        if (baseline.DesiredState == ApplicationDesiredState.Retained || baseline.ManagedCompose)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.NotSupported, 409);
        if (request.ExpectedUpdatedAt == default)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
        if (baseline.UpdatedAt != request.ExpectedUpdatedAt)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DefinitionConflict, 409);
        if (operations.GetActive(applicationId) is not null || operations.HasUnresolvedOutcome(applicationId))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
        var volumes = Volumes(request.Volumes);
        // The secret store reads retained catalog references during rotation. Resolve outside the
        // catalog lock to keep the stores' lock order consistent; an uncommitted secret version is
        // never selected by a definition or revision.
        var configuration = Configuration(applicationId, request.Configuration, allowExistingVersions: true);
        var definition = Validate(applicationId, request.Name, request.WorkloadKind, request.ReadinessLevel, request.HealthCheckPath,
            request.ContainerPort, request.HostPort, request.BindAddress, request.Limits, volumes, configuration, request.SiteId);
        var updated = catalog.Update(applicationId, application =>
        {
            // Checking again under the write lock closes the gap between validation and commit.
            if (application.UpdatedAt != request.ExpectedUpdatedAt)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DefinitionConflict, 409);
            if (operations.GetActive(applicationId) is not null || operations.HasUnresolvedOutcome(applicationId))
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
            var now = DateTimeOffset.UtcNow;
            return application with
            {
                Name = definition.Name,
                WorkloadKind = definition.WorkloadKind,
                ReadinessLevel = definition.ReadinessLevel,
                HealthCheckPath = definition.HealthCheckPath,
                ContainerPort = definition.ContainerPort,
                HostPort = definition.HostPort,
                BindAddress = definition.BindAddress,
                Limits = definition.Limits,
                Volumes = volumes,
                Configuration = configuration,
                SiteInstanceId = application.SiteId == definition.SiteId ? application.SiteInstanceId : null,
                Domain = application.SiteId == definition.SiteId ? application.Domain : null,
                SiteId = definition.SiteId,
                UpdatedAt = now > application.UpdatedAt ? now : application.UpdatedAt.AddTicks(1),
            };
        }, write);
        return await DescribeCommittedAsync(updated, cancellationToken);
    }

    public CatalogApplicationUpdatePreviewDto CatalogUpdatePreview(Guid applicationId, string templateVersion)
    {
        var snapshot = catalog.ReadBackupSnapshot(applicationId);
        var target = ApplicationCatalog.Require(snapshot.Application.CatalogTemplateId, templateVersion);
        return ApplicationCatalogUpdates.Preview(snapshot.Application,
            snapshot.Revisions.FirstOrDefault(x => x.Id == snapshot.Application.CurrentRevisionId), target, operations.GetActive(applicationId) is not null);
    }

    public ApplicationRecord Require(Guid applicationId) => catalog.Find(applicationId)
        ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ApplicationNotFound, 404);

    private async Task<ApplicationDto> DescribeCommittedAsync(ApplicationRecord application, CancellationToken cancellationToken)
    {
        // A disconnected caller may cancel observation, but the durable definition already owns
        // its secret versions. Finish the receipt so a retry never rotates or creates again.
        ApplicationContainerObservation.RuntimeView view;
        try { view = await observation.ObserveAsync(application, cancellationToken); }
        catch (OperationCanceledException) { view = new(null, false, false); }
        var current = application.CurrentRevisionId is { } id ? catalog.FindRevision(id) : null;
        return ApplicationDeploymentMapper.Describe(application, current, view.Container, view.EngineAvailable, view.Owned, secrets: null);
    }

    private static ApplicationVolumeRecord[] Volumes(IReadOnlyList<ApplicationVolumeDto>? volumes) => volumes is null
        ? []
        : [.. volumes.Select(volume => new ApplicationVolumeRecord(
            volume.Name?.Trim() ?? string.Empty, volume.ContainerPath?.Trim() ?? string.Empty, volume.ReadOnly))];

    /// <summary>
    /// Resolves the configuration list into records. A secret is stored through the protected store and
    /// only its version is kept in the record, so the value can never reach a revision snapshot or a
    /// log. On update an already-stored version may be referenced instead of re-sending the value.
    /// </summary>
    private ApplicationConfigRecord[] Configuration(Guid applicationId, IReadOnlyList<ApplicationConfigEntryDto>? entries,
        bool allowExistingVersions)
    {
        if (entries is null) return [];
        var records = new ApplicationConfigRecord[entries.Count];
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            var name = entry.Name?.Trim() ?? string.Empty;
            if (!ApplicationDeploymentValidation.IsValidEnvironmentName(name))
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);

            if (!entry.IsSecret)
            {
                // A control character here would let a value break out of the container environment
                // list, so it is rejected instead of being escaped.
                if (entry.Value is null || entry.Value.Length > 4096 || entry.Value.Any(char.IsControl))
                    throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
                records[index] = new ApplicationConfigRecord(name, false, 0, entry.Value);
                continue;
            }

            if (!string.IsNullOrEmpty(entry.Value))
            {
                if (entry.Value.Length > 4096)
                    throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
                var savedVersion = allowExistingVersions && entry.SecretVersion is { } existingVersion
                    && secrets.Has(applicationId, name, existingVersion)
                    && secrets.Reveal(applicationId, name, existingVersion) == entry.Value
                        ? existingVersion : secrets.Set(applicationId, name, entry.Value);
                records[index] = new ApplicationConfigRecord(name, true, savedVersion, null);
                continue;
            }

            if (allowExistingVersions && entry.SecretVersion is { } version && secrets.Has(applicationId, name, version))
            {
                records[index] = new ApplicationConfigRecord(name, true, version, null);
                continue;
            }

            throw new ApplicationDeploymentException(allowExistingVersions
                ? ApplicationDeploymentProblemCodes.SecretVersionMissing
                : ApplicationDeploymentProblemCodes.InvalidRequest, allowExistingVersions ? 409 : 400);
        }
        return records;
    }

    /// <summary>
    /// Validates the definition as a whole, including the cross-field rules that a per-field check
    /// cannot express: an HTTP-readiness workload needs a published port and a path to probe, a worker
    /// cannot be HTTP-ready, a proxy association needs a port to reach, and two applications may not
    /// publish the same host port.
    /// </summary>
    private Definition Validate(Guid applicationId, string? name, ApplicationWorkloadKind workloadKind,
        ApplicationReadinessLevel readinessLevel, string? healthCheckPath, int containerPort, int? hostPort,
        string? bindAddress, ApplicationResourceLimitsDto? limits, ApplicationVolumeRecord[] volumes,
        ApplicationConfigRecord[] configuration, string? siteId)
    {
        if (!ApplicationDeploymentValidation.IsValidName(name)
            || !Enum.IsDefined(workloadKind) || !Enum.IsDefined(readinessLevel)
            || !ApplicationDeploymentValidation.IsValidPort(containerPort)
            || (hostPort is { } port && !ApplicationDeploymentValidation.IsValidPort(port))
            || !ApplicationDeploymentValidation.IsValidBindAddress(bindAddress)
            || !ApplicationDeploymentValidation.IsValidLimits(limits)
            || !ApplicationDeploymentValidation.IsValidVolumes(volumes)
            || !ApplicationDeploymentValidation.IsValidConfiguration(configuration))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);

        // Process readiness has no probe, so a path left over from a previous definition is cleared
        // rather than rejected: it has no effect and rejecting it would only surprise the operator.
        var path = readinessLevel == ApplicationReadinessLevel.Http ? healthCheckPath?.Trim() : null;
        if (!ApplicationDeploymentValidation.IsValidHealthPath(path))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
        switch (readinessLevel)
        {
            case ApplicationReadinessLevel.Http when (hostPort is null || string.IsNullOrWhiteSpace(path)):
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
            case ApplicationReadinessLevel.Http when workloadKind != ApplicationWorkloadKind.Web:
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
        }

        if (siteId is not null && (siteId.Length > 128 || !siteId.All(char.IsAsciiLetterOrDigit) || hostPort is null))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
        if (hostPort is { } published && catalog.ReadApplications()
            .Any(application => application.Id != applicationId && application.HostPort == published))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.PortConflict);

        return new Definition(name!, workloadKind, readinessLevel, path, containerPort, hostPort, bindAddress!,
            limits ?? new ApplicationResourceLimitsDto(), siteId);
    }

    private sealed record Definition(
        string Name,
        ApplicationWorkloadKind WorkloadKind,
        ApplicationReadinessLevel ReadinessLevel,
        string? HealthCheckPath,
        int ContainerPort,
        int? HostPort,
        string BindAddress,
        ApplicationResourceLimitsDto Limits,
        string? SiteId);
}

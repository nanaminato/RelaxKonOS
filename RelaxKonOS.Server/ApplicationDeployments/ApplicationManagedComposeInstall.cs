using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.ApplicationDeployments;

internal sealed partial class ApplicationManagedComposeInstall(ApplicationDeploymentCatalogStore catalog,
    ApplicationDeploymentSecretStore secrets, ApplicationDeploymentRuntime runtime,
    ApplicationManagedComposeDispatch dispatch, ApplicationDeploymentOptions options)
{
    internal Func<CancellationToken, Task<LocalDockerInventoryReader>> OpenInventory { get; init; } = runtime.OpenRetainedVolumeEngineAsync;

    internal async Task DeployAsync(ApplicationRecord application, Guid operationId, string actor,
        IApplicationDeploymentProgress progress, CancellationToken ct)
    {
        var release = ApplicationCatalog.Require(application.CatalogTemplateId, application.CatalogTemplateVersion);
        if (!release.IsMultiService || application.HostPort is not { } port)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
        var platform = await runtime.PreflightManagedComposeAsync(ct);
        if (runtime.ProbeBindAddress(application.BindAddress, port) is { } conflict) throw conflict;

        var plan = Compile(release, application.Id, port, application.Configuration);
        ManagedComposeRetention? retained = null;
        if (application.DesiredState == ApplicationDesiredState.Retained)
        {
            if (application.CurrentRevisionId is not { } priorId || application.ContainerId is not null ||
                catalog.FindRevision(priorId) is not { ManagedImages: not null } prior || prior.HostPort != port ||
                prior.Platform != platform || !prior.Configuration.SequenceEqual(application.Configuration)) throw Conflict();
            retained = RequireRetention(application, prior, plan);
            _ = catalog.ComposeClaims(retained.Binding, secrets);
            await CheckAsync(retained, true, ct);
        }
        var values = plan.Services.ToDictionary(service => service.Id,
            _ => new Dictionary<string, string>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var field in application.Configuration)
        {
            var value = field.IsSecret ? secrets.Reveal(application.Id, field.Name, field.SecretVersion) : field.Value!;
            foreach (var binding in release.Fields.Single(definition => definition.Id == field.Name).Bindings)
                values[binding.Service].Add(binding.EnvironmentName, value);
        }
        var environment = values.ToDictionary(service => service.Key,
            service => (IReadOnlyDictionary<string, string>)service.Value, StringComparer.Ordinal);
        var definition = plan.RenderDeployment(out _, environment);
        var reference = DockerStackValidation.DefinitionVersion(definition.Name, definition.ComposeYaml);
        await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Pulling, Cancellable: true), ct);
        var images = new List<ManagedServiceImage>();
        foreach (var service in plan.Services)
        {
            var identity = await runtime.ResolveImageIdentityAsync(service.ImageReference, platform, ct);
            if (identity.ImageId is null)
            {
                var pull = await runtime.PullAsync(service.ImageReference, null, ct, _ => { });
                if (!pull.Success) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ImageNotFound);
                identity = await runtime.ResolveImageIdentityAsync(service.ImageReference, platform, ct);
            }
            if (identity.ImageId is null) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ImageNotFound);
            images.Add(new ManagedServiceImage(service.Id, service.ImageReference, identity.ImageId));
        }
        var webImage = images.Single(image => image.Service == plan.WebService);
        if (retained is not null && !retained.Revision.ManagedImages!.OrderBy(i => i.Service, StringComparer.Ordinal)
            .SequenceEqual(images.OrderBy(i => i.Service, StringComparer.Ordinal))) throw Conflict();
        var revision = retained?.Revision ?? catalog.AddRevision(new RevisionRecord(Guid.NewGuid(), application.Id, 0, ApplicationSourceKind.Image,
            "managed-compose-v1", reference, webImage.ImageReference, webImage.ImageId, platform, null,
            application.WorkloadKind, application.ReadinessLevel, application.HealthCheckPath, "image default", [],
            application.ContainerPort, application.HostPort, application.BindAddress, application.Limits,
            application.Volumes, application.Configuration, application.SiteId, ApplicationDeploymentValidation.Reference(actor),
            DateTimeOffset.UtcNow, release.Id, release.Version, ManagedImages: [.. images]), out _);

        await progress.ReportAsync(ApplicationDeploymentProgress.Creating(revision, cancellable: false), ct);
        // The immutable revision binds both protected versions and public fields.
        var credential = retained is null ? revision.Id.ToString("N") : application.ManagedComposeProof!;
        var receipt = await dispatch.DispatchAsync(operationId, revision.Id, plan, environment, credential, ct, retained);
        await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.HealthChecking, Cancellable: false), ct);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(options.HealthCheckTimeoutSeconds, 5, 3600));
        var interval = TimeSpan.FromSeconds(Math.Clamp(options.HealthCheckIntervalSeconds, 1, 30));
        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (receipt.State == DockerStackOperationState.Succeeded)
            {
                var observation = await VerifyAsync(application, revision, plan, receipt, ct);
                if (observation is { } verified)
                {
                    if (retained is not null && !retained.Binding.SameData(verified.Binding)) throw Conflict();
                    await progress.ReportAsync(new ApplicationDeploymentProgress(DeploymentStage.Activating, Cancellable: false), ct);
                    catalog.Activate(application.Id, revision.Id, DateTimeOffset.UtcNow, (verified.Web.Name, verified.Web.Id),
                        expected: application, managedComposeProof: secrets.ProtectCompose(verified.Binding));
                    return;
                }
            }
            else if (receipt.State is not (DockerStackOperationState.Queued or DockerStackOperationState.Running))
                throw new ApplicationDeploymentException(ApplicationManagedComposeDispatch.OutcomeUnknown);
            await Task.Delay(interval, ct);
            receipt = dispatch.ObserveOriginal(operationId) ?? throw new ApplicationDeploymentException(ApplicationManagedComposeDispatch.OutcomeUnknown);
        }
        throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.HealthCheckTimeout);
    }

    internal async Task<bool> RecoverAsync(DeploymentEntry entry, DockerStackOperationDto receipt, CancellationToken ct)
    {
        if (receipt.State != DockerStackOperationState.Succeeded || entry.Operation.TargetRevisionId is not { } revisionId
            || catalog.FindRevision(revisionId) is not { ManagedImages: not null, HostPort: { } port } revision
            || revision.Number != entry.Operation.TargetRevisionNumber || revision.InputReference != entry.Compose?.PlanReference
            || catalog.Find(entry.Operation.ApplicationId) is not { ManagedCompose: true } application
            || application.Id != revision.ApplicationId
            || application.CurrentRevisionId is { } current && current != revision.Id)
            return false;
        var release = ApplicationCatalog.Require(revision.CatalogTemplateId, revision.CatalogTemplateVersion);
        await runtime.PreflightManagedComposeAsync(ct);
        var plan = Compile(release, application.Id, port, revision.Configuration);
        if (DefinitionReference(plan) != revision.InputReference) return false;
        if (entry.Operation.Kind == DeploymentOperationKind.Delete)
        {
            if (application.ManagedComposeProof is not { } proof ||
                DockerStackValidation.Reference(proof) != entry.Compose?.CredentialReference) return false;
            await FinishRetentionAsync(application, RequireRetention(application, revision, plan), receipt, ct);
            return true;
        }
        if (receipt.Kind != DockerStackOperationKind.Deploy ||
            entry.Operation.Kind is not (DeploymentOperationKind.Deploy or DeploymentOperationKind.Reinstall)) return false;
        var observation = await VerifyAsync(application, revision, plan, receipt, ct);
        if (observation is not { } verified) return false;
        if (application.DesiredState == ApplicationDesiredState.Retained)
        {
            if (entry.Operation.Kind != DeploymentOperationKind.Reinstall || application.ManagedComposeProof is not { } previous ||
                DockerStackValidation.Reference(previous) != entry.Compose?.CredentialReference ||
                !RequireRetention(application, revision, plan).Binding.SameData(verified.Binding)) return false;
        }
        else if (application.CurrentRevisionId == revision.Id)
            return application.ContainerId == verified.Web.Id && application.ContainerName == verified.Web.Name &&
                secrets.MatchesCompose(application.ManagedComposeProof, verified.Binding);
        else if (entry.Operation.Kind == DeploymentOperationKind.Reinstall) return false;
        catalog.Activate(application.Id, revision.Id, DateTimeOffset.UtcNow, (verified.Web.Name, verified.Web.Id),
            expected: application, managedComposeProof: secrets.ProtectCompose(verified.Binding));
        return true;
    }

    private static ManagedComposePlan Compile(ApplicationCatalog.Entry release, Guid id, int port, ApplicationConfigRecord[] configuration) =>
        release.CompileTopology(id, port, configuration.Select(field => field.Name).ToHashSet(StringComparer.Ordinal));

    private async Task<(DockerContainerDetailsDto Web, ManagedComposeBinding Binding)?> VerifyAsync(ApplicationRecord application, RevisionRecord revision,
        ManagedComposePlan plan, DockerStackOperationDto receipt, CancellationToken ct)
    {
        if (receipt.Services.Count != plan.Services.Count || revision.ManagedImages?.Length != plan.Services.Count) return null;
        DockerContainerDetailsDto? web = null;
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var service in plan.Services)
        {
            var containerName = plan.ContainerName(service.Id);
            var expected = revision.ManagedImages.SingleOrDefault(image => image.Service == service.Id);
            if (expected?.ImageReference != service.ImageReference || !receipt.Services.Any(observed =>
                observed.Service == service.Id && observed.Container == containerName && observed.State == "running"))
                return null;
            var details = await runtime.InspectAsync(containerName, ct);
            if (details is null || details.Name != containerName || string.IsNullOrWhiteSpace(details.Id)
                || details.State != "running" || details.ImageId != expected.ImageId
                || !ApplicationDeploymentValidation.IsOwnedBy(details.Labels, application.Id)
                || details.Labels.GetValueOrDefault(DockerStackValidation.ComposeProjectLabel) != plan.Project
                || details.Labels.GetValueOrDefault("com.docker.compose.service") != service.Id
                || !details.Networks.SequenceEqual([plan.NetworkName]))
                return null;
            ids.Add(service.Id, details.Id);
            var published = details.Ports.Where(binding => !binding.EndsWith(" → ", StringComparison.Ordinal));
            if (service.Id == plan.WebService)
            {
                if (!published.SequenceEqual([$"{service.ContainerPort}/tcp → 127.0.0.1:{plan.HostPort}"])) return null;
                web = details;
            }
            else if (published.Any()) return null;
        }
        if (web is null || !await runtime.VerifyManagedComposeResourcesAsync(plan, ct)
            || !await runtime.IsReadyAsync(application, web.Id, ct, requireSuccessStatus: true)) return null;
        try
        {
            using var inventory = await OpenInventory(ct);
            return (web, await inventory.CaptureComposeAsync(plan, revision, ids, receipt.OperationId, ct));
        }
        catch (Exception error) when (error is IOException or TimeoutException or System.Text.Json.JsonException)
        {
            throw new DockerReadException("docker.invalid_inventory");
        }
    }
}

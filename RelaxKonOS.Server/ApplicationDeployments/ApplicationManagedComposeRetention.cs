using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.ApplicationDeployments;

internal sealed partial class ApplicationManagedComposeInstall
{
    internal async Task RetainAsync(ApplicationRecord app, Guid operationId, IApplicationDeploymentProgress progress,
        CancellationToken ct)
    {
        if (app.CurrentRevisionId is not { } id || catalog.FindRevision(id) is not { ManagedImages: not null, HostPort: { } port } revision)
            throw Conflict();
        await runtime.PreflightManagedComposeAsync(ct);
        var release = ApplicationCatalog.Require(revision.CatalogTemplateId, revision.CatalogTemplateVersion);
        var plan = Compile(release, app.Id, port, revision.Configuration);
        var target = RequireRetention(app, revision, plan);
        if (app.DesiredState != ApplicationDesiredState.Running || app.ContainerName != plan.ContainerName(plan.WebService) ||
            app.ContainerId != target.Binding.Containers.GetValueOrDefault(plan.WebService)) throw Conflict();
        foreach (var field in revision.Configuration.Where(f => f.IsSecret))
            _ = secrets.Reveal(app.Id, field.Name, field.SecretVersion);
        await CheckAsync(target, false, ct);
        if (catalog.Find(app.Id) != app) throw Conflict();
        await progress.ReportAsync(ApplicationDeploymentProgress.Deactivating(revision), ct);
        var receipt = await dispatch.RetainAsync(operationId, target, app.ManagedComposeProof!, ct);
        var deadline = DateTimeOffset.UtcNow.AddMinutes(5);
        while (receipt.State is DockerStackOperationState.Queued or DockerStackOperationState.Running)
        {
            if (DateTimeOffset.UtcNow >= deadline) throw new ApplicationDeploymentException(ApplicationManagedComposeDispatch.OutcomeUnknown);
            await Task.Delay(300, ct);
            receipt = dispatch.ObserveOriginal(operationId) ?? throw new ApplicationDeploymentException(ApplicationManagedComposeDispatch.OutcomeUnknown);
        }
        await FinishRetentionAsync(app, target, receipt, ct);
    }

    private ManagedComposeRetention RequireRetention(ApplicationRecord app, RevisionRecord revision, ManagedComposePlan plan)
    {
        if (!app.ManagedCompose || app.CatalogTemplateId != revision.CatalogTemplateId ||
            app.CatalogTemplateVersion != revision.CatalogTemplateVersion ||
            revision.InputReference != DefinitionReference(plan) ||
            secrets.ReadCompose(app, revision) is not { } binding) throw Conflict();
        return new(plan, revision, binding, OpenInventory);
    }

    private static string DefinitionReference(ManagedComposePlan plan)
    {
        var shape = plan.Services.ToDictionary(service => service.Id, service => (IReadOnlyDictionary<string, string>)
            service.EnvironmentNames.ToDictionary(name => name, _ => "", StringComparer.Ordinal), StringComparer.Ordinal);
        var definition = plan.RenderDeployment(out _, shape);
        return DockerStackValidation.DefinitionVersion(definition.Name, definition.ComposeYaml);
    }

    private async Task FinishRetentionAsync(ApplicationRecord app, ManagedComposeRetention target,
        DockerStackOperationDto receipt, CancellationToken ct)
    {
        if (receipt.State != DockerStackOperationState.Succeeded || receipt.Kind != DockerStackOperationKind.Delete ||
            receipt.ProjectName != target.Plan.Project || receipt.Services.Count != 0) throw Conflict();
        await CheckAsync(target, true, ct);
        catalog.WithApplication(app.Id, current =>
        {
            if (current != app) throw Conflict();
            return current.DesiredState == ApplicationDesiredState.Retained ? current : catalog.MarkRetained(app.Id);
        });
    }

    private static async Task CheckAsync(ManagedComposeRetention target, bool detached, CancellationToken ct)
    {
        try { await target.CheckAsync(detached, ct); }
        catch (Exception error) when (error is IOException or TimeoutException or System.Text.Json.JsonException or DockerReadException)
        {
            throw Conflict();
        }
    }

    private static ApplicationDeploymentException Conflict() => new(ApplicationDeploymentProblemCodes.ResourceConflict, 409);
}

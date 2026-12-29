using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.ApplicationDeployments;

/// <summary>Bridges the application and Docker ledgers at the point where a Compose deployment can be accepted.</summary>
internal sealed class ApplicationManagedComposeDispatch(ApplicationDeploymentOperationStore operations,
    DockerStackOperationCoordinator? docker = null)
{
    internal const string OutcomeUnknown = "application-deployment.managed_compose_outcome_unknown";
    internal bool Available => docker is not null;

    internal async Task PreflightAsync(ManagedComposePlan plan, CancellationToken ct)
    {
        if (docker is null) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.NotSupported, 503);
        try { await docker.PreflightManagedAsync(plan, ct); }
        catch (DockerStackException error) { throw new ApplicationDeploymentException(error.ProblemCode, error.StatusCode); }
    }

    internal async Task<DockerStackOperationDto> DispatchAsync(Guid operationId, Guid revisionId, ManagedComposePlan plan,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> environment, string credentialRevision,
        CancellationToken cancellationToken, ManagedComposeRetention? retained = null)
    {
        if (docker is null)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.NotSupported, 503);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(credentialRevision))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 500);
        var definition = plan.RenderDeployment(out _, environment);
        var intent = new ManagedComposeIntent(DockerStackValidation.DefinitionVersion(definition.Name, definition.ComposeYaml),
            DockerStackValidation.Reference(credentialRevision));
        var kind = retained is null ? DeploymentOperationKind.Deploy : DeploymentOperationKind.Reinstall;
        if (!operations.PrepareComposeDispatch(operationId, plan.InstanceId, revisionId, intent, kind))
            return ObserveOriginal(operations.Get(operationId)!)
                ?? throw new ApplicationDeploymentException(OutcomeUnknown);

        var accepted = await docker.DeployManagedAsync(plan, environment, operationId, credentialRevision, cancellationToken, retained);
        operations.BindComposeReceipt(operationId, accepted.OperationId);
        return accepted;
    }

    internal async Task<DockerStackOperationDto> RetainAsync(Guid operationId, ManagedComposeRetention target,
        string proof, CancellationToken ct)
    {
        if (docker is null) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.NotSupported, 503);
        ct.ThrowIfCancellationRequested();
        var intent = new ManagedComposeIntent(target.Revision.InputReference, DockerStackValidation.Reference(proof));
        if (!operations.PrepareComposeDispatch(operationId, target.Plan.InstanceId, target.Revision.Id, intent, DeploymentOperationKind.Delete))
            return ObserveOriginal(operationId) ?? throw new ApplicationDeploymentException(OutcomeUnknown);
        var accepted = await docker.RetainManagedAsync(target, operationId, intent.CredentialReference, ct);
        operations.BindComposeReceipt(operationId, accepted.OperationId);
        return accepted;
    }

    internal DockerStackOperationDto? ObserveOriginal(DeploymentEntry entry)
    {
        if (entry.Compose is not { } intent || docker is null) return null;
        var operation = entry.Operation;
        var retaining = operation.Kind == DeploymentOperationKind.Delete;
        var receipt = retaining
            ? docker.GetRetentionByRequest(operation.ApplicationId, operation.OperationId, intent.PlanReference, intent.CredentialReference)
            : docker.GetManagedByRequest(operation.ApplicationId, operation.OperationId, intent.PlanReference, intent.CredentialReference);
        if (receipt is null || receipt.Kind != (retaining ? DockerStackOperationKind.Delete : DockerStackOperationKind.Deploy)
            || receipt.ProjectName != DockerStackValidation.ApplicationComposeProjectPrefix + operation.ApplicationId.ToString("N")
            || intent.ReceiptId is { } savedId && receipt.OperationId != savedId)
            return null;
        operations.BindComposeReceipt(operation.OperationId, receipt.OperationId);
        return receipt;
    }

    internal DockerStackOperationDto? ObserveOriginal(Guid operationId) =>
        operations.Get(operationId) is { } entry ? ObserveOriginal(entry) : null;
}

using RelaxKonOS.Protocol.ApplicationDeployments;

namespace RelaxKonOS.Server.ApplicationDeployments;

internal sealed record DefinitionWrite(string ActorReference, string KeyReference, string Kind, string RequestReference);

/// <summary>The application snapshot never contains secret bodies. An install is only accepted
/// once its deployment operation is identified.</summary>
internal sealed record DefinitionReceipt(DefinitionWrite Write, ApplicationDto Application, DeploymentOperationDto? Installation)
{
    internal bool Valid() =>
        Write is not null && ApplicationDeploymentValidation.IsValidReference(Write.ActorReference, 64)
        && ApplicationDeploymentValidation.IsValidReference(Write.KeyReference, 64)
        && ApplicationDeploymentValidation.IsValidReference(Write.RequestReference, 64)
        && Write.Kind is "create" or "update" or "install" or "restore" or "rebind"
        && Application is { Id: var id, Configuration: not null } && id != Guid.Empty
        && Application.UpdatedAt != default && Enum.IsDefined(Application.ActualState)
        && Application.Configuration.All(field => field is not null &&
            (!field.IsSecret || field.Value is null && field.SecretVersion is > 0))
        && (Write.Kind != "install" ? Installation is null :
            Application.CatalogTemplateId is { Length: > 0 } && Application.CatalogTemplateVersion is { Length: > 0 }
            && (Installation is null || Installation.OperationId != Guid.Empty && Installation.ApplicationId == id
                && Installation.Kind == DeploymentOperationKind.Deploy && Installation.RequestedByReference == Write.ActorReference));
}

/// <summary>Serialize admission. The catalog commits the definition and its replay snapshot together,
/// before any asynchronous Engine read. A later observation can refine the saved runtime state.</summary>
internal sealed class ApplicationDeploymentDefinitionMutationStore(ApplicationDeploymentCatalogStore catalog)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public Task<ApplicationDto> ExecuteAsync(string actor, string key, string kind, string requestReference,
        Func<Task> requireControl, Func<DefinitionWrite, Task<ApplicationDto>> action, CancellationToken ct) =>
        RunAsync(actor, key, kind, requestReference, requireControl, action, receipt => receipt.Application, ct);

    public Task<CatalogApplicationInstallDto> InstallAsync(string actor, string key, string requestReference,
        Func<Task> requireControl, Func<DefinitionWrite, Task<CatalogApplicationInstallDto>> action,
        Func<ApplicationDto, DeploymentOperationDto> findOriginal, CancellationToken ct) =>
        RunAsync(actor, key, "install", requestReference, requireControl, action, receipt =>
        {
            var app = receipt.Application;
            var operation = receipt.Installation ?? findOriginal(app);
            if (receipt.Installation is null) catalog.CompleteReceipt(receipt.Write, app, operation);
            return new CatalogApplicationInstallDto(app, operation, app.CatalogTemplateId!, app.CatalogTemplateVersion!);
        }, ct);

    private async Task<T> RunAsync<T>(string actor, string key, string kind, string requestReference,
        Func<Task> requireControl, Func<DefinitionWrite, Task<T>> action, Func<DefinitionReceipt, T> replay, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128 || key.Any(character => character < 33 || character > 126))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.IdempotencyRequired, 400);
        await _gate.WaitAsync(ct);
        try
        {
            await requireControl();
            ct.ThrowIfCancellationRequested();
            var actorReference = ApplicationDeploymentValidation.Reference(actor);
            var write = new DefinitionWrite(actorReference, ApplicationDeploymentValidation.Reference(actorReference + "\n" + key),
                kind, requestReference);
            if (catalog.FindReceipt(write) is { } prior) return replay(prior);

            var response = await action(write);
            switch (response)
            {
                case ApplicationDto app: catalog.CompleteReceipt(write, app, null); break;
                case CatalogApplicationInstallDto install: catalog.CompleteReceipt(write, install.Application, install.Operation); break;
                default: throw new InvalidOperationException("Unsupported definition receipt.");
            }
            return response;
        }
        finally { _gate.Release(); }
    }
}

using System.Text.Json;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.BackupRecovery;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.BackupRecovery;

/// <summary>Rebuilds a missing catalog entry only for the exact live container covered by a
/// subject-bound descriptor. Neither export nor restore sends commands to Docker.</summary>
internal sealed class DeploymentCatalogRecovery(ApplicationDeploymentCatalogStore catalog,
    ApplicationDeploymentOperationStore operations, ApplicationDeploymentRuntime runtime)
{
    private sealed record Descriptor(ApplicationRecord Application, RevisionRecord[] Revisions);
    private static string Domain(Guid id) => $"application-deployments.descriptor.{id:D}";

    public async Task<DeploymentDescriptorBackup> ExportAsync(Guid id, BusinessRecovery scope, CancellationToken ct)
    {
        var (app, revisions) = catalog.ReadBackupSnapshot(id);
        var descriptor = new Descriptor(app, revisions);
        await VerifyAsync(id, descriptor, ct);
        if (catalog.Find(id) != app) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DefinitionConflict);
        var data = EncryptedBusinessStateVault.Encode(EncryptedBusinessStateVault.Export(
            Domain(id), scope.HostId, scope.SubjectId, 0, scope.Key, descriptor));
        if (data.Length > DeploymentDescriptorBackup.MaximumBytes)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 413);
        return new(data);
    }

    public async Task<ApplicationDto> RestoreAsync(Guid id, byte[] data, string actor, BusinessRecovery scope, CancellationToken ct)
    {
        StateRestoreResult<Descriptor> result;
        try
        {
            result = EncryptedBusinessStateVault.Restore<Descriptor>(EncryptedBusinessStateVault.Decode(data),
                Domain(id), scope.HostId, scope.SubjectId, 0, scope.Key);
        }
        catch (JsonException) { throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupCorrupt); }
        if (result.Outcome == StateRestoreOutcome.KeyUnavailable)
            throw new BackupRecoveryException(BackupRecoveryProblemCodes.RecoveryKeyUnavailable);
        if (result.Outcome != StateRestoreOutcome.Restored || result.Value is not { } descriptor)
            throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupCorrupt);
        var (container, current) = await VerifyAsync(id, descriptor, ct);
        var app = descriptor.Application with
        {
            OwnerReference = ApplicationDeploymentValidation.Reference(actor),
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        ct.ThrowIfCancellationRequested();
        catalog.RestoreDescriptor(app, descriptor.Revisions);
        return ApplicationDeploymentMapper.Describe(app, current, container, true, true, secrets: null);
    }

    private async Task<(Protocol.Docker.DockerContainerDto Container, RevisionRecord Current)> VerifyAsync(
        Guid id, Descriptor descriptor, CancellationToken ct)
    {
        // No key material, external routes, volumes, catalog ownership or staging paths are imported.
        var app = descriptor.Application;
        var revisions = descriptor.Revisions;
        if (app is null || app.Id != id || app.CurrentRevisionId is null || app.ContainerId is not { Length: 64 }
            || app.ContainerName != ApplicationDeploymentValidation.ContainerName(id)
            || app.SourceKind != ApplicationSourceKind.Image || app.ManagedCompose || app.CatalogTemplateId is not null
            || app.SiteId is not null || app.SiteInstanceId is not null || app.Domain is not null
            || app.Volumes is not { Length: 0 } || !Portable(app.Configuration)
            || app.DesiredState is not (ApplicationDesiredState.Stopped or ApplicationDesiredState.Running)
            || revisions is not { Length: > 0 } || revisions.Any(r => r is null || r.ApplicationId != id
                || r.SourceKind != ApplicationSourceKind.Image || r.CatalogTemplateId is not null || r.GitBuildId is not null
                || r.SiteId is not null || r.Volumes is not { Length: 0 } || !Portable(r.Configuration)
                || r.ImageId is not { Length: 71 } || !r.ImageId.StartsWith("sha256:", StringComparison.Ordinal)
                || !r.ImageId[7..].All(char.IsAsciiHexDigitLower)))
            throw new BackupRecoveryException(BackupRecoveryProblemCodes.RestoreNotAdmissible);
        var current = revisions.FirstOrDefault(r => r.Id == app.CurrentRevisionId)
            ?? throw new BackupRecoveryException(BackupRecoveryProblemCodes.BackupCorrupt);
        if (operations.Read().Any(e => e.Operation.ApplicationId == id && ApplicationDeploymentOperationStore.BlocksMutation(e.Operation)))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
        var container = await runtime.FindBoundContainerAsync(app, ct)
            ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftContainerMissing);
        var matches = await runtime.FindApplicationContainersAsync(id, ct);
        if (matches.Count != 1 || matches[0].Id != container.Id)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
        var details = await runtime.InspectAsync(container.Id, ct);
        if (details is null || details.Id != container.Id || details.Name != app.ContainerName || details.ImageId != current.ImageId
            || details.Mounts.Count != 0 || details.State is not ("running" or "exited" or "created"))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftUnownedResource);
        return (container with { State = details.State }, current);

        static bool Portable(ApplicationConfigRecord[]? entries) => entries is not null
            && entries.All(e => e is { IsSecret: false, SecretVersion: 0 });
    }
}

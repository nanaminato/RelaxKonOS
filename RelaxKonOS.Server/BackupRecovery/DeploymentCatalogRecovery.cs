using System.Text.Json;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.BackupRecovery;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Docker;

namespace RelaxKonOS.Server.BackupRecovery;

/// <summary>Rebuilds a missing catalog entry only for the exact live container covered by a
/// subject-bound descriptor. Docker access is inspection only.</summary>
internal sealed class DeploymentCatalogRecovery(ApplicationDeploymentCatalogStore catalog,
    ApplicationDeploymentOperationStore operations, ApplicationDeploymentRuntime runtime, ApplicationDeploymentSecretStore secrets)
{
    private sealed record Descriptor(ApplicationRecord Application, RevisionRecord[] Revisions, string VolumeReference);
    private static string Domain(Guid id) => $"application-deployments.descriptor.{id:D}";

    public async Task<DeploymentDescriptorBackup> ExportAsync(Guid id, BusinessRecovery scope, CancellationToken ct)
    {
        var (app, revisions) = catalog.ReadBackupSnapshot(id);
        var (_, _, volumes) = await VerifyAsync(id, app, revisions, ct);
        var descriptor = new Descriptor(app, revisions, volumes);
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
        var (container, current, volumes) = await VerifyAsync(id, descriptor.Application, descriptor.Revisions, ct);
        if (volumes != descriptor.VolumeReference)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftUnownedResource);
        var app = descriptor.Application with
        {
            OwnerReference = ApplicationDeploymentValidation.Reference(actor),
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        ct.ThrowIfCancellationRequested();
        catalog.RestoreDescriptor(app, descriptor.Revisions);
        return ApplicationDeploymentMapper.Describe(app, current, container, true, true, secrets: null);
    }

    private async Task<(Protocol.Docker.DockerContainerDto Container, RevisionRecord Current, string Volumes)> VerifyAsync(
        Guid id, ApplicationRecord app, RevisionRecord[] revisions, CancellationToken ct)
    {
        // The descriptor can rebind existing mounts but never imports volume data, keys or external routes.
        if (app is null || app.Id != id || app.CurrentRevisionId is null || app.ContainerId is not { Length: 64 }
            || app.ContainerName != ApplicationDeploymentValidation.ContainerName(id)
            || app.SourceKind != ApplicationSourceKind.Image || app.ManagedCompose || app.CatalogTemplateId is not null
            || app.SiteId is not null || app.SiteInstanceId is not null || app.Domain is not null
            || !ValidVolumes(app.Volumes) || !Portable(app.Configuration)
            || app.DesiredState is not (ApplicationDesiredState.Stopped or ApplicationDesiredState.Running)
            || revisions is not { Length: > 0 } || revisions.Any(r => r is null || r.ApplicationId != id
                || r.SourceKind != ApplicationSourceKind.Image || r.CatalogTemplateId is not null || r.GitBuildId is not null
                || r.SiteId is not null || !ValidVolumes(r.Volumes) || !Portable(r.Configuration)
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
        var evidence = secrets.CheckRecovery(id, current.Id, current.Configuration,
            revisions.SelectMany(r => r.Configuration).Concat(app.Configuration));
        var bind = evidence?.Source is { } source ? new DockerDeploymentSecretMount(source,
            ApplicationDeploymentService.SecretsMountPath, [.. current.Configuration.Where(e => e.IsSecret).Select(e => e.Name)]) : null;
        var details = await runtime.InspectAsync(container.Id, ct);
        if (details is null || details.Id != container.Id || details.Name != app.ContainerName || details.ImageId != current.ImageId
            || details.Mounts.Count != current.Volumes.Length + (bind is null ? 0 : 1) || details.State is not ("running" or "exited" or "created"))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftUnownedResource);
        IReadOnlyList<DockerDeploymentMount> mounts;
        try { mounts = await runtime.InspectDeploymentMountsAsync(container.Id, bind, ct); }
        catch (DockerReadException)
        {
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftUnownedResource);
        }
        var reference = VolumeReference(id, container.Id, current.Volumes, revisions.Select(r => r.Volumes).Append(app.Volumes), mounts);
        if (evidence is not null)
            reference = ApplicationDeploymentValidation.Reference(reference + ":" + evidence.Reference);
        return (container with { State = details.State }, current, reference);

        static bool ValidVolumes(ApplicationVolumeRecord[]? items) => items is not null && items.All(v => v is not null)
            && ApplicationDeploymentValidation.IsValidVolumes(items)
            && items.Select(v => v.ContainerPath).Distinct(StringComparer.Ordinal).Count() == items.Length;

        static bool Portable(ApplicationConfigRecord[]? entries) => entries is not null
            && entries.All(e => e is not null && (e.IsSecret || e.SecretVersion == 0))
            && ApplicationDeploymentValidation.IsValidConfiguration(entries)
            && entries.Select(e => e.Name).Distinct(StringComparer.Ordinal).Count() == entries.Length;
    }

    internal static string VolumeReference(Guid id, string containerId, ApplicationVolumeRecord[] current,
        IEnumerable<ApplicationVolumeRecord[]> definitions, IReadOnlyList<DockerDeploymentMount> mounts)
    {
        // Every volume usable by a later rollback must still be pinned by this very container.
        var names = current.Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        if (definitions.Any(volumes => volumes.Any(v => !names.Contains(v.Name))))
            throw new BackupRecoveryException(BackupRecoveryProblemCodes.RestoreNotAdmissible);
        if (current.Length != mounts.Count || mounts.Select(m => m.Name).Distinct(StringComparer.Ordinal).Count() != mounts.Count
            || mounts.Select(m => m.Destination).Distinct(StringComparer.Ordinal).Count() != mounts.Count)
            throw Drift();

        foreach (var volume in current)
        {
            var name = ApplicationDeploymentValidation.VolumeName(id, volume.Name);
            var mount = mounts.SingleOrDefault(m => m.Name == name);
            if (mount is null || mount.Destination != volume.ContainerPath || mount.ReadOnly != volume.ReadOnly
                || !ApplicationDeploymentValidation.IsOwnedBy(mount.Labels, id)
                || ApplicationDeploymentValidation.Label(mount.Labels, ApplicationDeploymentValidation.RoleLabel)
                    != ApplicationDeploymentValidation.RoleVolume)
                throw Drift();
            if (mount.ContainerIds is not [var owner] || owner != containerId)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
        }

        var identity = mounts.OrderBy(m => m.Name, StringComparer.Ordinal).Select(m => new
        {
            m.Name, m.CreatedAt, m.Destination, m.ReadOnly, Labels = m.Labels.OrderBy(p => p.Key, StringComparer.Ordinal)
        });
        return ApplicationDeploymentValidation.Reference(JsonSerializer.Serialize(identity));

        static ApplicationDeploymentException Drift() => new(ApplicationDeploymentProblemCodes.DriftUnownedResource);
    }
}

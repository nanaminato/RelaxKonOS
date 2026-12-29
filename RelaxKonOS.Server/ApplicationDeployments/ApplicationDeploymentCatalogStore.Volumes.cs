using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.ApplicationDeployments;

namespace RelaxKonOS.Server.ApplicationDeployments;

internal sealed record DeploymentVolumeBinding(Guid ApplicationId, string Key, string Identity)
{
    internal string Name => ApplicationDeploymentValidation.VolumeName(ApplicationId, Key);
    internal bool Valid => ApplicationId != Guid.Empty && ApplicationDeploymentValidation.IsValidVolumeName(Key)
        && ApplicationDeploymentValidation.IsValidReference(Identity, 64);
}

internal sealed partial class ApplicationDeploymentSecretStore
{
    private IDataProtector VolumeProtector(DeploymentVolumeBinding binding) =>
        _publication.CreateProtector("RetainedVolume.v1").CreateProtector($"{binding.ApplicationId:N}/{binding.Key}");

    internal string ProtectVolume(DeploymentVolumeBinding binding) => VolumeProtector(binding).Protect(binding.Identity);

    internal bool AuthenticVolume(DeploymentVolumeBinding binding, string proof)
    {
        try { return binding.Valid && VolumeProtector(binding).Unprotect(proof) == binding.Identity; }
        catch (Exception error) when (error is CryptographicException or FormatException) { return false; }
    }
}

internal sealed partial class ApplicationDeploymentCatalogStore
{
    private sealed record RetainedVolume(DeploymentVolumeBinding Binding, string Proof);

    private bool ValidRetainedVolumes()
    {
        if (_ledger.Volumes is not { } records) return true;
        var ids = _ledger.Applications.Where(a => a.CatalogTemplateId != null && !a.ManagedCompose)
            .Select(a => a.Id).Concat((_ledger.Removals ?? []).Select(r => r.Receipt.ApplicationId)).ToHashSet();
        return records.Length > 0 && records.All(r => r is { Binding.Valid: true, Proof.Length: > 0 and <= 2048 }
            && ids.Contains(r.Binding.ApplicationId))
            && records.Select(r => r.Binding.Name).Distinct(StringComparer.Ordinal).Count() == records.Length;
    }

    // A volume name or a matching label on an unattached volume cannot create a claim.
    // Record evidence while the original, fully identified container still holds the volume.
    internal void RememberVolumes(ApplicationRecord expected, IReadOnlyList<DeploymentVolumeBinding> bindings,
        ApplicationDeploymentSecretStore secrets)
    {
        if (bindings.Count == 0) return;
        lock (_gate)
        {
            EnsureAvailable();
            if (expected is not { ContainerId.Length: 64, CurrentRevisionId: { } revision, CatalogTemplateId: not null,
                    ManagedCompose: false } || Find(expected.Id) != expected ||
                FindRevision(revision) is not { } current || current.ApplicationId != expected.Id ||
                !bindings.Select(b => b.Key).Order().SequenceEqual(current.Volumes.Select(v => v.Name).Order()))
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
            var records = (_ledger.Volumes ?? []).ToList();
            foreach (var binding in bindings)
            {
                if (!binding.Valid || binding.ApplicationId != expected.Id) throw new InvalidDataException();
                var prior = records.SingleOrDefault(r => r.Binding.Name == binding.Name);
                if (prior == null) records.Add(new(binding, secrets.ProtectVolume(binding)));
                else if (prior.Binding != binding || !secrets.AuthenticVolume(binding, prior.Proof))
                    throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftUnownedResource);
            }
            if (records.Count != _ledger.Volumes?.Length) Commit(_ledger with { Volumes = [.. records] });
        }
    }
}

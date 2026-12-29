using System.Security.Cryptography;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Stateless;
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
    private sealed record RetainedVolume(DeploymentVolumeBinding Binding, string Proof, RetainedVolumeReceipt[] Attempts);

    internal sealed record SelectedVolume(DeploymentVolumeBinding Binding, string InstancePlan, string? PreviousPlan);

    private bool ValidRetainedVolumes()
    {
        if (_ledger.Volumes is not { } records) return true;
        var ids = _ledger.Applications.Where(a => a.CatalogTemplateId != null && !a.ManagedCompose)
            .Select(a => a.Id).Concat((_ledger.Removals ?? []).Select(r => r.Receipt.ApplicationId)).ToHashSet();
        var plans = new HashSet<string>(StringComparer.Ordinal);
        return records.Length > 0 && records.All(r => r is { Binding.Valid: true, Proof.Length: > 0 and <= 2048, Attempts: not null }
            && ids.Contains(r.Binding.ApplicationId)
            && (r.Attempts.Length == 0 || _ledger.Removals?.Any(m => m.Receipt.ApplicationId == r.Binding.ApplicationId) == true)
            && r.Attempts.All(a => a != null && a.ApplicationId == r.Binding.ApplicationId && a.Key == r.Binding.Key
                && BrowserApiRoutes.IsRemovalPlanId(a.PlanId) && plans.Add(a.PlanId)
                && a.RecordedAt != default && Enum.IsDefined(a.Outcome))
            && r.Attempts.Skip(1).All(a => a.Outcome == RetainedVolumeOutcome.Rejected))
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
                if (prior == null) records.Add(new(binding, secrets.ProtectVolume(binding), []));
                else if (prior.Binding != binding || !secrets.AuthenticVolume(binding, prior.Proof))
                    throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftUnownedResource);
            }
            if (records.Count != _ledger.Volumes?.Length) Commit(_ledger with { Volumes = [.. records] });
        }
    }

    private IEnumerable<(RetainedVolume Volume, CatalogRemovalReceipt Removal)> Retired(BusinessRemovalScope scope)
    {
        EnsureAvailable();
        return from volume in _ledger.Volumes ?? []
               join removal in _ledger.Removals ?? [] on volume.Binding.ApplicationId equals removal.Receipt.ApplicationId
               where removal.User == scope.UserId && removal.Workspace == scope.WorkspaceId
               select (volume, removal.Receipt);
    }

    internal RetainedVolumeDto[] RetainedVolumes(BusinessRemovalScope scope)
    {
        lock (_gate)
        {
            return [.. Retired(scope).Select(r => new RetainedVolumeDto(r.Volume.Binding.ApplicationId,
                r.Volume.Binding.Key, r.Volume.Binding.Name, r.Removal.PlanId, r.Removal.CommittedAt,
                r.Volume.Attempts.FirstOrDefault())).OrderByDescending(r => r.RetiredAt).ThenBy(r => r.Key, StringComparer.Ordinal)];
        }
    }

    internal RetainedVolumeReceipt? VolumeReceipt(Guid id, string key, string plan, BusinessRemovalScope scope)
    {
        lock (_gate)
        {
            return Retired(scope).Where(r => r.Volume.Binding.ApplicationId == id && r.Volume.Binding.Key == key)
                .SelectMany(r => r.Volume.Attempts).SingleOrDefault(a => a.PlanId == plan);
        }
    }

    private static ApplicationDeploymentException VolumeConflict() =>
        new(ApplicationDeploymentProblemCodes.ResourceConflict);

    internal SelectedVolume SelectVolume(Guid id, string key, BusinessRemovalScope scope,
        ApplicationDeploymentSecretStore secrets)
    {
        lock (_gate)
        {
            var (volume, removal) = Retired(scope).SingleOrDefault(r =>
                r.Volume.Binding.ApplicationId == id && r.Volume.Binding.Key == key);
            if (volume == null || volume.Attempts.FirstOrDefault()?.Outcome is
                    RetainedVolumeOutcome.Removed or RetainedVolumeOutcome.Unverified ||
                !secrets.AuthenticVolume(volume.Binding, volume.Proof)) throw VolumeConflict();
            return new(volume.Binding, removal.PlanId, volume.Attempts.FirstOrDefault()?.PlanId);
        }
    }

    // Commit uncertainty before contacting Docker. Only an acknowledged refusal
    // permits a new plan. Neither a missing volume nor a restart proves success.
    internal RetainedVolumeReceipt BeginVolumeRemoval(SelectedVolume selection, string plan,
        BusinessRemovalScope scope, ApplicationDeploymentSecretStore secrets)
    {
        lock (_gate)
        {
            var binding = selection.Binding;
            if (SelectVolume(binding.ApplicationId, binding.Key, scope, secrets) != selection ||
                !BrowserApiRoutes.IsRemovalPlanId(plan) || _ledger.Volumes!.Any(v => v.Attempts.Any(a => a.PlanId == plan)))
                throw VolumeConflict();
            var receipt = new RetainedVolumeReceipt(plan, binding.ApplicationId, binding.Key,
                RetainedVolumeOutcome.Unverified, DateTimeOffset.UtcNow);
            WriteVolume(binding, v => v with { Attempts = [receipt, .. v.Attempts] });
            return receipt;
        }
    }

    internal RetainedVolumeReceipt FinishVolumeRemoval(DeploymentVolumeBinding binding,
        RetainedVolumeReceipt pending, RetainedVolumeOutcome outcome)
    {
        lock (_gate)
        {
            EnsureAvailable();
            if (outcome is not (RetainedVolumeOutcome.Rejected or RetainedVolumeOutcome.Removed)
                || pending.Outcome != RetainedVolumeOutcome.Unverified ||
                _ledger.Volumes?.SingleOrDefault(v => v.Binding == binding)?.Attempts.FirstOrDefault() != pending)
                throw VolumeConflict();
            var receipt = pending with { Outcome = outcome, RecordedAt = DateTimeOffset.UtcNow };
            WriteVolume(binding, v => v with { Attempts = [receipt, .. v.Attempts.Skip(1)] });
            return receipt;
        }
    }

    private void WriteVolume(DeploymentVolumeBinding binding, Func<RetainedVolume, RetainedVolume> change)
    {
        var files = new PinnedDirectoryReader([Path.GetDirectoryName(_path)!]);
        if (_fileStamp == null || files.Digest(_path, _fileStamp) != Stamp(_ledger)) throw VolumeConflict();
        Commit(_ledger with { Volumes = [.. _ledger.Volumes!.Select(v => v.Binding == binding ? change(v) : v)] });
    }
}

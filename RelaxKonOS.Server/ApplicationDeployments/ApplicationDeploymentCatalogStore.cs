using System.Text.Json;
using RelaxKonOS.Server.Stateless;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.ApplicationDeployments;

namespace RelaxKonOS.Server.ApplicationDeployments;

/// <summary>
/// Durable, secret-free catalog of applications and their immutable published revisions.
/// One atomic JSON file, fail-closed: an unreadable or invalid file blocks every mutation rather
/// than silently replacing operator state with an empty catalog.
/// </summary>
internal sealed partial class ApplicationDeploymentCatalogStore
{
    private readonly object _gate = new();
    private readonly string _path;
    private readonly int _maximumRevisions;
    private const int MaximumReceipts = 500;
    private Ledger _ledger = new([], [], []);
    private bool _unavailable;
    private string? _fileStamp;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public ApplicationDeploymentCatalogStore(IHostEnvironment environment, ApplicationDeploymentOptions options)
    {
        var root = ApplicationDeploymentSecretStore.CatalogRoot(environment, options);
        _path = Path.Combine(root, "catalog.json");
        _maximumRevisions = Math.Max(2, options.MaximumRevisionsPerApplication);
        try
        {
            var loaded = Files.PinnedJsonLedger.Read<Ledger>(_path, Json, out _fileStamp);
            if (loaded is null) return;
            _ledger = loaded;
            if (_ledger.Applications is null || _ledger.Revisions is null
                || _ledger.Deletions is { } pending && (pending.Length == 0
                    || pending.Any(d => d is null || d.OperationId == Guid.Empty || d.ApplicationId == Guid.Empty
                        || string.IsNullOrEmpty(d.Proof) || _ledger.Applications.Any(a => a.Id == d.ApplicationId))
                    || pending.Select(d => d.OperationId).Distinct().Count() != pending.Length
                    || pending.Select(d => d.ApplicationId).Distinct().Count() != pending.Length)
                || _ledger.Receipts is null || _ledger.Receipts.Length > MaximumReceipts
                || _ledger.Receipts.Any(r => r is null || !r.Valid())
                || _ledger.Receipts.Select(r => r.Write.KeyReference).Distinct(StringComparer.Ordinal).Count() != _ledger.Receipts.Length
                || !ValidRemovals() || !ValidRetainedVolumes()
                || _ledger.Applications.Select(x => x.Id).Distinct().Count() != _ledger.Applications.Length
                || _ledger.Applications.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() != _ledger.Applications.Length
                || _ledger.Applications.Any(x => !Valid(x))
                || _ledger.Revisions.Any(x => !Valid(x, _ledger.Applications))
                || _ledger.Revisions.Select(x => x.Id).Distinct().Count() != _ledger.Revisions.Length
                || _ledger.Revisions.GroupBy(x => x.ApplicationId).Any(group => group.Select(x => x.Number).Distinct().Count() != group.Count()))
                throw new JsonException();
        }
        catch { _unavailable = true; }
    }

    public ApplicationRecord[] ReadApplications()
    {
        lock (_gate) { EnsureAvailable(); return [.. _ledger.Applications]; }
    }

    public RevisionRecord[] ReadRevisions(Guid applicationId)
    {
        lock (_gate)
        {
            EnsureAvailable();
            return [.. _ledger.Revisions.Where(x => x.ApplicationId == applicationId).OrderByDescending(x => x.Number)];
        }
    }

    /// <summary>Reads an application definition and every retained revision under one catalog lock.</summary>
    public (ApplicationRecord Application, RevisionRecord[] Revisions) ReadBackupSnapshot(Guid applicationId)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var application = _ledger.Applications.FirstOrDefault(x => x.Id == applicationId)
                ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ApplicationNotFound, 404);
            return (application, [.. _ledger.Revisions.Where(x => x.ApplicationId == applicationId).OrderByDescending(x => x.Number)]);
        }
    }

    public ApplicationRecord? Find(Guid applicationId) => ReadApplications().FirstOrDefault(x => x.Id == applicationId);
    public ApplicationRecord? FindByName(string name) => ReadApplications().FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.Ordinal));
    public RevisionRecord? FindRevision(Guid revisionId) => ReadRevisionsAll().FirstOrDefault(x => x.Id == revisionId);

    public RevisionRecord[] ReadRevisionsAll()
    {
        lock (_gate) { EnsureAvailable(); return [.. _ledger.Revisions]; }
    }

    internal static bool ConflictsWithBinding(ApplicationRecord existing, ApplicationRecord restored)
    {
        if (existing.Id == restored.Id) return false;
        bool Occupied(string? instance, string site, int? port) =>
            port is not null && existing.HostPort == port
            || existing.SiteId == site && (existing.SiteInstanceId is null || instance is null || existing.SiteInstanceId == instance)
            || existing.PublishedRoute is { } prior && (prior.Port == port
                || prior.SiteId == site && (instance is null || prior.InstanceId == instance));
        return restored.SiteId is { } draft && Occupied(restored.SiteInstanceId, draft, restored.HostPort)
            || restored.PublishedRoute is { } active && Occupied(active.InstanceId, active.SiteId, active.Port);
    }

    // Publishing a website does not activate a deployment draft. Verify the active port and
    // the last published site independently of the editable definition.
    internal bool CanPublishWebsite(ApplicationRecord target)
    {
        lock (_gate)
        {
            EnsureAvailable();
            if (!_ledger.Applications.Contains(target)) return false;
            if (target.PublishedRoute is { } route && (route.DetachVersion is not null
                || route.InstanceId != target.SiteInstanceId || route.SiteId != target.SiteId || route.Port != target.HostPort))
                return false;
            return target.CurrentRevisionId is null || _ledger.Revisions.Any(r => r.ApplicationId == target.Id
                && r.Id == target.CurrentRevisionId && r.HostPort == target.HostPort && r.ContainerPort == target.ContainerPort
                && r.BindAddress == target.BindAddress);
        }
    }

    internal void RestoreDescriptor(ApplicationRecord application, RevisionRecord[] revisions, DefinitionWrite write)
    {
        lock (_gate)
        {
            EnsureAvailable();
            if (_ledger.Applications.Any(a => a.Id == application.Id || a.Name == application.Name
                    || a.ContainerId == application.ContainerId || a.ContainerName == application.ContainerName
                    || ConflictsWithBinding(a, application))
                || _ledger.Revisions.Any(existing => revisions.Any(r => r.Id == existing.Id)))
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DefinitionConflict);
            if (revisions.Length > _maximumRevisions || !Valid(application)
                || revisions.Any(r => !Valid(r, [application]))
                || revisions.Select(r => r.Number).Distinct().Count() != revisions.Length
                || revisions.Select(r => r.Id).Distinct().Count() != revisions.Length
                || !revisions.Any(r => r.Id == application.CurrentRevisionId))
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest);
            CommitDefinition(_ledger with { Applications = [.. _ledger.Applications, application],
                Revisions = [.. _ledger.Revisions, .. revisions] }, application, write);
        }
    }

    public ApplicationRecord Create(ApplicationRecord application, DefinitionWrite? write = null, ApplicationDeploymentSecretStore? secrets = null)
    {
        lock (_gate)
        {
            EnsureAvailable();
            if (_ledger.Applications.Any(x => string.Equals(x.Name, application.Name, StringComparison.Ordinal)))
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.NameConflict);
            if (!Valid(application)) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
            CommitDefinition(_ledger with { Applications = [.. _ledger.Applications, application] }, application, write, secrets);
            return application;
        }
    }

    /// <summary>Serializes the definition check with operation reservation, without changing intent.</summary>
    public T WithApplication<T>(Guid applicationId, Func<ApplicationRecord, T> read)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var application = _ledger.Applications.FirstOrDefault(x => x.Id == applicationId)
                ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ApplicationNotFound, 404);
            return read(application);
        }
    }

    public ApplicationRecord Update(Guid applicationId, Func<ApplicationRecord, ApplicationRecord> update, DefinitionWrite? write = null,
        ApplicationDeploymentSecretStore? secrets = null)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var before = _ledger.Applications.FirstOrDefault(x => x.Id == applicationId)
                ?? throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ApplicationNotFound, 404);
            var after = update(before);
            if (!Valid(after)) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 500);
            if (before == after && write is null) return before;
            if (_ledger.Applications.Any(x => x.Id != applicationId && string.Equals(x.Name, after.Name, StringComparison.Ordinal)))
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.NameConflict);
            CommitDefinition(_ledger with { Applications = [.. _ledger.Applications.Select(x => x.Id == applicationId ? after : x)] },
                after, write, secrets);
            return after;
        }
    }

    // A delete may outlive the worker. Keep the decision until the operation ledger is terminal.
    internal sealed record Deletion(Guid ApplicationId, Guid OperationId, string Proof);

    internal void CommitDeletion(Deletion deletion, ApplicationDeploymentSecretStore secrets, BusinessRemovalScope scope, bool purge)
    {
        if (!Monitor.IsEntered(_gate)) throw new InvalidOperationException();
        // Keep the durable retirement decision after the short-lived crash-recovery proof is acknowledged.
        // Retire definition keys with the snapshots so replay cannot disclose deleted configuration.
        var receipt = new CatalogRemovalReceipt($"uplan-{deletion.OperationId:N}", deletion.ApplicationId, DateTimeOffset.UtcNow);
        var next = WithoutInstance(_ledger, receipt, scope);
        if (purge && next.Volumes != null)
        {
            var remaining = next.Volumes.Where(v => v.Binding.ApplicationId != deletion.ApplicationId).ToArray();
            next = next with { Volumes = remaining.Length == 0 ? null : remaining };
        }
        CommitChange(next with { Deletions = [.. _ledger.Deletions ?? [], deletion] }, secrets);
    }

    internal Deletion? PendingDeletion(Guid operationId)
    {
        lock (_gate)
        {
            EnsureAvailable();
            return _ledger.Deletions?.SingleOrDefault(d => d.OperationId == operationId);
        }
    }

    internal void AcknowledgeDeletions(IEnumerable<DeploymentOperationDto> operations)
    {
        lock (_gate)
        {
            if (_ledger.Deletions is not { } pending) return;
            EnsureAvailable();
            var completed = operations.Where(o => o.Kind == DeploymentOperationKind.Delete && o.State == DeploymentOperationState.Succeeded)
                .Select(o => (o.OperationId, o.ApplicationId)).ToHashSet();
            var retained = pending.Where(d => !completed.Contains((d.OperationId, d.ApplicationId))).ToArray();
            if (retained.Length != pending.Length) Commit(_ledger with { Deletions = retained.Length == 0 ? null : retained });
        }
    }

    /// <summary>
    /// Persists a candidate revision without touching the current-revision marker. A deployment is
    /// only marked current after its instance has passed readiness and been activated, so a failed
    /// deployment can never be reported as the running version.
    /// </summary>
    public RevisionRecord AddRevision(RevisionRecord revision, out Guid? evictedRevisionId)
    {
        lock (_gate)
        {
            EnsureAvailable();
            if (_ledger.Revisions.Any(x => x.Id == revision.Id)) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 500);
            var number = _ledger.Revisions.Where(x => x.ApplicationId == revision.ApplicationId).Select(x => x.Number).DefaultIfEmpty(0).Max() + 1;
            var published = revision with { Number = number };
            // The number is assigned here, so validation happens on the record that will be stored
            // rather than on the caller's zero-numbered candidate.
            if (!Valid(published, _ledger.Applications)) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 500);
            var revisions = _ledger.Revisions.ToList();
            revisions.Add(published);

            // The current revision is retained even when it falls outside the retention window, so a
            // rollback target always exists.
            var current = _ledger.Applications.First(x => x.Id == revision.ApplicationId).CurrentRevisionId;
            var evicted = revisions
                .Where(x => x.ApplicationId == revision.ApplicationId && x.Id != published.Id && x.Id != current)
                .OrderByDescending(x => x.Number)
                .Skip(Math.Max(0, _maximumRevisions - 1))
                .ToArray();
            evictedRevisionId = evicted.FirstOrDefault()?.Id;
            var retained = revisions.Where(x => evicted.All(y => y.Id != x.Id)).ToArray();
            Commit(_ledger with { Revisions = retained });
            return published;
        }
    }

    /// <summary>Marks a published revision as the running version after a successful activation.</summary>
    public ApplicationRecord Activate(Guid applicationId, Guid revisionId, DateTimeOffset deployedAt,
        (string Name, string Id)? runtimeBinding = null, Protocol.WebServers.WebServerSiteDto? publishedSite = null,
        ApplicationRecord? expected = null, string? managedComposeProof = null)
    {
        lock (_gate)
        {
            EnsureAvailable();
            var revision = _ledger.Revisions.FirstOrDefault(x => x.Id == revisionId && x.ApplicationId == applicationId);
            if (revision is null)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.RevisionNotFound, 404);
            var binding = publishedSite is null ? null : DeploymentSiteBinding.Capture(
                publishedSite.ServerId, publishedSite, revision.HostPort ?? 0);
            if (expected is not null && (Find(applicationId) != expected || binding?.SiteId != revision.SiteId
                || binding is not null && _ledger.Applications.Any(other => other.Id != applicationId
                    && other.PublishedRoute is { } existing && (existing.Port == binding.Port
                        || existing.InstanceId == binding.InstanceId && existing.SiteId == binding.SiteId))))
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DefinitionConflict);
            // Rollback can activate a site other than the one in the pending draft.
            return Update(applicationId, application => application with
            {
                PublishedRoute = expected is null ? application.PublishedRoute : binding,
                SiteInstanceId = expected is null ? application.SiteInstanceId : binding?.SiteId == application.SiteId ? binding?.InstanceId : null,
                Domain = expected is null ? application.Domain : binding?.SiteId == application.SiteId ? publishedSite?.DomainsDisplay : null,
                CurrentRevisionId = revisionId,
                ManagedComposeProof = managedComposeProof,
                RetainedEngine = null,
                CatalogTemplateId = revision.CatalogTemplateId,
                CatalogTemplateVersion = revision.CatalogTemplateVersion,
                ContainerName = runtimeBinding?.Name ?? application.ContainerName,
                ContainerId = runtimeBinding?.Id ?? application.ContainerId,
                DesiredState = ApplicationDesiredState.Running,
                LastDeployedAt = deployedAt,
                UpdatedAt = deployedAt,
            });
        }
    }

    /// <summary>Records the observed runtime binding so reconciliation can compare intent with reality.</summary>
    public ApplicationRecord BindRuntime(Guid applicationId, string? containerName, string? containerId, ApplicationDesiredState? desiredState)
        => Update(applicationId, application => application with
        {
            ContainerName = containerName ?? application.ContainerName,
            ContainerId = containerId ?? application.ContainerId,
            DesiredState = desiredState ?? application.DesiredState,
            UpdatedAt = DateTimeOffset.UtcNow,
        });

    internal ApplicationRecord MarkRetained(ApplicationRecord expected, string engine) =>
        Update(expected.Id, application => application == expected && !application.ManagedCompose &&
            application.CurrentRevisionId != null && application.CatalogTemplateId != null &&
            application.DesiredState != ApplicationDesiredState.Retained && ApplicationDeploymentValidation.IsValidReference(engine, 64)
            ? application with
            {
                ContainerName = null,
                ContainerId = null,
                DesiredState = ApplicationDesiredState.Retained,
                RetainedEngine = engine,
                UpdatedAt = DateTimeOffset.UtcNow,
            }
            : throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict));

    /// <summary>Records the optional reverse-proxy association resolved by the server.</summary>
    public ApplicationRecord BindSite(ApplicationRecord target, string instance, Protocol.WebServers.WebServerSiteDto site)
        => Update(target.Id, application =>
        {
            if (application != target || !CanPublishWebsite(application)
                || application.SiteId is not null && (application.SiteInstanceId != instance || application.SiteId != site.Id)
                || _ledger.Applications.Any(a => a.Id != target.Id && a.PublishedRoute is { } route
                    && route.InstanceId == instance && route.SiteId == site.Id))
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DefinitionConflict);
            return application with
            {
                PublishedRoute = DeploymentSiteBinding.Capture(instance, site, application.HostPort ?? 0),
                SiteInstanceId = instance,
                SiteId = site.Id,
                Domain = site.DomainsDisplay,
                UpdatedAt = DateTimeOffset.UtcNow,
            };
        });

    internal DefinitionReceipt? FindReceipt(DefinitionWrite write)
    {
        lock (_gate)
        {
            EnsureAvailable();
            if (_ledger.Removals?.Any(r => r.RetiredKeys.Contains(write.KeyReference, StringComparer.Ordinal)) == true)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.IdempotencyConflict);
            var receipt = _ledger.Receipts.FirstOrDefault(r => r.Write.KeyReference == write.KeyReference);
            if (receipt is not null && receipt.Write != write)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.IdempotencyConflict);
            return receipt;
        }
    }

    internal int[] ReceiptVersions(Guid applicationId, string name)
    {
        lock (_gate)
        {
            EnsureAvailable();
            return [.. _ledger.Receipts.Where(r => r.Application.Id == applicationId && r.Write.Kind is "create" or "update")
                .SelectMany(r => r.Application.Configuration).Where(e => e.IsSecret && e.Name == name)
                .Select(e => e.SecretVersion!.Value)];
        }
    }

    private void CommitDefinition(Ledger next, ApplicationRecord application, DefinitionWrite? write,
        ApplicationDeploymentSecretStore? secrets = null)
    {
        if (write is not null)
        {
            if (FindReceipt(write) is not null)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.IdempotencyConflict);
            var revision = next.Revisions.FirstOrDefault(r => r.Id == application.CurrentRevisionId);
            var snapshot = ApplicationDeploymentMapper.Describe(application, revision, null, false, false, secrets: null);
            var receipt = new DefinitionReceipt(write, snapshot, null);
            if (!receipt.Valid()) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
            next = next with { Receipts = [receipt, .. next.Receipts.Take(MaximumReceipts - 1)] };
        }
        if (_ledger.Deletions?.Any(d => d.ApplicationId == application.Id) == true
            || _ledger.Removals?.Any(r => r.Receipt.ApplicationId == application.Id) == true)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
        CommitChange(next, secrets);
    }

    private void CommitChange(Ledger next, ApplicationDeploymentSecretStore? secrets)
    {
        if (secrets?.HasChanges == true)
        {
            secrets.Publish(Stamp(_ledger), Stamp(next),
                ticket => Commit(_ledger with { SecretPublication = ticket }),
                ticket => Commit(next with { SecretPublication = ticket }));
        }
        Commit(next);
    }

    private static string Stamp(Ledger ledger) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(ledger, Json)));

    internal void RecoverSecrets(ApplicationDeploymentSecretStore secrets)
    {
        lock (_gate)
        {
            if (_unavailable || _ledger.SecretPublication is not { } ticket) return;
            var settled = _ledger with { SecretPublication = null };
            var root = Path.GetDirectoryName(_path)!;
            var files = new Files.PinnedDirectoryReader([root]);
            var expected = Stamp(_ledger);
            if (_fileStamp == null || files.Digest(_path, _fileStamp) != expected) throw new InvalidDataException();
            secrets.RecoverPublication(ticket, root, id => id == null ? Stamp(settled) : RetirementStamp(settled, id.Value));
            if (files.Digest(_path, _fileStamp) != expected) throw new InvalidDataException();
            Commit(settled);
        }
    }

    internal void CompleteReceipt(DefinitionWrite write, ApplicationDto observed, DeploymentOperationDto? operation)
    {
        lock (_gate)
        {
            var prior = FindReceipt(write);
            if (prior is null || prior.Application.Id != observed.Id || prior.Application.UpdatedAt != observed.UpdatedAt)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.StoreUnavailable, 503);
            // Never replace the definition or its version references with a subsequent catalog read.
            var refined = prior with
            {
                Application = prior.Application with { ActualState = observed.ActualState, DriftProblemCode = observed.DriftProblemCode },
                Installation = operation
            };
            if (refined == prior) return;
            if (!refined.Valid() || prior.Installation is not null)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.StoreUnavailable, 503);
            Commit(_ledger with { Receipts = [.. _ledger.Receipts.Select(r => r == prior ? refined : r)] });
        }
    }

    private void Commit(Ledger next)
    {
        try
        {
            _fileStamp = Files.PinnedJsonLedger.Save(_path, next, Json, _fileStamp);
            _ledger = next;
        }
        catch
        {
            _unavailable = true;
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.StoreUnavailable, 503);
        }
    }

    private void EnsureAvailable()
    {
        if (_unavailable || _ledger.SecretPublication is not null) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.StoreUnavailable, 503);
    }

    private static bool Valid(ApplicationRecord application) => application is not null
        && application.Id != Guid.Empty
        && ApplicationDeploymentValidation.IsValidName(application.Name)
        && ApplicationDeploymentValidation.IsValidReference(application.OwnerReference, 64)
        && Enum.IsDefined(application.SourceKind) && Enum.IsDefined(application.WorkloadKind)
        && Enum.IsDefined(application.DesiredState) && Enum.IsDefined(application.ReadinessLevel)
        && ApplicationDeploymentValidation.IsValidHealthPath(application.HealthCheckPath)
        && ApplicationDeploymentValidation.IsValidPort(application.ContainerPort)
        && (application.HostPort is null || ApplicationDeploymentValidation.IsValidPort(application.HostPort.Value))
        && ApplicationDeploymentValidation.IsValidBindAddress(application.BindAddress)
        && ApplicationDeploymentValidation.IsValidLimits(application.Limits)
        && ApplicationDeploymentValidation.IsValidVolumes(application.Volumes)
        && ApplicationDeploymentValidation.IsValidConfiguration(application.Configuration)
        && ValidCatalogReference(application.CatalogTemplateId, application.CatalogTemplateVersion)
        && (application.DesiredState == ApplicationDesiredState.Retained && !application.ManagedCompose
            ? application.CurrentRevisionId != null && application.CatalogTemplateId != null &&
                application.ContainerName == null && application.ContainerId == null &&
                ApplicationDeploymentValidation.IsValidReference(application.RetainedEngine, 64)
            : application.RetainedEngine == null)
        && (application.ManagedComposeProof is null ? !application.ManagedCompose || application.CurrentRevisionId is null
            : application.ManagedCompose && application.CurrentRevisionId is not null && application.ManagedComposeProof.Length is > 0 and <= 65536)
        && (!application.ManagedCompose || application.CatalogTemplateId is not null && application.SourceKind == ApplicationSourceKind.Image
            && application.BindAddress == "127.0.0.1" && application.HostPort is not null)
        && (application.SiteId is null || application.SiteId.Length <= 128 && application.SiteId.All(char.IsAsciiLetterOrDigit))
        && (application.SiteInstanceId is null || application.SiteInstanceId.Length <= 128 && application.SiteInstanceId.All(char.IsAsciiLetterOrDigit))
        && (application.PublishedRoute is null ? application.SiteInstanceId is null
            : application.PublishedRoute.Valid() && (application.SiteInstanceId is null
                || application.PublishedRoute.InstanceId == application.SiteInstanceId && application.PublishedRoute.SiteId == application.SiteId))
        && (application.Domain is null || application.Domain.Length is >= 1 and <= 253 && !application.Domain.Any(char.IsControl))
        && (application.ContainerName is null || application.ContainerName is { Length: >= 1 and <= 128 }
            && application.ContainerName.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.'))
        && application.CreatedAt != default;

    private static bool Valid(RevisionRecord revision, IReadOnlyCollection<ApplicationRecord> applications) => revision is not null
        && revision.Id != Guid.Empty
        && applications.Any(x => x.Id == revision.ApplicationId)
        && revision.Number >= 1
        && Enum.IsDefined(revision.SourceKind)
        && revision.TemplateVersion.Length is >= 1 and <= 32
        && ApplicationDeploymentValidation.IsValidReference(revision.InputReference, 64)
        && ApplicationDeploymentValidation.IsValidImageReference(revision.ImageReference)
        && (revision.ImageId is null || ApplicationDeploymentValidation.IsValidImageReference(revision.ImageId))
        && (revision.Platform is null || revision.Platform.Length <= 64 && !revision.Platform.Any(char.IsControl))
        && (revision.BaseImage is null || ApplicationDeploymentValidation.IsValidImageReference(revision.BaseImage))
        && Enum.IsDefined(revision.WorkloadKind) && Enum.IsDefined(revision.ReadinessLevel)
        && ApplicationDeploymentValidation.IsValidHealthPath(revision.HealthCheckPath)
        && revision.EntryPoint.Length is >= 1 and <= 256
        && revision.Arguments.Length <= 64 && revision.Arguments.All(x => x.Length is >= 0 and <= 4096 && !x.Any(char.IsControl))
        && ApplicationDeploymentValidation.IsValidPort(revision.ContainerPort)
        && (revision.HostPort is null || ApplicationDeploymentValidation.IsValidPort(revision.HostPort.Value))
        && ApplicationDeploymentValidation.IsValidBindAddress(revision.BindAddress)
        && ApplicationDeploymentValidation.IsValidLimits(revision.Limits)
        && ApplicationDeploymentValidation.IsValidVolumes(revision.Volumes)
        && ApplicationDeploymentValidation.IsValidConfiguration(revision.Configuration)
        && ValidCatalogReference(revision.CatalogTemplateId, revision.CatalogTemplateVersion)
        && applications.Any(application => application.Id == revision.ApplicationId
            && application.ManagedCompose == (revision.ManagedImages is not null))
        && (revision.ManagedImages is null || revision.ManagedImages is { Length: >= 2 and <= 8 }
            && revision.ManagedImages.All(image => image is not null && ApplicationDeploymentValidation.IsValidVolumeName(image.Service)
                && ApplicationDeploymentValidation.IsPinnedImageReference(image.ImageReference)
                && image.ImageId is { Length: 71 } && image.ImageId.StartsWith("sha256:", StringComparison.Ordinal)
                && image.ImageId[7..].All(char.IsAsciiHexDigitLower))
            && revision.ManagedImages.Select(image => image.Service).Distinct(StringComparer.Ordinal).Count() == revision.ManagedImages.Length)
        && (revision.SiteId is null || revision.SiteId.Length <= 128 && revision.SiteId.All(char.IsAsciiLetterOrDigit))
        && ApplicationDeploymentValidation.IsValidReference(revision.CreatedByReference, 64)
        && revision.CreatedAt != default;

    private static bool ValidCatalogReference(string? id, string? version) => (id is null && version is null)
        || (id is { Length: >= 1 and <= 64 } && id.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-')
            && version is { Length: >= 1 and <= 32 } && version.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-'));

    private sealed record Ledger(ApplicationRecord[] Applications, RevisionRecord[] Revisions, [property: JsonRequired] DefinitionReceipt[] Receipts,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SecretPublication = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Deletion[]? Deletions = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Removal[]? Removals = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RetainedVolume[]? Volumes = null);
}

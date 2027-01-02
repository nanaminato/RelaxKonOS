using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.ApplicationDeployments;

namespace RelaxKonOS.Server.Docker;

public sealed partial class DockerCliEngineService
{
    private ReinstallTarget? Reinstall { get; init; }

    internal DockerCliEngineService PinReinstall(string endpoint, ApplicationRecord app, RevisionRecord revision, Guid operation,
        DeploymentVolumeBinding[] claims, ApplicationDeploymentSecretStore secrets)
    {
        if (!LocalDockerInventoryReader.Supports(endpoint) || operation == Guid.Empty ||
            app.ManagedCompose || app.CatalogTemplateId == null || app.CurrentRevisionId != revision.Id ||
            app.Id != revision.ApplicationId || app.DesiredState != ApplicationDesiredState.Retained ||
            !ApplicationDeploymentValidation.IsValidReference(app.RetainedEngine, 64) ||
            claims.Any(c => !c.Valid || c.ManagedCompose || c.ApplicationId != app.Id) ||
            !claims.Select(c => c.Key).SequenceEqual(revision.Volumes.Select(v => v.Name)) ||
            revision.ImageId is not { Length: 71 } image || !image.StartsWith("sha256:", StringComparison.Ordinal) ||
            !DockerResourceCatalog.IsFullId(image[7..]))
            throw new DockerReadException("docker.invalid_inventory");

        return new(options, proxyResolver, logger)
        {
            PinnedEndpoint = endpoint,
            Reinstall = new(app, revision, operation, [.. claims], secrets,
                ApplicationDeploymentRuntime.DeploymentMounts(app.Id, revision, secrets.MountDirectory(app.Id, revision.Id)),
                app.RetainedEngine!, image, ApplicationDeploymentValidation.Labels(
                app.Id, app.Name, revision.Id, revision.Number, operation, ApplicationDeploymentValidation.RoleCandidate))
        };
    }

    internal bool PermitsReinstallMounts(IReadOnlyList<string> requested) => Reinstall?.AcceptsMounts(requested) == true;

    // Never infer the target from the name, even during compensation. Only a successful
    // create receipt on this short-lived client can authorize further writes.
    private sealed class ReinstallTarget(ApplicationRecord app, RevisionRecord revision, Guid operation,
        DeploymentVolumeBinding[] claims, ApplicationDeploymentSecretStore secrets, List<string> mounts, string engine, string image, string[] labels)
    {
        private ApplicationDeploymentSecretStore.RecoveryEvidence? _materialized;
        private int _issued;
        private string? _container;

        internal bool Begin(DockerContainerCreateRequest request) =>
            request.Name == ApplicationDeploymentValidation.CandidateContainerName(app.Id) &&
            request.Image == image && request.Labels != null && request.Labels.SequenceEqual(labels) &&
            AcceptsMounts(request.Mounts) &&
            Interlocked.CompareExchange(ref _issued, 1, 0) == 0;

        internal bool AcceptsMounts(IReadOnlyList<string>? requested) => (requested ?? []).SequenceEqual(mounts);

        internal void Bind(string id) => Volatile.Write(ref _container, id);

        internal bool Permits(IReadOnlyList<string> arguments)
        {
            var id = Volatile.Read(ref _container);
            if (id == null)
                return Volatile.Read(ref _issued) == 1 && arguments is ["create", "--name", var candidate, "--pull=never", ..]
                    && candidate == ApplicationDeploymentValidation.CandidateContainerName(app.Id);
            return arguments switch
            {
                ["start", var target] => target == id,
                ["rename", var target, var name] => target == id && name == ApplicationDeploymentValidation.ContainerName(app.Id),
                ["stop", "--time=0", var target] => target == id,
                ["rm", var target] => target == id,
                _ => false
            };
        }

        internal async Task VerifyAsync(string endpoint, string command, CancellationToken ct)
        {
            try
            {
                using var inventory = LocalDockerInventoryReader.Open(endpoint);
                if (await inventory.DeploymentEngineAsync(ct) != engine)
                    throw new InvalidOperationException("Deployment engine changed.");
                if (command == "create" && claims.Length != 0)
                    await inventory.CheckReinstallVolumesAsync(app.Id, engine, claims, ct);
                if (command == "create")
                    _materialized = secrets.CheckRecovery(app.Id, revision.Id, revision.Configuration, revision.Configuration);
                if (command is "start" or "rename")
                {
                    // Docker may create a new volume during create if the retained name disappeared.
                    // Validate the stopped candidate before exposing the data to its entrypoint.
                    var mounted = await inventory.ReadMountedVolumesAsync(app, revision,
                        Volatile.Read(ref _container), new(operation, _materialized?.Source), ct);
                    if (!mounted.SequenceEqual(claims) ||
                        secrets.CheckRecovery(app.Id, revision.Id, revision.Configuration, revision.Configuration) != _materialized)
                        throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftUnownedResource);
                }
            }
            catch (Exception error) when (!ct.IsCancellationRequested && error is DockerReadException or TimeoutException
                or System.Text.Json.JsonException or OperationCanceledException)
            {
                throw new InvalidOperationException("Deployment engine unavailable.", error);
            }
        }
    }
}

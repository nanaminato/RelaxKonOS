using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

public sealed class DockerRuntimeInstaller(IDockerEngineService engine, IPrivilegedOperationTransport transport) : IDockerRuntimeInstaller
{
    public async Task<DockerOperationResult> InstallAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsLinux()) return new DockerOperationResult(false, "docker.manual_host_action_required");
        var result = await transport.ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.DockerEngineInstall), CancellationToken.None);
        // Pre-authorized deployments already have the Docker group in the running
        // Server. Verify live access before requiring a restart for the new grant.
        if (result.ProblemCode == PrivilegedProblemCode.RestartRequired
            && (await engine.GetStatusAsync(CancellationToken.None)).IsAvailable)
            return new DockerOperationResult(true, string.Empty);
        if (!result.Success) return new DockerOperationResult(false, result.ProblemCode switch
        {
            PrivilegedProblemCode.UnsupportedOperation => "docker.install_not_supported",
            PrivilegedProblemCode.Conflict => "docker.install_conflict",
            PrivilegedProblemCode.AccessDenied => "docker.access_not_configured",
            PrivilegedProblemCode.RestartRequired => "docker.access_restart_required",
            PrivilegedProblemCode.InvalidProtocol => "installation.helper_protocol",
            _ => "docker.install_failed"
        });
        return (await engine.GetStatusAsync(CancellationToken.None)).IsAvailable
            ? new DockerOperationResult(true, string.Empty) : new DockerOperationResult(false, "docker.install_verification_failed");
    }
}

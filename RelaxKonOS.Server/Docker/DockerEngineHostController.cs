using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Docker;

/// <summary>Host-level outcome of an engine lifecycle command. The problem code is a localization key.</summary>
public sealed record DockerEngineHostCommandResult(bool Success, string ProblemCode, DockerDaemonObservation? Observed = null);

/// <summary>
/// Owns the platform mechanism for starting, stopping, and restarting the Docker engine. It mirrors
/// <see cref="IDockerEngineProxyConfigurator"/>: a native Linux daemon is a systemd unit that only
/// the privileged Helper may drive, while Docker Desktop owns its own daemon and exposes lifecycle
/// through its own CLI. Endpoints and the client therefore never branch on the operating system.
/// </summary>
public interface IDockerEngineHostController
{
    /// <summary>Stable platform identifier shown to the operator, e.g. <c>linux-systemd</c>.</summary>
    string Platform { get; }
    /// <summary>Whether this host has a mechanism for controlling the engine at all.</summary>
    bool IsSupported { get; }
    Task<DockerDaemonObservation?> ObserveAsync(CancellationToken cancellationToken);
    /// <summary>Runs the command. The caller owns confirmation, because it kills running containers.</summary>
    Task<DockerEngineHostCommandResult> ApplyAsync(DockerEngineAction action, DockerDaemonObservation expected, CancellationToken cancellationToken = default);
}

public sealed class DockerEngineHostController(IPrivilegedOperationTransport transport, ILogger<DockerEngineHostController> logger)
    : IDockerEngineHostController
{
    public string Platform => OperatingSystem.IsLinux() ? "linux-systemd" : OperatingSystem.IsWindows() ? "docker-desktop-windows" : "unsupported";

    public bool IsSupported => OperatingSystem.IsLinux() || OperatingSystem.IsWindows();

    public async Task<DockerDaemonObservation?> ObserveAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (OperatingSystem.IsLinux())
        {
            var result = await transport.ExecuteAsync(new(PrivilegedOperationKind.DockerEngineServiceObservation), cancellationToken);
            return result.Success && result.DockerDaemon is { Revision.Length: 64 } facts ? facts : null;
        }
        if (!OperatingSystem.IsWindows()) return null;
        // Docker Desktop may have multiple backend processes. A different session or any
        // unreadable process prevents an unambiguous lifecycle review.
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var backends = System.Diagnostics.Process.GetProcessesByName("com.docker.backend");
        try
        {
            if (backends.Any(p => p.SessionId != self.SessionId || p.HasExited)) return null;
            var revision = DockerChangeProof<DockerEngineChange>.Hash(new
            {
                Platform, self.SessionId,
                Processes = backends.OrderBy(p => p.Id).Select(p => new { p.Id, Start = p.StartTime.ToUniversalTime() }).ToArray()
            });
            return new(backends.Length > 0, false, revision);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
        finally { foreach (var process in backends) process.Dispose(); }
    }

    public async Task<DockerEngineHostCommandResult> ApplyAsync(DockerEngineAction action, DockerDaemonObservation expected, CancellationToken cancellationToken = default)
    {
        if (expected.Running == (action == DockerEngineAction.Start))
            return new(false, "docker.resources.facts_changed");
        if (OperatingSystem.IsLinux()) return await ApplyLinuxAsync(action, expected, cancellationToken);
        if (OperatingSystem.IsWindows())
        {
            if (await ObserveAsync(cancellationToken) != expected) return new(false, "docker.resources.facts_changed");
            var result = await ApplyDesktopAsync(action, cancellationToken);
            if (!result.Success) return result;
            var after = await ObserveAsync(cancellationToken);
            return after != null && after.Revision != expected.Revision && after.Running == (action != DockerEngineAction.Stop)
                ? result with { Observed = after } : new(false, DockerEngineProblem.DesktopCommandFailed);
        }
        return new DockerEngineHostCommandResult(false, DockerEngineProblem.PlatformUnsupported);
    }

    /// <summary>
    /// The unit name is a Helper constant, so the request carries only the action and the observed revision. The Helper does
    /// not enable or disable the unit, which leaves the host's boot policy untouched.
    /// </summary>
    private async Task<DockerEngineHostCommandResult> ApplyLinuxAsync(DockerEngineAction action, DockerDaemonObservation facts, CancellationToken cancellationToken)
    {
        var requested = action switch
        {
            DockerEngineAction.Start => PrivilegedServiceAction.Start,
            DockerEngineAction.Stop => PrivilegedServiceAction.Stop,
            DockerEngineAction.Restart => PrivilegedServiceAction.Restart,
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };
        var result = await transport.ExecuteAsync(new(PrivilegedOperationKind.DockerEngineServiceAction,
            DockerServiceAction: new(requested, action == DockerEngineAction.Stop, facts.Revision)), cancellationToken);
        if (result.Success && result.DockerDaemon is { Revision.Length: 64 } after &&
            after.Revision != facts.Revision && after.Running == (action != DockerEngineAction.Stop))
            return new(true, string.Empty, after);
        logger.LogWarning("Docker engine service action failed. ProblemCode={ProblemCode}", result.ProblemCode);
        return new DockerEngineHostCommandResult(false, result.ProblemCode switch
        {
            PrivilegedProblemCode.PlanChanged or PrivilegedProblemCode.ResourceNotAllowed => "docker.resources.facts_changed",
            PrivilegedProblemCode.UnsupportedOperation => DockerEngineProblem.PlatformUnsupported,
            PrivilegedProblemCode.HelperUnavailable => DockerEngineProblem.HelperUnavailable,
            PrivilegedProblemCode.AccessDenied => DockerEngineProblem.HelperUnavailable,
            _ => DockerEngineProblem.ActionFailed,
        });
    }

    /// <summary>
    /// Docker Desktop's plugin accepts exactly the three lifecycle words this feature exposes, so a
    /// segment is passed through rather than translated into a second vocabulary.
    /// </summary>
    private static async Task<DockerEngineHostCommandResult> ApplyDesktopAsync(DockerEngineAction action, CancellationToken cancellationToken)
    {
        var timeout = action == DockerEngineAction.Stop ? TimeSpan.FromMinutes(2) : TimeSpan.FromMinutes(3);
        return await DockerDesktopCli.RunAsync(DockerEngineActionRoutes.Segment(action), timeout, cancellationToken)
            ? new DockerEngineHostCommandResult(true, string.Empty)
            : new DockerEngineHostCommandResult(false, DockerEngineProblem.DesktopCommandFailed);
    }
}

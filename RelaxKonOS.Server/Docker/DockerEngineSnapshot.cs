using System.Net;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Server.Docker;

// The reader is scoped to a single review, commit or receipt lookup. The service path never
// opens its Engine connection. Keep the exact last sample for the privileged compare-and-act.
internal sealed partial class LocalDockerInventoryReader
{
    internal DockerEngineControlService? Lifecycle { get; set; }
    internal DockerDaemonObservation? ServiceInstance { get; set; }
}

internal sealed record DockerEngineSnapshot(DockerDaemonObservation Instance)
    : IDockerChangeSnapshot<DockerEngineChange, DockerEngineSnapshot>
{
    public static string Kind => "engine";
    public string Id => "local-docker-service";
    public string Revision => Instance.Revision;
    public static bool Valid(DockerEngineChange? change) => change != null &&
        DockerEngineActionRoutes.TryParse(change.Action, out var action) &&
        change.StopActivationSocket == (action == DockerEngineAction.Stop);
    public bool Matches(DockerEngineChange change) => Valid(change) && Instance.Running != (change.Action == "start");
    public bool Verified(DockerEngineChange change, DockerEngineSnapshot? after) =>
        after != null && after.Revision != Revision && after.Instance.Running == (change.Action != "stop") &&
        change.Action switch
        {
            "stop" => !after.Instance.SocketActive,
            "restart" => after.Instance.SocketActive == Instance.SocketActive,
            "start" => !Instance.SocketActive || after.Instance.SocketActive,
            _ => false
        };
    public static HttpStatusCode Accepted(DockerEngineChange change) => HttpStatusCode.OK;
    public string DispatchPhase(DockerEngineChange change, HttpStatusCode status, DockerEngineSnapshot? after) => "refused";

    public static async Task<DockerEngineSnapshot?> InspectAsync(LocalDockerInventoryReader engine, DockerReadGrant grant,
        DockerEngineChange change, CancellationToken ct)
    {
        if (engine.Lifecycle == null || grant.EngineId != "local-docker-service") throw new InvalidDataException();
        var instance = await engine.Lifecycle.ObserveAsync(ct);
        if (instance is not { Revision.Length: 64 }) throw new DockerReadException("docker.operation_unavailable");
        engine.ServiceInstance = instance;
        return new(instance);
    }

    public static async Task<DockerDispatch> DispatchAsync(LocalDockerInventoryReader engine, DockerEngineChange change, CancellationToken ct)
    {
        if (engine.Lifecycle == null || engine.ServiceInstance == null) throw new InvalidDataException();
        var result = await engine.Lifecycle.ApplyAsync(change.Action, true, engine.ServiceInstance, ct);
        if (!result.Success && result.ProblemCode == "docker.resources.facts_changed")
            return new(HttpStatusCode.Conflict);
        return result.Success && result.AcknowledgedRevision is { Length: 64 } revision
            ? new(HttpStatusCode.OK, revision) : new(HttpStatusCode.ServiceUnavailable);
    }
}

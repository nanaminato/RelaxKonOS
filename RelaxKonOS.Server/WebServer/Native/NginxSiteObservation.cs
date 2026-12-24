using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.WebServer.Native;

// Process lifetime key only. Reissue from fresh authorized evidence for every request.
// Never resolve a submitted reference to a filesystem path supplied by the caller.
internal sealed class NginxSiteObservation(TimeProvider clock)
{
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    internal byte[] Session(ObservationScope scope)
    {
        if (scope.SessionId is null || scope.Execution?.RelaxKonOsUserId != scope.SubjectId || scope.SubjectId == Guid.Empty
            || scope.Policy != ObservationPolicy.Nginx || string.IsNullOrWhiteSpace(scope.HostId))
            throw new UnauthorizedAccessException();
        return HMACSHA256.HashData(_key, JsonSerializer.SerializeToUtf8Bytes(new
        {
            scope.HostId, scope.SubjectId, scope.WorkspaceId, scope.DeviceId, scope.SessionId, scope.AppId, scope.Execution
        }));
    }

    private NginxSiteWriter Writer(ObservationScope scope) => new(Session(scope), clock);
    internal string InstanceRef(ObservationScope scope, NginxInstance instance) =>
        Writer(scope).InstanceRef(instance);

    internal string Revision(ObservationScope scope, NginxInstance instance, string graphRevision) =>
        Writer(scope).Revision(instance, graphRevision);

    internal string CreateTarget(ObservationScope scope, NginxInstance instance, string graphRevision) =>
        Writer(scope).CreateTarget(instance, graphRevision);

    internal WebServerSiteObservation Project(ObservationScope scope, NginxInstance instance, NginxGraph graph,
        CancellationToken ct, bool mayReview = false) => Writer(scope).Project(instance, graph, ct, mayReview);
}

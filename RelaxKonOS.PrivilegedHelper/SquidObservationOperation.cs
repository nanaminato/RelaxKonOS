using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

internal static class SquidObservationOperation
{
    internal static async Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request,
        Func<CancellationToken, Task<SquidObservation>> observe)
    {
        var clean = new PrivilegedOperationRequest(PrivilegedOperationKind.SquidObserveConfiguration,
            OperationId: request.OperationId, Correlation: request.Correlation);
        if (request != clean || request.OperationId is not { } id || id == Guid.Empty ||
            request.Correlation?.IsValid() != true || request.Correlation.OperationId != id ||
            request.Correlation.Action != "privileged.operation")
            return new(false, 64, ProblemCode: PrivilegedProblemCode.InvalidRequest);

        var observation = await observe(CancellationToken.None);
        var instance = observation.Instance;
        SquidNativeSample sample;
        if (observation.Graph is not { } graph)
            sample = new(instance.State, SquidAuthenticationSource.Unknown, [],
                observation.Problem == null ? [] : [observation.Problem]);
        else if (graph.Declarations.Count > 2048 ||
            graph.Declarations.Where(d => d.Name == "http_access").Sum(d => Math.Max(0, d.Arguments.Length - 1)) > 4096)
            sample = new(instance.State, SquidAuthenticationSource.Unknown, [], ["response_limit"], instance.Identity);
        else
        {
            var projection = SquidDirectiveProjection.Create(graph);
            sample = new(instance.State, projection.Authentication, projection.Items.ToArray(),
                projection.Gaps.Order(StringComparer.Ordinal).ToArray(), instance.Identity, graph.Revision);
        }
        sample.OnDeserialized();
        return new(true, SquidNative: sample);
    }
}

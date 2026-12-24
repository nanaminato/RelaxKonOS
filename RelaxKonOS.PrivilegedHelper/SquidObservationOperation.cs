using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

internal static class SquidObservationOperation
{
    private static bool Valid(PrivilegedOperationRequest request, PrivilegedOperationKind kind) =>
        request == new PrivilegedOperationRequest(kind, OperationId: request.OperationId, Correlation: request.Correlation) &&
        request.OperationId is Guid id && id != Guid.Empty && request.Correlation?.IsValid() == true &&
        request.Correlation.OperationId == id && request.Correlation.Action == "privileged.operation";

    internal static async Task<PrivilegedOperationResult> RuntimeAsync(PrivilegedOperationRequest request,
        Func<CancellationToken, Task<SquidInstance>> inspect, ISquidSource source, Func<SquidMarkerState> marker, Func<bool> packagePending)
    {
        if (!Valid(request, PrivilegedOperationKind.SquidObserveRuntime))
            return new(false, 64, ProblemCode: PrivilegedProblemCode.InvalidRequest);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct = timeout.Token;
        async Task<SquidInstance> Sample()
        {
            try { return await inspect(ct).WaitAsync(ct); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
                or System.ComponentModel.Win32Exception or OperationCanceledException or TimeoutException
                or ArgumentException or DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException)
            { return new(SquidServiceState.Unknown); }
        }
        var first = await Sample();
        if (first.State == SquidServiceState.Unsupported)
            return new(true, SquidRuntime: new(SquidServiceState.Unsupported));

        SquidRecoveryInventory? recovery = null;
        bool? package = null;
        try { recovery = await SquidOperations.InspectRecoveryAsync(source, marker(), ct).WaitAsync(ct); }
        catch (Exception e) when (e is OperationCanceledException or DllNotFoundException or EntryPointNotFoundException
            or PlatformNotSupportedException) { }
        try { if (!ct.IsCancellationRequested) package = packagePending(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
            or InvalidOperationException or ArgumentException) { }

        var last = await Sample();
        var instance = first == last ? first : new SquidInstance(SquidServiceState.Unknown);
        var sample = new SquidRuntimeSample(instance.State, instance.Identity, recovery, package);
        sample.OnDeserialized();
        return new(true, SquidRuntime: sample);
    }

    internal static async Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request,
        Func<CancellationToken, Task<SquidObservation>> observe)
    {
        if (!Valid(request, PrivilegedOperationKind.SquidObserveConfiguration))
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
            var preview = SquidListenerPatch.Locate(graph, projection, instance.Entry)?.Order;
            sample = new(instance.State, projection.Authentication, projection.Items.ToArray(),
                projection.Gaps.Order(StringComparer.Ordinal).ToArray(), instance.Identity, graph.Revision, preview);
        }
        sample.OnDeserialized();
        return new(true, SquidNative: sample);
    }
}

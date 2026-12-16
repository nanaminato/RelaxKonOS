using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Privileged;

namespace RelaxKonOS.Server.GatewayProxy;

internal sealed class SquidNativeReader(IPrivilegedOperationTransport helper, IServerModeResolver mode, TimeProvider clock)
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
    private static string Sign(object value) =>
        Convert.ToHexString(HMACSHA256.HashData(Key, JsonSerializer.SerializeToUtf8Bytes(value)));

    internal bool SupportsRead => mode.Mode == ServerMode.System && mode.Supports(ServerHostFeature.Proxy) &&
        mode.Supports(ServerHostFeature.PrivilegedOperations);

    internal async Task<SquidConfigurationObservation> ObserveConfigurationAsync(ObservationScope scope, Guid generation,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!SupportsRead || scope.Policy != ObservationPolicy.Squid || string.IsNullOrWhiteSpace(scope.HostId) ||
            scope.SessionId is not Guid sid || sid == Guid.Empty || scope.DeviceId == Guid.Empty ||
            scope.WorkspaceId == Guid.Empty || scope.SubjectId == Guid.Empty || generation == Guid.Empty)
            throw new UnauthorizedAccessException();

        SquidNativeSample sample;
        try
        {
            var result = await helper.ExecuteAsync(new(PrivilegedOperationKind.SquidObserveConfiguration,
                OperationId: Guid.NewGuid()), ct);
            ct.ThrowIfCancellationRequested();
            if (!result.Success || result.Version != PrivilegedOperationProtocol.Version || result.ExitCode != 0 ||
                result.ProblemCode != PrivilegedProblemCode.None || result.SquidNative == null)
                return Unavailable("helper_unavailable");
            sample = result.SquidNative;
            sample.OnDeserialized();
        }
        catch (JsonException) { return Unavailable("invalid_response"); }
        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException && !ct.IsCancellationRequested)
        { return Unavailable("helper_unavailable"); }

        const string service = "squid.service", config = "squid.configuration";
        if (sample.State == SquidServiceState.Unknown) return Unavailable(sample.Gaps.Single());
        var sources = new List<ObservationSource>
        {
            sample.State == SquidServiceState.Unsupported
                ? new(service, ObservationSourceStatus.Unsupported, [new(service, "unsupported", false)])
                : new(service, ObservationSourceStatus.Succeeded, [])
        };
        string? reference = null, revision = null;
        var items = new List<ObservedResource<SquidDirectiveItem>>();
        if (sample.Instance != null)
        {
            reference = Sign(new { scope.HostId, scope.SubjectId, scope.WorkspaceId, scope.DeviceId, scope.AppId,
                sid, generation, provider = "squid.native", sample.Instance });
            if (sample.Revision != null) revision = Sign(new { reference, sample.Revision });
            sources.Add(new(config, sample.Revision == null ? ObservationSourceStatus.Failed : ObservationSourceStatus.Succeeded,
                sample.Gaps.Select(code => new ObservationIssue(config, code, code is "changed" or "timeout" or "unreadable")).ToArray()));
            var readOnly = new ActionDecision("edit", ActionAvailability.Denied,
                sample.Gaps.Length == 0 ? "read_only" : "incomplete_observation");
            foreach (var item in sample.Items)
            {
                ct.ThrowIfCancellationRequested();
                items.Add(new("squid.native", Sign(new { reference, revision, item }), "native", revision, item, [readOnly]));
            }
        }
        var response = new SquidConfigurationObservation(sample.State, sample.Authentication,
            new(ObservationSummary.Create(clock.GetUtcNow(), sources), items), reference, revision);
        response.OnDeserialized();
        return response;
    }

    private SquidConfigurationObservation Unavailable(string problem) =>
        new(SquidServiceState.Unknown, SquidAuthenticationSource.Unknown,
            new(ObservationSummary.Create(clock.GetUtcNow(),
                [new("squid.service", ObservationSourceStatus.Failed, [new("squid.service", problem, true)])]), []));
}

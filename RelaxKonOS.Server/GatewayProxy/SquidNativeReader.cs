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

    private void RequireScope(ObservationScope scope, Guid generation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!SupportsRead || scope.Policy != ObservationPolicy.Squid || string.IsNullOrWhiteSpace(scope.HostId) ||
            scope.SessionId is not Guid sid || sid == Guid.Empty || scope.DeviceId == Guid.Empty ||
            scope.WorkspaceId == Guid.Empty || scope.SubjectId == Guid.Empty || generation == Guid.Empty)
            throw new UnauthorizedAccessException();
    }

    private static string Reference(ObservationScope scope, Guid generation, string instance) =>
        Sign(new { scope.HostId, scope.SubjectId, scope.WorkspaceId, scope.DeviceId, scope.AppId,
            sid = scope.SessionId!.Value, generation, provider = "squid.native", Instance = instance });

    internal async Task<SquidRuntimeObservation> ObserveRuntimeAsync(ObservationScope scope, Guid generation, CancellationToken ct)
    {
        RequireScope(scope, generation, ct);
        SquidRuntimeSample sample;
        try
        {
            var result = await helper.ExecuteAsync(new(PrivilegedOperationKind.SquidObserveRuntime,
                OperationId: Guid.NewGuid()), ct);
            ct.ThrowIfCancellationRequested();
            sample = result.Success && result.ExitCode == 0 && result.Version == PrivilegedOperationProtocol.Version &&
                result.ProblemCode == PrivilegedProblemCode.None && result.SquidRuntime != null
                ? result.SquidRuntime : new(SquidServiceState.Unknown);
            sample.OnDeserialized();
        }
        catch (Exception e) when (e is JsonException or IOException or TimeoutException or OperationCanceledException &&
            !ct.IsCancellationRequested)
        { sample = new(SquidServiceState.Unknown); }

        var response = new SquidRuntimeObservation(SquidRuntimeObservation.Summarize(sample, clock.GetUtcNow()),
            sample.Service, "not_observed", "not_observed",
            sample.Instance == null ? null : Reference(scope, generation, sample.Instance), sample.Recovery, sample.PackagePending);
        response.OnDeserialized();
        return response;
    }

    internal async Task<SquidConfigurationObservation> ObserveConfigurationAsync(ObservationScope scope, Guid generation,
        bool manage, CancellationToken ct) => (await ConfigurationAsync(scope, generation, manage, ct)).View;

    private async Task<(SquidConfigurationObservation View, SquidNativeSample? Sample)> ConfigurationAsync(
        ObservationScope scope, Guid generation, bool manage, CancellationToken ct)
    {
        RequireScope(scope, generation, ct);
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
            reference = Reference(scope, generation, sample.Instance);
            if (sample.Revision != null) revision = Sign(new { reference, sample.Revision });
            sources.Add(new(config, sample.Revision == null ? ObservationSourceStatus.Failed : ObservationSourceStatus.Succeeded,
                sample.Gaps.Select(code => new ObservationIssue(config, code, code is "changed" or "timeout" or "unreadable")).ToArray()));
            var readOnly = new ActionDecision("edit", ActionAvailability.Denied,
                sample.Gaps.Length == 0 ? "read_only" : "incomplete_observation");
            foreach (var item in sample.Items)
            {
                ct.ThrowIfCancellationRequested();
                ActionDecision[] actions = manage && sample.PreviewOrder == item.Order
                    ? [readOnly, new("preview", ActionAvailability.Allowed, null)] : [readOnly];
                items.Add(new("squid.native", Sign(new { reference, revision, item }), "native", revision, item, actions));
            }
        }
        var response = new SquidConfigurationObservation(sample.State, sample.Authentication,
            new(ObservationSummary.Create(clock.GetUtcNow(), sources), items), reference, revision);
        response.OnDeserialized();
        return (response, sample);
    }

    internal async Task<SquidListenerReport?> ValidateAsync(ObservationScope scope, Guid generation,
        SquidListenerReview review, Func<Task<bool>> authorized, CancellationToken ct)
    {
        review.OnDeserialized();
        if (review.ExpiresAt <= clock.GetUtcNow()) return null;
        var bound = await BindAsync(scope, generation, review.Intent, review.ExpiresAt, authorized, ct);
        if (bound == null || bound.Value.Review != review) return null;
        var check = bound.Value.Check;
        return (await ValidateBoundAsync(review, check, authorized, ct))?.Report;
    }

    private async Task<(SquidListenerReport Report, string? Hash)?> ValidateBoundAsync(
        SquidListenerReview review, SquidListenerCheck check, Func<Task<bool>> authorized, CancellationToken ct)
    {
        var result = await helper.ExecuteAsync(new(PrivilegedOperationKind.SquidValidateListener,
            OperationId: Guid.NewGuid(), SquidListener: check), ct);
        ct.ThrowIfCancellationRequested();
        if (!await authorized()) throw new UnauthorizedAccessException();
        if (review.ExpiresAt <= clock.GetUtcNow()) return null;
        if (!result.Success || result.Version != PrivilegedOperationProtocol.Version || result.ExitCode != 0 ||
            result.ProblemCode != PrivilegedProblemCode.None || result.SquidListenerResult is not { } receipt ||
            receipt.Request != check) return (new(review, SquidParseOutcome.Unavailable), null);
        try { receipt.OnDeserialized(); }
        catch (JsonException) { return (new(review, SquidParseOutcome.Unavailable), null); }
        return (new(review, receipt.Outcome, receipt.CandidateHash == null ? null :
            Sign(new { purpose = "squid.validate", review, receipt.CandidateHash })), receipt.CandidateHash);
    }

    private static string ReceiptOwner(ObservationScope scope) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            purpose = "squid.listener", scope.HostId, scope.SubjectId, scope.WorkspaceId, scope.DeviceId, scope.AppId
        })));

    internal async Task<SquidListenerReceipt?> PublishAsync(ObservationScope scope, Guid generation,
        SquidListenerSubmission submission, Func<Task<bool>> authorized, CancellationToken ct)
    {
        submission.OnDeserialized();
        var review = submission.Report.Review;
        if (review.ExpiresAt <= clock.GetUtcNow()) return null;
        var bound = await BindAsync(scope, generation, review.Intent, review.ExpiresAt, authorized, ct);
        if (bound == null || bound.Value.Review != review) return null;
        var check = bound.Value.Check;
        var validated = await ValidateBoundAsync(review, check, authorized, ct);
        if (validated?.Report != submission.Report || validated.Value.Hash == null) return null;
        if (!await authorized()) throw new UnauthorizedAccessException();
        if (review.ExpiresAt <= clock.GetUtcNow()) return null;
        return await SendAsync(submission.OperationId, new(ReceiptOwner(scope), check, validated.Value.Hash, review.ExpiresAt),
            authorized, ct);
    }

    internal async Task<SquidListenerReceipt> ReceiptAsync(ObservationScope scope, Guid generation,
        SquidListenerQuery query, Func<Task<bool>> authorized, CancellationToken ct)
    {
        query.OnDeserialized();
        RequireScope(scope, generation, ct);
        if (!await authorized()) throw new UnauthorizedAccessException();
        return await SendAsync(query.OperationId, new(ReceiptOwner(scope)), authorized, ct);
    }

    private async Task<SquidListenerReceipt> SendAsync(Guid id, SquidListenerCommand command,
        Func<Task<bool>> authorized, CancellationToken ct)
    {
        var verb = command.Check == null ? PrivilegedOperationKind.SquidListenerReceipt : PrivilegedOperationKind.SquidPublishListener;
        var result = await helper.ExecuteAsync(new(verb, OperationId: id, SquidPublication: command), ct);
        ct.ThrowIfCancellationRequested();
        if (!await authorized()) throw new UnauthorizedAccessException();
        if (!result.Success || result.Version != PrivilegedOperationProtocol.Version || result.ExitCode != 0 ||
            result.ProblemCode != PrivilegedProblemCode.None || result.SquidListenerReceipt is not { } receipt ||
            receipt.OperationId != id) throw new IOException();
        try { receipt.OnDeserialized(); }
        catch (JsonException) { throw new IOException(); }
        return receipt;
    }

    internal async Task<SquidListenerReview?> PreviewAsync(ObservationScope scope, Guid generation,
        SquidListenerIntent intent, Func<Task<bool>> authorized, CancellationToken ct) =>
        (await BindAsync(scope, generation, intent, null, authorized, ct))?.Review;

    private async Task<(SquidListenerReview Review, SquidListenerCheck Check)?> BindAsync(
        ObservationScope scope, Guid generation, SquidListenerIntent intent, DateTimeOffset? originalExpiry,
        Func<Task<bool>> authorized, CancellationToken ct)
    {
        intent.OnDeserialized();
        if (!await authorized()) throw new UnauthorizedAccessException();
        var (view, sample) = await ConfigurationAsync(scope, generation, true, ct);
        if (!await authorized()) throw new UnauthorizedAccessException();
        ct.ThrowIfCancellationRequested();
        if (sample is not { Instance: { } instance, Revision: { } revision, PreviewOrder: int order } ||
            view.InstanceRef != intent.InstanceRef || view.Revision != intent.ExpectedRevision ||
            view.Directives.Summary.Outcome != ObservationOutcome.Complete) return null;
        var target = view.Directives.Items[order - 1];
        if (target.ResourceKey != intent.ResourceKey || target.Value.Port is not int previous ||
            previous == intent.DesiredPort) return null;
        var running = sample.State == SquidServiceState.Running;
        var now = clock.GetUtcNow();
        var expiry = originalExpiry ?? now.AddMinutes(2);
        if (expiry <= now) return null;
        var signature = Sign(new { purpose = "squid.preview", intent, previous, running, expiry });
        return (new(intent, previous, running, expiry, signature), new(instance, revision, order, intent.DesiredPort));
    }

    private (SquidConfigurationObservation, SquidNativeSample?) Unavailable(string problem) =>
        (new(SquidServiceState.Unknown, SquidAuthenticationSource.Unknown,
            new(ObservationSummary.Create(clock.GetUtcNow(),
                [new("squid.service", ObservationSourceStatus.Failed, [new("squid.service", problem, true)])]), [])), null);
}

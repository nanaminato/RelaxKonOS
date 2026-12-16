using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

internal sealed record SquidListenerValidation(SquidParseOutcome Outcome, string? CandidateHash = null)
{
    internal static async Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request,
        Func<string, string, int, int, CancellationToken, Task<SquidListenerValidation>> validate)
    {
        var clean = new PrivilegedOperationRequest(PrivilegedOperationKind.SquidValidateListener,
            OperationId: request.OperationId, Correlation: request.Correlation, SquidListener: request.SquidListener);
        static PrivilegedOperationResult Invalid() => new(false, 64, ProblemCode: PrivilegedProblemCode.InvalidRequest);
        if (request != clean || request.SquidListener is not { } check ||
            request.OperationId is not Guid id || id == Guid.Empty || request.Correlation?.IsValid() != true ||
            request.Correlation.OperationId != id || request.Correlation.Action != "privileged.operation") return Invalid();
        try { check.OnDeserialized(); }
        catch (System.Text.Json.JsonException) { return Invalid(); }
        var result = await validate(check.Instance, check.Revision, check.Order, check.DesiredPort, CancellationToken.None);
        var receipt = new SquidListenerCheckResult(check, result.Outcome, result.CandidateHash);
        receipt.OnDeserialized();
        return new(true, SquidListenerResult: receipt);
    }

    internal static Task<SquidListenerValidation> ValidateAsync(string instance, string revision, int order,
        int desiredPort, CancellationToken ct) => CheckAsync(instance, revision, order, desiredPort,
            SquidLinuxSource.ObserveInstanceAsync, SquidLinuxSource.ParseAsync, ct);

    internal static async Task<SquidListenerValidation> CheckAsync(string instance, string revision, int order,
        int desiredPort, Func<CancellationToken, Task<SquidObservation>> observe,
        Func<SquidValidationTree, CancellationToken, Task<SquidParseOutcome>> parse, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var before = await observe(ct);
        var tree = await SquidValidationTree.BuildAsync(before, instance, revision, order, desiredPort, ct);
        if (tree == null) return new(SquidParseOutcome.Changed);
        var outcome = await parse(tree, ct);
        ct.ThrowIfCancellationRequested();
        if (outcome != SquidParseOutcome.Accepted) return new(outcome);

        var after = await observe(ct);
        ct.ThrowIfCancellationRequested();
        if (before.Instance != after.Instance || after.Problem != null || after.Graph?.Revision != revision)
            return new(SquidParseOutcome.Changed);
        return new(SquidParseOutcome.Accepted, tree.CandidateHash);
    }
}

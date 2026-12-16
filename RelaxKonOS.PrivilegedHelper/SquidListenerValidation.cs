namespace RelaxKonOS.PrivilegedHelper;

internal sealed record SquidListenerValidation(SquidParseOutcome Outcome, string? CandidateHash = null)
{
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

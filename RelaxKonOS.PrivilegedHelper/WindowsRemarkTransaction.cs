using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

internal readonly record struct WindowsShareGeneration(long Shares, long? Security)
{
    internal bool Valid => Shares > 0 && Security is null or > 0;
}
internal sealed record WindowsShareSnapshot(WindowsShareRow Row, uint Flags, string SecurityPolicy, bool Healthy,
    WindowsShareGeneration Generation);
internal sealed record WindowsRemarkPlan(string Name, string Before, string After, string Desired,
    string Policy, uint Flags, WindowsShareGeneration Generation, string Proof);

// The setter verifies the observed target and may only update its remark.
// The Server independently checks directory evidence under the requesting user's identity.
[SupportedOSPlatform("windows")]
internal sealed class WindowsRemarkTransaction(Func<string, WindowsShareSnapshot?> observe, Func<WindowsShareSnapshot, string, bool> set)
{
    internal WindowsRemarkPlan? Prepare(SmbWindowsRemarkQuery query)
    {
        if (!query.IsValid()) return null;
        var state = observe(query.Name);
        if (state is not { Healthy: true } || !Ordinary(state, query.Name) ||
            state.Row.Remark == query.Description || state.Row.Remark is not { Length: > 0 and <= 255 } prior ||
            prior.Any(char.IsControl) || state.SecurityPolicy is not { Length: 64 } ||
            !state.SecurityPolicy.All(Uri.IsHexDigit)) return null;
        var before = Fingerprint(state.Row);
        if (before != query.ExpectedRevision) return null;
        var after = Fingerprint(state.Row with { Remark = query.Description });
        if (after == null || after == before) return null;
        var proof = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = 2, query.Name, before, after, state.Flags, state.SecurityPolicy, state.Generation
        })));
        return new(query.Name, before, after, query.Description, state.SecurityPolicy, state.Flags, state.Generation, proof);
    }

    internal SmbWindowsRemarkReceipt? Dispatch(PrivilegedOperationRequest request)
    {
        if (request.Operation != PrivilegedOperationKind.SmbApplyWindowsRemark ||
            request.OperationId is not { } id || id == Guid.Empty ||
            request.SmbWindowsRemarkWrite is not { } write || !write.IsValid() ||
            request != new PrivilegedOperationRequest(request.Operation, OperationId: id,
                Version: request.Version, Correlation: request.Correlation, SmbWindowsRemarkWrite: write))
            return null;
        return new(id, write.Evidence, Apply(write.Query, write.Evidence));
    }

    internal RemarkOutcome Apply(SmbWindowsRemarkQuery query, SmbWindowsRemarkEvidence expected)
    {
        var plan = Prepare(query);
        if (plan == null || plan.Proof != expected.Proof || plan.After != expected.ExpectedAfterRevision) return RemarkOutcome.Conflict;
        var current = observe(plan.Name);
        if (!Matches(current, plan, plan.Before) || !current!.Healthy || current.Generation != plan.Generation)
            return RemarkOutcome.Conflict;
        var prior = current.Row.Remark!;
        var acknowledged = false;
        try
        {
            if (!set(current, plan.Desired)) return RemarkOutcome.Unknown;
            acknowledged = true;
            var readback = observe(plan.Name);
            if (!Matches(readback, plan, plan.After)) return RemarkOutcome.ReconciliationRequired;
            if (readback!.Healthy) return RemarkOutcome.Committed;

            // Only undo our own exact write. Changed native evidence always stops compensation.
            var confirm = observe(plan.Name);
            if (!Matches(confirm, plan, plan.After) || confirm!.Generation != readback.Generation || !set(confirm, prior))
                return RemarkOutcome.ReconciliationRequired;
            var restored = observe(plan.Name);
            return Matches(restored, plan, plan.Before) && restored!.Healthy
                ? RemarkOutcome.Compensated : RemarkOutcome.ReconciliationRequired;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return acknowledged ? RemarkOutcome.ReconciliationRequired : RemarkOutcome.Unknown;
        }
    }

    private static bool Matches(WindowsShareSnapshot? snapshot, WindowsRemarkPlan plan, string revision) =>
        snapshot != null && Ordinary(snapshot, plan.Name) && snapshot.Flags == plan.Flags &&
        snapshot.SecurityPolicy == plan.Policy && Fingerprint(snapshot.Row) == revision;

    private static bool Ordinary(WindowsShareSnapshot state, string name) =>
        state.Generation.Valid && state.Row.Type == 0 && state.Row.Name == name && !string.IsNullOrWhiteSpace(state.Row.Path)
        && (state.Flags & 3) == 0; // DFS and DFS root are not ordinary single-host shares.

    private static string? Fingerprint(WindowsShareRow row) => WindowsSmbInventory.Describe(row).Fingerprint();
}

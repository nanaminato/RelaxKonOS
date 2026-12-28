using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

// The execution boundary accepts only the reviewed descriptor. Directory evidence stays
// with the Server's impersonated reader, never a LocalSystem ACL fallback.
[SupportedOSPlatform("windows")]
internal sealed class WindowsPermissionTransaction(Func<string, WindowsShareSnapshot?> observe,
    Func<string, bool> resolves, Func<WindowsShareSnapshot, byte[], bool> set)
{
    private sealed record Candidate(WindowsShareSnapshot Source, WindowsSharePermissionPlan Plan,
        SmbWindowsPermissionsEvidence Evidence);

    internal SmbWindowsPermissionsEvidence? Preview(SmbWindowsPermissionsQuery query) => Prepare(query)?.Evidence;

    private Candidate? Prepare(SmbWindowsPermissionsQuery query)
    {
        if (!query.IsValid() || observe(query.Name) is not { Healthy: true } source ||
            !source.Generation.Valid || source.Row.Name != query.Name || (source.Flags & 3) != 0 ||
            source.SecurityPolicy is not { Length: 64 } || !source.SecurityPolicy.All(Uri.IsHexDigit)) return null;
        var plan = WindowsSharePermissionPlan.Prepare(source.Row, query.ExpectedRevision, query.Changes);
        if (plan == null) return null;
        var principals = WindowsSmbInventory.Describe(source.Row).Share.Permissions.Select(p => p.Principal)
            .Concat(query.Changes.Select(change => change.Sid)).Distinct(StringComparer.Ordinal);
        if (!principals.All(resolves)) return null;
        var proof = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "windows-share-permissions-2", query, source.Flags, source.SecurityPolicy, source.Generation, plan.ResultFingerprint
        })));
        return new(source, plan, new(plan.ExpectedFingerprint, plan.ResultFingerprint, proof));
    }

    internal SmbWindowsPermissionReceipt? Dispatch(PrivilegedOperationRequest request)
    {
        if (request.Operation != PrivilegedOperationKind.SmbApplyWindowsPermissions ||
            request.OperationId is not { } id || id == Guid.Empty ||
            request.SmbWindowsPermissionWrite is not { } write || !write.IsValid() ||
            request != new PrivilegedOperationRequest(request.Operation, OperationId: id,
                Version: request.Version, Correlation: request.Correlation, SmbWindowsPermissionWrite: write))
            return null;
        return new(id, write.Evidence.Proof, Apply(write.Query, write.Evidence));
    }

    internal PermissionOutcome Apply(SmbWindowsPermissionsQuery query, SmbWindowsPermissionsEvidence expected)
    {
        var dispatched = false;
        var acknowledged = false;
        try
        {
            var candidate = Prepare(query);
            if (candidate == null || candidate.Evidence != expected) return PermissionOutcome.Conflict;
            var original = candidate.Source;
            bool Matches(WindowsShareSnapshot? current, string revision) =>
                current != null && current.Generation.Valid && current.Row.Name == query.Name && current.Row.Type == 0 &&
                current.Flags == original.Flags && current.SecurityPolicy == original.SecurityPolicy &&
                WindowsSmbInventory.Describe(current.Row).Fingerprint() == revision;

            var before = observe(query.Name);
            if (!Matches(before, expected.Before) || !before!.Healthy || before.Generation != original.Generation)
                return PermissionOutcome.Conflict;
            dispatched = true;
            if (!set(before, candidate.Plan.Descriptor)) return PermissionOutcome.Unknown;
            acknowledged = true;
            var after = observe(query.Name);
            if (!Matches(after, expected.After)) return PermissionOutcome.ReconciliationRequired;
            if (after!.Healthy) return PermissionOutcome.Committed;

            // Only compensate a persistent health failure on our exact post-image.
            var confirm = observe(query.Name);
            if (!Matches(confirm, expected.After) || confirm!.Generation != after.Generation)
                return PermissionOutcome.ReconciliationRequired;
            if (confirm.Healthy) return PermissionOutcome.Committed;
            if (!set(confirm, original.Row.Descriptor!)) return PermissionOutcome.ReconciliationRequired;
            var restored = observe(query.Name);
            return Matches(restored, expected.Before) && restored!.Healthy
                ? PermissionOutcome.Compensated : PermissionOutcome.ReconciliationRequired;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Security.Principal.IdentityNotMappedException)
        {
            return acknowledged ? PermissionOutcome.ReconciliationRequired :
                dispatched ? PermissionOutcome.Unknown : PermissionOutcome.Conflict;
        }
    }
}

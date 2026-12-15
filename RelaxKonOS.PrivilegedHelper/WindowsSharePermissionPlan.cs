using System.Runtime.Versioning;
using System.Security.Principal;
using RelaxKonOS.Protocol.FileServices;

namespace RelaxKonOS.PrivilegedHelper;

internal sealed record WindowsGrantChange(string Sid, FileShareAccess? Before, FileShareAccess? After);

[SupportedOSPlatform("windows")]
internal sealed record WindowsSharePermissionPlan(byte[] Descriptor, string ExpectedFingerprint, string ResultFingerprint)
{
    // This pure planning step never grants ownership or authorization. The caller supplies a fresh 502 row.
    internal static WindowsSharePermissionPlan? Prepare(WindowsShareRow row, string expectedFingerprint,
        IReadOnlyList<WindowsGrantChange> changes)
    {
        if (changes is not { Count: > 0 and <= 128 } || row.Type != 0 || string.IsNullOrWhiteSpace(row.Name) ||
            row.Name.EndsWith('$') || string.IsNullOrWhiteSpace(row.Path)) return null;

        var original = WindowsSmbInventory.Describe(row);
        if (!original.PermissionProjectionLossless || original.Fingerprint() is not { } revision ||
            revision != expectedFingerprint) return null;

        var permissions = original.Share.Permissions.ToDictionary(p => p.Principal, p => p.Access, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            if (change is null || !CanonicalSid(change.Sid) || !seen.Add(change.Sid) ||
                change.Before == change.After || change.After is { } access && !Enum.IsDefined(access)) return null;
            FileShareAccess? current = permissions.TryGetValue(change.Sid, out var value) ? value : null;
            if (current != change.Before) return null;
            if (change.After is { } replacement) permissions[change.Sid] = replacement;
            else permissions.Remove(change.Sid);
        }

        // Empty DACL and guest policy need separate review semantics.
        if (permissions.Count is 0 or > 128) return null;
        var grants = permissions.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new FileSharePermissionDto(pair.Key, pair.Value)).ToArray();
        var bytes = WindowsSmbShareSecurity.CreateDescriptor(grants.Select(p =>
            new Protocol.Privileged.SmbSharePermissionRequest(p.Principal, p.Access.ToString())).ToArray(), false, false);
        var candidate = WindowsSmbInventory.Describe(row with { Descriptor = bytes });
        return candidate.PermissionProjectionLossless && candidate.Share.Permissions.SequenceEqual(grants) &&
            candidate.Fingerprint() is { } result && result != revision
            ? new(bytes, revision, result) : null;
    }

    private static bool CanonicalSid(string sid)
    {
        if (sid is not { Length: > 0 and <= 256 } || !sid.StartsWith("S-1-", StringComparison.Ordinal)) return false;
        try
        {
            var value = new SecurityIdentifier(sid);
            return value.Value == sid && !value.IsWellKnown(WellKnownSidType.AnonymousSid) &&
                !value.IsWellKnown(WellKnownSidType.BuiltinGuestsSid);
        }
        catch (ArgumentException) { return false; }
    }
}

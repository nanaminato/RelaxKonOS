using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

[SupportedOSPlatform("windows")]
internal sealed record WindowsShareCreationPlan(byte[] Descriptor, SmbWindowsCreationEvidence Evidence)
{
    internal static WindowsShareCreationPlan? Prepare(SmbManagedShareRequest request, string policy,
        Func<string, bool> resolves)
    {
        if (!request.Enabled || request.Id != request.Name || request.Name is not { Length: > 0 and <= 80 } ||
            request.Name.EndsWith('$') || request.Permissions is not { Count: <= 128 } ||
            request.Permissions.Count == 0 && !request.GuestAllowed || policy is not { Length: 64 } ||
            !policy.All(Uri.IsHexDigit)) return null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var grant in request.Permissions)
        {
            if (grant is null || grant.Access is not ("Read" or "ReadWrite") ||
                request.ReadOnly && grant.Access == "ReadWrite" || !seen.Add(grant.Principal) ||
                !WindowsSharePermissionPlan.CanonicalSid(grant.Principal) || !resolves(grant.Principal)) return null;
        }
        var descriptor = WindowsSmbShareSecurity.CreateDescriptor(request.Permissions, request.ReadOnly, request.GuestAllowed);
        var candidate = WindowsSmbInventory.Describe(new(request.Name, request.Path, 0, request.Description, descriptor));
        if (candidate.Fingerprint() is not { } fingerprint) return null;
        var proof = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "windows-smb-create-1", request, policy, fingerprint
        })));
        return new(descriptor, new(fingerprint, proof));
    }
}

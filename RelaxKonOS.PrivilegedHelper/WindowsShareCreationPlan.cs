using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

[SupportedOSPlatform("windows")]
internal sealed record WindowsShareCreationPlan(byte[] Descriptor, SmbWindowsCreationEvidence Evidence)
{
    internal static WindowsShareCreationPlan? Prepare(SmbManagedShareRequest request, string policy,
        string directoryIdentity, WindowsShareGeneration generation, Func<string, bool> resolves)
    {
        if (!generation.Valid || !request.Enabled || request.Id != request.Name || request.Name is not { Length: > 0 and <= 80 } ||
            request.Name.EndsWith('$') || request.Permissions is not { Count: <= 128 } ||
            request.Permissions.Count == 0 && !request.GuestAllowed || policy is not { Length: 64 } ||
            !policy.All(Uri.IsHexDigit) || directoryIdentity is not { Length: 64 } || !directoryIdentity.All(Uri.IsHexDigit)) return null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var grant in request.Permissions)
        {
            if (grant is null || grant.Access is not ("Read" or "ReadWrite") ||
                request.ReadOnly && grant.Access == "ReadWrite" || !seen.Add(grant.Principal) ||
                !WindowsSharePermissionPlan.CanonicalSid(grant.Principal) || !resolves(grant.Principal)) return null;
        }
        var descriptor = WindowsSmbShareSecurity.CreateDescriptor(request.Permissions, request.ReadOnly, request.GuestAllowed);
        var candidate = WindowsSmbInventory.Describe(new(request.Name, request.Path, 0, request.Description, descriptor, directoryIdentity));
        if (candidate.Fingerprint() is not { } fingerprint) return null;
        var proof = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "windows-smb-create-3", request, policy, fingerprint, directoryIdentity, generation
        })));
        return new(descriptor, new(fingerprint, proof, directoryIdentity));
    }
}

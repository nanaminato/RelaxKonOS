using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.FileServices;

// One key per host endpoint lifetime. No lookup table, client path, or persisted bearer grant.
// A signed target digest can be checked against a fresh authorized inventory after verifying scope.
internal sealed partial class ShareReferences(TimeProvider clock)
{
    private readonly byte[] _secret = RandomNumberGenerator.GetBytes(32);
    private const int Payload = 8 + 16 + 32;
    private const int Length = Payload + 32;

    internal Observation<FileShareItem> Bind(ObservationScope scope, Observation<FileShareItem> observation)
    {
        var generation = RandomNumberGenerator.GetBytes(16);
        var timestamp = clock.GetUtcNow().ToUnixTimeSeconds();
        return observation with
        {
            Items = observation.Items.Select(item =>
            {
                var bytes = new byte[Length];
                BinaryPrimitives.WriteInt64BigEndian(bytes, timestamp);
                generation.CopyTo(bytes, 8);
                Target(item).CopyTo(bytes, 24);
                Sign(scope, bytes).CopyTo(bytes, Payload);
                return item with { Resource = item.Resource with { ResourceKey = "sh_" + WebEncoders.Base64UrlEncode(bytes) } };
            }).ToArray()
        };
    }

    internal bool Valid(ObservationScope scope, string reference)
    {
        if (reference.Length != 121 || !reference.StartsWith("sh_", StringComparison.Ordinal)) return false;
        byte[] bytes;
        try { bytes = WebEncoders.Base64UrlDecode(reference[3..]); }
        catch (FormatException) { return false; }
        if (bytes.Length != Length || WebEncoders.Base64UrlEncode(bytes) != reference[3..] ||
            !CryptographicOperations.FixedTimeEquals(bytes.AsSpan(Payload), Sign(scope, bytes))) return false;
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        var issued = BinaryPrimitives.ReadInt64BigEndian(bytes);
        return issued <= now && issued > now - 300;
    }

    internal FileShareItem? Resolve(ObservationScope scope, string reference, Observation<FileShareItem> live)
    {
        if (!Valid(scope, reference)) return null;
        var bytes = WebEncoders.Base64UrlDecode(reference[3..]);
        FileShareItem? found = null;
        foreach (var item in live.Items)
        {
            if (!CryptographicOperations.FixedTimeEquals(bytes.AsSpan(24, 32), Target(item))) continue;
            if (found != null) return null;
            found = item;
        }
        return found;
    }

    internal DateTimeOffset ExpiresAt(string reference) => DateTimeOffset.FromUnixTimeSeconds(
        BinaryPrimitives.ReadInt64BigEndian(WebEncoders.Base64UrlDecode(reference[3..])) + 300);

    // The signed reference in the intent already binds host, session and observation generation.
    internal string ReviewId(ShareChangeIntent intent, RelaxKonOS.Protocol.UserExecution.DirectorySecurityEvidence? directory,
        RelaxKonOS.Protocol.Privileged.SmbLinuxPatchEvidence? evidence,
        RelaxKonOS.Protocol.Privileged.SmbWindowsRemarkEvidence? remark,
        IReadOnlyList<SharePropertyDifference> changes, IReadOnlyList<string> blockers, SharePatchPlan? plan,
        RelaxKonOS.Protocol.Privileged.SmbWindowsCreationEvidence? creation = null) =>
        "sr_" + WebEncoders.Base64UrlEncode(HMACSHA256.HashData(_secret,
            JsonSerializer.SerializeToUtf8Bytes(new { Version = 5, creation, plan?.Ownership, intent, directory, evidence, remark, changes, blockers, plan?.PlatformProof, plan?.ExpectedAfterRevision })));

    internal string PermissionReviewId(string shareRef, SharePermissionIntent intent, WindowsSmbOwnershipRecord ownership,
        RelaxKonOS.Protocol.Privileged.SmbWindowsPermissionsEvidence evidence, ActionDecision apply) =>
        "sp_" + WebEncoders.Base64UrlEncode(HMACSHA256.HashData(_secret,
            JsonSerializer.SerializeToUtf8Bytes(new { Domain = "smb-permissions-review-1", shareRef, intent, ownership, evidence, apply })));

    private byte[] Sign(ObservationScope scope, byte[] bytes) =>
        HMACSHA256.HashData(_secret, JsonSerializer.SerializeToUtf8Bytes(new
        {
            scope.HostId, scope.SubjectId, scope.WorkspaceId, scope.DeviceId, scope.SessionId,
            scope.AppId, scope.Policy.ReadPolicy, scope.Execution, Data = bytes[..Payload]
        }));

    private byte[] Target(FileShareItem item) =>
        HMACSHA256.HashData(_secret, JsonSerializer.SerializeToUtf8Bytes(new
        {
            item.Resource.ProviderId, item.Resource.Value.Id, item.Resource.Value.Name, item.Resource.Value.Path,
            item.Resource.Revision, item.Ownership, item.Resource.Value.Drifted, item.SharePermissionsReadable, item.ShareAcl
        }));
}

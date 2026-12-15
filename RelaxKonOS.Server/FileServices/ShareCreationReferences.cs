using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.FileServices;

internal sealed record ShareCreationTarget(ShareCreationLocation Location, DirectorySecurityEvidence Directory);

internal sealed partial class ShareReferences
{
    private readonly byte[] _directoryKey = RandomNumberGenerator.GetBytes(32);

    // The name space includes ownership coverage even when no native rows exist.
    internal static string? CreationRevision(Observation<FileShareItem> inventory, string name)
    {
        if (inventory.Summary.Outcome != ObservationOutcome.Complete ||
            !inventory.Summary.Sources.Select(s => s.SourceId).ToHashSet(StringComparer.Ordinal)
                .SetEquals(["windows.netshare", "windows.ownership"])) return null;
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes, new UTF8Encoding(false, true), leaveOpen: true);
        writer.Write("windows-smb-create-1");
        writer.Write(inventory.Items.Count);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
        foreach (var item in inventory.Items.OrderBy(i => i.Resource.Value.Name, StringComparer.Ordinal))
        {
            var resource = item.Resource;
            var share = resource.Value;
            if (resource.ProviderId != "windows.netshare" || share.Name != share.Id ||
                string.IsNullOrWhiteSpace(share.Name) || !names.Add(share.Name) ||
                resource.Revision is not { Length: 64 } digest || !digest.All(Uri.IsHexDigit)) return null;
            writer.Write(share.Name);
            writer.Write(Convert.FromHexString(digest));
            writer.Write((int)item.Ownership);
            writer.Write(share.Drifted);
        }
        writer.Flush();
        return Convert.ToHexString(SHA256.HashData(bytes.GetBuffer().AsSpan(0, checked((int)bytes.Length))));
    }

    internal ShareCreationContext BindCreation(ObservationScope scope, string revision, ShareCreationTarget target)
    {
        var parent = new byte[Length];
        BinaryPrimitives.WriteInt64BigEndian(parent, clock.GetUtcNow().ToUnixTimeSeconds());
        RandomNumberGenerator.Fill(parent.AsSpan(8, 16));
        Convert.FromHexString(revision).CopyTo(parent, 24);
        CreationSignature(scope, parent).CopyTo(parent, Payload);
        var parentRef = "sc_" + WebEncoders.Base64UrlEncode(parent);

        // Bind the encrypted location to this particular issuance, even for identical inventories.
        var plain = JsonSerializer.SerializeToUtf8Bytes(target);
        var encrypted = new byte[28 + plain.Length];
        RandomNumberGenerator.Fill(encrypted.AsSpan(0, 12));
        using var cipher = new AesGcm(_directoryKey, 16);
        cipher.Encrypt(encrypted.AsSpan(0, 12), plain, encrypted.AsSpan(28), encrypted.AsSpan(12, 16), parent);
        return new(parentRef, revision, "sd_" + WebEncoders.Base64UrlEncode(encrypted), ExpiresAt(parentRef));
    }

    internal ShareCreationTarget? ResolveCreation(ObservationScope scope, string parentRef, string revision, string directoryRef)
    {
        if (parentRef is not { Length: 121 } || !parentRef.StartsWith("sc_", StringComparison.Ordinal) ||
            directoryRef is not { Length: > 40 and <= 40000 } || !directoryRef.StartsWith("sd_", StringComparison.Ordinal))
            return null;
        try
        {
            var parent = WebEncoders.Base64UrlDecode(parentRef[3..]);
            if (parent.Length != Length || WebEncoders.Base64UrlEncode(parent) != parentRef[3..] ||
                !CryptographicOperations.FixedTimeEquals(parent.AsSpan(Payload), CreationSignature(scope, parent)) ||
                Convert.ToHexString(parent.AsSpan(24, 32)) != revision) return null;
            var issued = BinaryPrimitives.ReadInt64BigEndian(parent);
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            if (issued > now || now - issued >= 300) return null;
            var encrypted = WebEncoders.Base64UrlDecode(directoryRef[3..]);
            if (encrypted.Length <= 28 || WebEncoders.Base64UrlEncode(encrypted) != directoryRef[3..]) return null;
            var plain = new byte[encrypted.Length - 28];
            using var cipher = new AesGcm(_directoryKey, 16);
            cipher.Decrypt(encrypted.AsSpan(0, 12), encrypted.AsSpan(28), encrypted.AsSpan(12, 16), plain, parent);
            return JsonSerializer.Deserialize<ShareCreationTarget>(plain);
        }
        catch (Exception e) when (e is FormatException or CryptographicException or JsonException) { return null; }
    }

    private byte[] CreationSignature(ObservationScope scope, byte[] parent) =>
        HMACSHA256.HashData(_secret.AsSpan(), [.. "smb-create-1"u8, .. Sign(scope, parent)]);
}

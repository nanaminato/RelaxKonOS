using System.Text.Json;

namespace RelaxKonOS.Protocol.Stateless;

// Client-side structural checks only. The Server authenticates the manifest and payload.
public static class DefinitionEnvelope
{
    private sealed record Envelope(BusinessStateBundleManifest Manifest, string Nonce, string Tag, string Ciphertext);
    private static readonly JsonSerializerOptions Options = new()
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    private static int BinaryLength(string encoded)
    {
        var value = Convert.FromBase64String(encoded);
        if (Convert.ToBase64String(value) != encoded) throw new InvalidDataException();
        return value.Length;
    }

    public static BusinessStateBundleManifest Inspect(byte[] bytes, int limit)
    {
        if (bytes is not { Length: > 0 } || bytes.Length > limit) throw new InvalidDataException();
        var envelope = JsonSerializer.Deserialize<Envelope>(bytes, Options);
        if (envelope?.Manifest is not { RevocationWatermark: 0 } manifest ||
            !Guid.TryParseExact(manifest.HostId, "D", out var host) || host == Guid.Empty ||
            BinaryLength(envelope.Nonce) != 12 || BinaryLength(envelope.Tag) != 16 ||
            BinaryLength(envelope.Ciphertext) == 0) throw new InvalidDataException();
        return manifest;
    }

    public static byte[] Snapshot(byte[] bytes, int limit, string domain)
    {
        if (bytes == null || bytes.Length > limit) throw new InvalidDataException();
        var copy = bytes.ToArray();
        if (Inspect(copy, limit).Domain != domain) throw new InvalidDataException();
        return copy;
    }
}

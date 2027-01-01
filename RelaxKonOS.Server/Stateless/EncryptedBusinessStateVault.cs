using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Stateless;

namespace RelaxKonOS.Server.Stateless;

internal enum StateRestoreOutcome { Restored = 1, KeyUnavailable = 2, IntegrityFailed = 3, RevocationConflict = 4, ScopeMismatch = 5 }

internal sealed record EncryptedStateBundle(BusinessStateBundleManifest Manifest, byte[] Nonce, byte[] Tag, byte[] Ciphertext);
internal sealed record StateRestoreResult<T>(StateRestoreOutcome Outcome, T? Value) where T : class;

// Authenticated, domain-separated export/recovery vault for P4 necessary business state (C01-C08).
// Uses an independently managed 32-byte recovery key; never fabricates a replacement key on loss,
// and enforces monotonic revocation watermarks so older backups never revive revoked credentials.
internal static class EncryptedBusinessStateVault
{
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal static bool ValidKey(ReadOnlySpan<byte> key) =>
        key.Length == 32 && key.IndexOfAnyExcept((byte)0) >= 0;

    internal static string KeyFingerprint(ReadOnlySpan<byte> key)
    {
        if (key.Length != 32) throw new ArgumentException(nameof(key));
        return Convert.ToHexString(SHA256.HashData(key));
    }

    private static byte[] Aad(BusinessStateBundleManifest m) =>
        JsonSerializer.SerializeToUtf8Bytes(new { Purpose = "RelaxKonOS/P4/state", Manifest = m }, Json);

    internal static byte[] Encode(EncryptedStateBundle bundle) => JsonSerializer.SerializeToUtf8Bytes(bundle, Json);

    internal static EncryptedStateBundle Decode(ReadOnlySpan<byte> data) =>
        JsonSerializer.Deserialize<EncryptedStateBundle>(data, Json) ?? throw new JsonException();

    internal static EncryptedStateBundle Export<T>(
        string domain, string hostId, Guid subjectId, long revocationWatermark,
        ReadOnlySpan<byte> recoveryKey, T payload, DateTimeOffset? now = null) where T : class
    {
        if (!ValidKey(recoveryKey))
            throw new ArgumentException("Expected a nonzero 32-byte recovery key.", nameof(recoveryKey));
        var plain = JsonSerializer.SerializeToUtf8Bytes(payload, Json);
        try
        {
            var manifest = new BusinessStateBundleManifest(
                Guid.NewGuid(), domain, hostId, subjectId, now ?? DateTimeOffset.UtcNow,
                KeyFingerprint(recoveryKey), Convert.ToHexString(SHA256.HashData(plain)),
                revocationWatermark, 1);
            manifest.OnDeserialized();
            var nonce = RandomNumberGenerator.GetBytes(12);
            var tag = new byte[16];
            var cipher = new byte[plain.Length];
            using var aes = new AesGcm(recoveryKey, 16);
            aes.Encrypt(nonce, plain, cipher, tag, Aad(manifest));
            return new(manifest, nonce, tag, cipher);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal static StateRestoreResult<T> Restore<T>(
        EncryptedStateBundle bundle, string expectedDomain, string expectedHostId, Guid expectedSubjectId,
        long currentRevocationWatermark, ReadOnlySpan<byte> recoveryKey) where T : class
    {
        if (bundle?.Manifest is null || bundle.Ciphertext is not { Length: > 0 })
            return new(StateRestoreOutcome.IntegrityFailed, null);
        try { bundle.Manifest.OnDeserialized(); }
        catch (JsonException) { return new(StateRestoreOutcome.IntegrityFailed, null); }

        var m = bundle.Manifest;
        if (m.Domain != expectedDomain || m.HostId != expectedHostId || m.SubjectId != expectedSubjectId)
            return new(StateRestoreOutcome.ScopeMismatch, null);
        if (!ValidKey(recoveryKey) || KeyFingerprint(recoveryKey) != m.KeyFingerprint)
            return new(StateRestoreOutcome.KeyUnavailable, null);
        if (m.RevocationWatermark < currentRevocationWatermark)
            return new(StateRestoreOutcome.RevocationConflict, null);
        if (bundle.Nonce is not { Length: 12 } || bundle.Tag is not { Length: 16 })
            return new(StateRestoreOutcome.IntegrityFailed, null);

        var plain = new byte[bundle.Ciphertext.Length];
        try
        {
            using var aes = new AesGcm(recoveryKey, 16);
            aes.Decrypt(bundle.Nonce, bundle.Ciphertext, bundle.Tag, plain, Aad(m));
            if (Convert.ToHexString(SHA256.HashData(plain)) != m.PayloadDigest)
                return new(StateRestoreOutcome.IntegrityFailed, null);
            var value = JsonSerializer.Deserialize<T>(plain, Json);
            return value == null ? new(StateRestoreOutcome.IntegrityFailed, null) : new(StateRestoreOutcome.Restored, value);
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            return new(StateRestoreOutcome.IntegrityFailed, null);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
}

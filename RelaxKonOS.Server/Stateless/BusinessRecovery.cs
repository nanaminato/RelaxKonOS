using System.Security.Cryptography;
using RelaxKonOS.Server.Domain;

namespace RelaxKonOS.Server.Stateless;

/// <summary>Operator-owned binding survives a reset of the platform database. The caller
/// supplies only the authenticated canonical user. Neither IDs nor key paths come from HTTP.</summary>
internal sealed class BusinessRecovery(string hostId, Guid subjectId, byte[] key) : IDisposable
{
    public string HostId { get; } = hostId;
    public Guid SubjectId { get; } = subjectId;
    public ReadOnlySpan<byte> Key => key;
    public void Dispose() => CryptographicOperations.ZeroMemory(key);

    // Portable definitions do not have a credential revocation ledger. Never
    // consume a credential generation here or discard one during re-export.
    internal StateRestoreResult<T> RestoreDefinition<T>(ReadOnlySpan<byte> data, string domain) where T : class
    {
        var bundle = EncryptedBusinessStateVault.Decode(data);
        if (bundle.Manifest is { RevocationWatermark: > 0 })
            return new(StateRestoreOutcome.RevocationConflict, null);
        return EncryptedBusinessStateVault.Restore<T>(bundle, domain, HostId, SubjectId, 0, Key);
    }

    internal bool StillBound(IConfiguration config, User? user)
    {
        using var current = Open(config, user);
        return current != null && current.HostId == HostId && current.SubjectId == SubjectId &&
            CryptographicOperations.FixedTimeEquals(Key, current.Key);
    }

    public static BusinessRecovery? Open(IConfiguration config, User? user)
    {
        if (user is null || user.IdentityReviewRequired || string.IsNullOrWhiteSpace(user.Username) ||
            string.IsNullOrWhiteSpace(user.PlatformIdentity) || user.PlatformIdentity.Contains(':')) return null;
        var root = config.GetSection("BusinessRecovery");
        var binding = root.GetSection($"Subjects:{user.Platform}:{user.PlatformIdentity}");
        var path = binding["KeyFile"];
        if (!Guid.TryParseExact(root["HostId"], "D", out var host) || host == Guid.Empty ||
            binding["Username"] != user.Username ||
            !Guid.TryParseExact(binding["SubjectId"], "D", out var subject) || subject == Guid.Empty ||
            string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;

        // The vault binds the subject, not the UID/SID. Even a stale second binding
        // must not let another login decrypt this subject's artifacts.
        if (root.GetSection("Subjects").GetChildren().SelectMany(platform => platform.GetChildren())
            .Any(entry => !string.Equals(entry.Path, binding.Path, StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParseExact(entry["SubjectId"], "D", out var other) && other == subject)) return null;

        var bytes = new byte[32];
        var accepted = false;
        try
        {
            new BusinessRecoveryKeyFile(Path.GetDirectoryName(path)!).Read(path, bytes);
            if (!EncryptedBusinessStateVault.ValidKey(bytes)) return null;
            accepted = true;
            return new BusinessRecovery(host.ToString("D"), subject, bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Security.SecurityException or System.Security.Principal.IdentityNotMappedException)
        {
            return null;
        }
        finally
        {
            if (!accepted) CryptographicOperations.ZeroMemory(bytes);
        }
    }
}

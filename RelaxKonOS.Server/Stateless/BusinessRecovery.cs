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

        var bytes = new byte[32];
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return null;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(file.SafeFileHandle) &
                ~(UnixFileMode.UserRead | UnixFileMode.UserWrite)) != 0) return null;
            if (file.Length != bytes.Length) return null;
            file.ReadExactly(bytes);
            return new BusinessRecovery(host.ToString("D"), subject, bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            CryptographicOperations.ZeroMemory(bytes);
            return null;
        }
    }
}

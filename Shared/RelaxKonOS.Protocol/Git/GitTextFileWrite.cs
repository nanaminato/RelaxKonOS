using System.Security.Cryptography;

namespace RelaxKonOS.Protocol.Git;

/// <summary>A bounded, conditional write executed under the effective host user.</summary>
public static class GitTextFileWrite
{
    public const int MaximumBytes = 256 * 1024;

    public static string Version(ReadOnlySpan<byte> content) => Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

    /// <summary>Returns false on a version mismatch or exclusive-open conflict. Never creates a new file.</summary>
    public static bool ReplaceIfVersion(string path, byte[] content, string expectedVersion) =>
        Files.ConditionalFileWrite.ReplaceBounded(path, content, expectedVersion, MaximumBytes);
}

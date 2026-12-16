using System.Security.Cryptography;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.UserExecution;

namespace RelaxKonOS.Protocol.Files;

/// <summary>Null ExpectedVersion creates a new file exclusively; a SHA-256 replaces that version.</summary>
public sealed record ConditionalFileWriteRequest(
    [property: JsonPropertyName("path"), JsonRequired] string Path,
    [property: JsonPropertyName("content"), JsonRequired] byte[] Content,
    [property: JsonPropertyName("expectedVersion"), JsonRequired] string? ExpectedVersion);
public sealed record ConditionalFileWriteResult([property: JsonPropertyName("version"), JsonRequired] string Version);

/// <summary>Byte-preserving editor writes within the effective-user transport budget.</summary>
public static class ConditionalFileWrite
{
    public const int MaximumBytes = UserExecutionProtocol.MaximumFileContentBytes;
    // Base64 content plus bounded path and JSON metadata.
    public const int MaximumRequestBytes = UserExecutionProtocol.MaximumRequestBytes;

    public static bool ReplaceIfVersion(string path, byte[] content, string expectedVersion) =>
        ReplaceBounded(path, content, expectedVersion, MaximumBytes);

    // Hold one handle from checksum through flush. In-place writes are not crash-atomic.
    internal static bool ReplaceBounded(string path, byte[] content, string expectedVersion, int limit)
    {
        if (content.Length > limit || expectedVersion is null || expectedVersion.Length != 64
            || !expectedVersion.All(Uri.IsHexDigit))
            throw new ArgumentException("Invalid conditional file write.");
        using var file = TryOpenExclusive(path);
        if (file is null) return false;
        return ReplaceOpened(file, content, expectedVersion, limit);
    }

    internal static bool ReplaceOpened(FileStream file, byte[] content, string expectedVersion, int limit)
    {
        if (content.Length > limit || expectedVersion is not { Length: 64 } || !expectedVersion.All(Uri.IsHexDigit))
            throw new ArgumentException("Invalid conditional file write.");
        if (file.Length > limit) throw new InvalidDataException("File exceeds the editor limit.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[8192];
        int count;
        while ((count = file.Read(buffer)) > 0)
        {
            if (file.Position > limit) throw new InvalidDataException("File exceeds the editor limit.");
            hash.AppendData(buffer, 0, count);
        }
        if (!hash.GetHashAndReset().AsSpan().SequenceEqual(Convert.FromHexString(expectedVersion))) return false;
        file.Position = 0;
        file.Write(content);
        file.SetLength(content.Length);
        file.Flush(flushToDisk: true);
        return true;
    }

    private static FileStream? TryOpenExclusive(string path)
    {
        // Only a failed open proves that this attempt could not have written any bytes.
        // A lock error during write, truncate or flush must still propagate for verification.
        try { return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) when (OperatingSystem.IsWindows()
            ? (error.HResult & 0xffff) is 32 or 33 // sharing or lock violation
            : OperatingSystem.IsLinux() && error.HResult == 11) // EAGAIN on exclusive lock
        {
            return null;
        }
    }
}

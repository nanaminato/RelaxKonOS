using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

internal static partial class SquidOperations
{
    [SupportedOSPlatform("linux")]
    private static async Task<PrivilegedOperationResult> ObservePublicationAsync(Guid id)
    {
        var path = PublicationPath(id);
        EnsurePlainProtectedPath(path);
        if (File.Exists(PendingPath) || !File.Exists(path)) return UnknownPublication();
        var record = ReadPublication(path, id);
        return record.Receipt is { } receipt && receipt.ObservedHash == await ReadConfigurationHashAsync()
            ? new PrivilegedOperationResult(true, SquidPublicationReceipt: receipt) : UnknownPublication();
    }

    private static string PublicationPath(Guid id) => Path.Combine(PublicationDirectory, id.ToString("N") + ".json");

    private static PublicationRecord ReadPublication(string path, Guid id)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is 0 or > 4096) throw new IOException("Invalid Squid publication record size.");
        var record = JsonSerializer.Deserialize<PublicationRecord>(stream);
        if (record is null || record.OperationId != id || !ValidHash(record.CandidateHash) || !ValidHash(record.PreviousHash)
            || record.Receipt is { } receipt && (receipt.OperationId != id || receipt.CandidateHash != record.CandidateHash
                || receipt.ObservedHash != (receipt.Applied ? record.CandidateHash : record.PreviousHash)))
            throw new IOException("Invalid Squid publication record.");
        return record;
    }


    private static async Task<string> ReadConfigurationHashAsync()
    {
        if (!File.Exists(ConfigurationPath)) return Convert.ToHexStringLower(SHA256.HashData(Array.Empty<byte>()));
        await using var stream = new FileStream(ConfigurationPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > 1024 * 1024) throw new IOException("Invalid Squid configuration size.");
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream));
    }

    [SupportedOSPlatform("linux")]
    private static void WritePublication<T>(string path, T record, bool overwrite)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            }))
            {
                JsonSerializer.Serialize(stream, record);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite);
            LinuxDirectorySync.Flush(Path.GetDirectoryName(path)!);
        }
        finally { File.Delete(temporary); }
    }

    private static PrivilegedOperationResult UnknownPublication() =>
        Failure("squid.recovery.required", PrivilegedProblemCode.RecoveryRequired);
}

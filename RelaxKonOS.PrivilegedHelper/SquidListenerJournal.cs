using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

// One instance per host lease. The key is dedicated to this host and journal,
// provisioned independently of Core. Neither reads nor retries issue new permits.
internal sealed class SquidListenerJournal : IDisposable
{
    internal sealed record Image(SquidPublishIntent Intent, SquidInstance Instance, SquidSourceFile Original)
    {
        public override string ToString() => "Squid recovery image";
    }
    private sealed record Receipt(SquidPublishIntent Intent, SquidPublishResult Result);
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private const string Pending = "pending";
    private const int Limit = 6 * 1024 * 1024;
    private readonly string root;
    private readonly Action verifyRoot;
    private readonly Action<string>? verifyFile;
    private readonly AesGcm cipher;

    internal SquidListenerJournal(string root, ReadOnlySpan<byte> key, Action verifyRoot, Action<string>? verifyFile = null)
    {
        if (key.Length != 32) throw new ArgumentException(nameof(key));
        this.root = root;
        this.verifyRoot = verifyRoot;
        this.verifyFile = verifyFile;
        cipher = new(key, 16);
    }

    public void Dispose() => cipher.Dispose();
    private static string Permit(Guid id) => $"{id:N}.permit";
    private static string Final(Guid id) => $"{id:N}.receipt";
    private static byte[] Context(string name) => Encoding.ASCII.GetBytes("RelaxKonOS/Squid/listener/v1/" + name);
    private void Sync()
    {
        if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(root);
        verifyRoot();
    }

    private void Create<T>(string name, T value)
    {
        verifyRoot();
        var plain = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        try
        {
            if (plain.Length > Limit) throw new IOException();
            var bytes = new byte[28 + plain.Length];
            RandomNumberGenerator.Fill(bytes.AsSpan(0, 12));
            cipher.Encrypt(bytes.AsSpan(0, 12), plain, bytes.AsSpan(28), bytes.AsSpan(12, 16), Context(name));
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (OperatingSystem.IsLinux()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var file = new FileStream(Path.Combine(root, name), options))
            {
                file.Write(bytes);
                file.Flush(true);
            }
            Sync();
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private T? Read<T>(string name) where T : class
    {
        verifyRoot();
        var path = Path.Combine(root, name);
        FileStream file;
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException();
            verifyFile?.Invoke(path);
            file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (FileNotFoundException) { verifyRoot(); return null; }
        using (file)
        {
            if (file.Length is <= 28 or > Limit + 28) throw new IOException();
            var bytes = new byte[file.Length];
            file.ReadExactly(bytes);
            if (file.ReadByte() != -1) throw new IOException();
            var plain = new byte[bytes.Length - 28];
            try
            {
                cipher.Decrypt(bytes.AsSpan(0, 12), bytes.AsSpan(28), bytes.AsSpan(12, 16), plain, Context(name));
                verifyRoot();
                return JsonSerializer.Deserialize<T>(plain, Json) ?? throw new IOException();
            }
            catch (Exception e) when (e is CryptographicException or JsonException) { throw new IOException(); }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
    }

    internal SquidPublishIntent Reserve(string scope, SquidListenerCheck check, string hash, DateTimeOffset expires)
    {
        check.OnDeserialized();
        if (string.IsNullOrWhiteSpace(scope) || scope.Length > 128 || hash.Length != 64 ||
            !hash.All(char.IsAsciiHexDigitUpper) || Read<Image>(Pending) != null) throw new IOException();
        var intent = new SquidPublishIntent(Guid.NewGuid(), scope, check, hash, expires);
        Create(Permit(intent.OperationId), intent);
        if (Lookup(intent) != null) throw new IOException();
        return intent;
    }

    internal SquidPublishResult? Lookup(SquidPublishIntent intent)
    {
        var unknown = new SquidPublishResult(SquidCommitState.Unknown, SquidPublishOutcome.Reconcile);
        try
        {
            var receipt = Read<Receipt>(Final(intent.OperationId));
            if (receipt != null) return receipt.Intent == intent ? receipt.Result : unknown;
            return Read<Image>(Pending) == null && Read<SquidPublishIntent>(Permit(intent.OperationId)) == intent
                ? null : unknown;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return unknown; }
    }

    internal SquidPublishResult Query(string scope, Guid operationId)
    {
        try
        {
            if (Read<Receipt>(Final(operationId)) is { } receipt &&
                receipt.Intent.OperationId == operationId && receipt.Intent.Scope == scope)
                return receipt.Result;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new(SquidCommitState.Unknown, SquidPublishOutcome.Reconcile);
    }

    internal Image? Recovery(SquidPublishIntent intent) =>
        Read<Image>(Pending) is { } image && image.Intent == intent ? image : null;

    internal void Begin(SquidPublishIntent intent, SquidInstance instance, SquidSourceFile original)
    {
        if (Lookup(intent) != null || instance.Identity != intent.Check.Instance ||
            string.IsNullOrEmpty(instance.BinaryStamp) || string.IsNullOrEmpty(instance.Entry) ||
            string.IsNullOrEmpty(original.Stamp)) throw new IOException();
        Create(Pending, new Image(intent, instance, original));
        File.Delete(Path.Combine(root, Permit(intent.OperationId)));
        Sync();
        if (Read<SquidPublishIntent>(Permit(intent.OperationId)) != null || Recovery(intent) is not { } image ||
            image.Instance != instance || image.Original.Identity != original.Identity || image.Original.Stamp != original.Stamp ||
            !image.Original.Bytes.AsSpan().SequenceEqual(original.Bytes)) throw new IOException();
    }

    internal void Finish(SquidPublishIntent intent, SquidPublishResult result)
    {
        if (result is not ((SquidCommitState.Published, SquidPublishOutcome.Verified or SquidPublishOutcome.ConfigurationOnly)
            or (SquidCommitState.NotSubmitted, SquidPublishOutcome.Conflict or SquidPublishOutcome.Denied)
            or (SquidCommitState.Restored, SquidPublishOutcome.Compensated)) ||
            Recovery(intent) == null || Read<SquidPublishIntent>(Permit(intent.OperationId)) != null) throw new IOException();
        Create(Final(intent.OperationId), new Receipt(intent, result));
        if (Lookup(intent) != result) throw new IOException();
        File.Delete(Path.Combine(root, Pending));
        Sync();
    }
}

internal sealed partial class SquidLinuxSource
{
    internal static SquidListenerJournal OpenListenerJournal(ReadOnlySpan<byte> key)
    {
        const string root = "/var/lib/relaxkonos-squid-recovery";
        using var directory = Open(root, true, default);
        var initial = Inspect(directory, true);
        void Verify()
        {
            using var current = Open(root, true, default);
            var metadata = Inspect(current, true);
            if (metadata.Identity != initial.Identity || (metadata.Mode & 0xFFF) != 0x1C0) throw new IOException();
        }
        Verify();
        void VerifyFile(string path)
        {
            using var handle = Open(path, false, default);
            if ((Inspect(handle, false).Mode & 0xFFF) != 0x180) throw new IOException();
        }
        return new(root, key, Verify, VerifyFile);
    }
}

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RelaxKonOS.Server.Tunnels;

// A server-selected service, never a profile name or a caller-supplied file path.
internal sealed record FrpcTarget(FrpcOwner Owner, string Service);

internal enum FrpcCommitState { NotSubmitted, Unknown, Published, Restored }
internal enum FrpcPublishOutcome { Denied, Conflict, Invalid, Verified, Compensated, Reconcile }
internal sealed record FrpcPublishResult(FrpcCommitState Commit, FrpcPublishOutcome Outcome);

internal sealed record FrpcTrafficRequest(Guid Nonce, FrpcTarget Target, string Revision);

// A trusted probe correlates a fresh request at the target tunnel and controlled origin.
// Process liveness or log lines alone cannot prove end-to-end tunnel connectivity.
internal sealed record FrpcTrafficEvidence(FrpcTrafficRequest Request, bool ProxyWitness, bool OriginWitness)
{
    internal bool Matches(FrpcTrafficRequest expected) =>
        Request == expected && ProxyWitness && OriginWitness;
}

internal sealed record FrpcActiveFile(string Identity, string Revision, byte[] Bytes)
{
    public override string ToString() => "Private frpc active file";
}

// Host-side encrypted recovery journal independent of the platform SQLite ledger.
internal sealed class FrpcRecoveryJournal : IDisposable
{
    internal sealed record IntentRecord(Guid OperationId, string Scope, FrpcTarget Target,
        string ExpectedRevision, string CandidateHash);
    internal sealed record Image(IntentRecord Intent, FrpcActiveFile Original)
    {
        public override string ToString() => "Frpc recovery image";
    }
    private sealed record Receipt(IntentRecord Intent, FrpcPublishResult Result);

    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private const string Pending = "pending";
    private const int Limit = 4 * 1024 * 1024;
    private readonly string root;
    private readonly Action verifyRoot;
    private readonly AesGcm cipher;

    internal FrpcRecoveryJournal(string root, ReadOnlySpan<byte> key, Action verifyRoot)
    {
        if (key.Length != 32) throw new ArgumentException(nameof(key));
        this.root = root;
        this.verifyRoot = verifyRoot;
        cipher = new(key, 16);
    }

    public void Dispose() => cipher.Dispose();
    private static string Final(Guid id) => $"{id:N}.receipt";
    private static byte[] Context(string name) => Encoding.ASCII.GetBytes("RelaxKonOS/Frpc/publish/v1/" + name);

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
            verifyRoot();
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

    internal FrpcPublishResult? Lookup(IntentRecord intent)
    {
        var unknown = new FrpcPublishResult(FrpcCommitState.Unknown, FrpcPublishOutcome.Reconcile);
        try
        {
            var receipt = Read<Receipt>(Final(intent.OperationId));
            if (receipt != null) return receipt.Intent == intent ? receipt.Result : unknown;
            return Read<Image>(Pending) == null ? null : unknown;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return unknown; }
    }

    internal FrpcPublishResult Query(string scope, Guid operationId)
    {
        try
        {
            if (Read<Receipt>(Final(operationId)) is { } receipt &&
                receipt.Intent.OperationId == operationId && receipt.Intent.Scope == scope)
                return receipt.Result;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new(FrpcCommitState.Unknown, FrpcPublishOutcome.Reconcile);
    }

    internal Image? Recovery(IntentRecord intent) =>
        Read<Image>(Pending) is { } image && image.Intent == intent ? image : null;

    internal void Begin(IntentRecord intent, FrpcActiveFile original)
    {
        if (Lookup(intent) != null || string.IsNullOrEmpty(original.Identity) ||
            original.Revision != intent.ExpectedRevision || original.Bytes.Length == 0)
            throw new IOException();
        Create(Pending, new Image(intent, original));
        if (Recovery(intent) is not { } saved || saved.Original.Identity != original.Identity ||
            saved.Original.Revision != original.Revision ||
            !saved.Original.Bytes.AsSpan().SequenceEqual(original.Bytes))
            throw new IOException();
    }

    internal void Finish(IntentRecord intent, FrpcPublishResult result)
    {
        if (result is not ((FrpcCommitState.Published, FrpcPublishOutcome.Verified)
            or (FrpcCommitState.NotSubmitted, FrpcPublishOutcome.Conflict or FrpcPublishOutcome.Denied or FrpcPublishOutcome.Invalid)
            or (FrpcCommitState.Restored, FrpcPublishOutcome.Compensated)) ||
            Recovery(intent) == null)
            throw new IOException();
        Create(Final(intent.OperationId), new Receipt(intent, result));
        File.Delete(Path.Combine(root, Pending));
        verifyRoot();
    }
}

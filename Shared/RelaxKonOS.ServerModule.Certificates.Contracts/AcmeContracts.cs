using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using RelaxKonOS.Protocol.Certificates;

namespace RelaxKonOS.ServerModule.Certificates.Contracts;

public sealed record AcmeExecutionPorts(string DirectoryUrl, string? StorageRoot, SemaphoreSlim AccountGate,
    Func<Uri, string, AcmeAccountPublicKey, string?, CancellationToken, Task> RecordAccount,
    Action<string> RequireVacantChallenge,
    Func<bool, string, string, CancellationToken, Task> PutChallenge,
    Func<bool, string, WebRootChallengeFile?, CancellationToken, Task> RemoveChallenge,
    HttpMessageHandler AccountTransport,
    Func<Uri, HttpClient>? CreateHttpClient);

// Persist only the public identity of the key which the CA accepted. Never accept a
// file name from an operation record when locating private material for restoration.
public sealed record AcmeAccountPublicKey(string Sha256)
{
    public static string AccountId(Uri directory) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(directory.AbsoluteUri)))[..32];

    public static string KeyPath(string root, Uri directory) =>
        Path.Combine(Path.GetFullPath(root), "acme", AccountId(directory)[..24], "account.key");

    public static AcmeAccountPublicKey FromPem(ReadOnlySpan<char> input)
    {
        var pem = input.Trim();
        var fields = PemEncoding.Find(pem);
        if (fields.Location.GetOffsetAndLength(pem.Length) != (0, pem.Length))
            throw new InvalidDataException();
        using var key = ECDsa.Create();
        key.ImportFromPem(pem);
        if (key.KeySize != 256 || !pem[fields.Label].EndsWith("PRIVATE KEY", StringComparison.Ordinal))
            throw new InvalidDataException();
        return new(Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo())));
    }
}

public sealed class AcmeCheckpointException() : Exception("ACME checkpoint could not be persisted.");
public sealed class AcmeCleanupException(bool ownershipConflict) : Exception("ACME challenge cleanup could not be confirmed.")
{
    public bool OwnershipConflict { get; } = ownershipConflict;
}

public sealed class CertificateOperationException(string problemCode, Exception? inner = null) : Exception(problemCode, inner)
{
    public string ProblemCode { get; } = problemCode;
}

public enum AcmeAccountAccess { ExistingOnly, AllowRegistration }

public interface IAcmeService
{
    Task<CertificateMaterial> IssueAsync(AcmeAccountAccess access, Guid certificateId, IReadOnlyList<string> domains, CertificateChallengeType challengeType,
        CertificateKeyAlgorithm keyAlgorithm, string contactEmail, CancellationToken cancellationToken,
        Func<AcmeOrderIdentity, Task>? recordOrder = null, Func<WebRootChallengeFile, Task>? recordChallenge = null,
        Func<string, Task>? recordCertificateKey = null);
    Task<string> ObserveOrderAsync(AcmeOrderIdentity identity, CancellationToken cancellationToken);
    Task<AcmeIssuedCertificate> ReadIssuedCertificateAsync(AcmeOrderIdentity identity, CancellationToken cancellationToken);
    Task RevokeAsync(X509Certificate2 certificate, string contactEmail, CancellationToken cancellationToken);
}

public sealed record AcmeRenewalWindow(DateTimeOffset Start, DateTimeOffset End);
public sealed record AcmeOrderIdentity(Uri Directory, Uri Account, string AccountThumbprint, Uri Order);
public sealed record AcmeIssuedCertificate(string Status, string? ChainPem = null, string[]? DnsNames = null);

public interface IAcmeRenewalInfoProvider
{
    Task<AcmeRenewalWindow?> GetRenewalWindowAsync(X509Certificate2 certificate, string contactEmail, CancellationToken cancellationToken);
    Task MarkReplacedAsync(X509Certificate2 certificate, string contactEmail, CancellationToken cancellationToken);
}

public sealed record CertificateMaterial(Guid Id, IReadOnlyList<string> Domains, CertificateChallengeType ChallengeType,
    CertificateKeyAlgorithm KeyAlgorithm, string? ContactEmail, string CertificatePem, string PrivateKeyPem, DateTimeOffset CreatedAt, DateTimeOffset? LastRenewalAt = null, string? LastRenewalProblemCode = null,
    CertificateKind Kind = CertificateKind.Acme);

public sealed record WebRootChallengeFile(string Token, string ContentHash)
{
    public static WebRootChallengeFile Describe(string token, string authorization) =>
        new(token, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(authorization))));
}

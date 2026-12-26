using System.Security.Cryptography.X509Certificates;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.ServerModule.Certificates.Contracts;

namespace RelaxKonOS.Server.Certificate;

/// <summary>Host-owned ports and account gate for the bundled ACME executor.</summary>
internal sealed class AnvilAcmeService : IAcmeService, IAcmeRenewalInfoProvider, IDisposable
{
    private readonly AcmeDirectoryTransport _transport;
    private readonly AcmeExecutionPorts _ports;
    private readonly ILogger _logger;
    private readonly AcmeExecution _execution;

    public AnvilAcmeService(FileHttp01ChallengeStore webRoot, DirectHttp01ChallengeStore direct, CertificateOptions options,
        CertificateMetadataRepository metadata, ILogger<AnvilAcmeService> logger, Func<Uri, HttpClient>? createHttpClient = null)
        : this(webRoot, direct, options, metadata, logger, AcmeExecution.Shared, createHttpClient) { }

    public AnvilAcmeService(FileHttp01ChallengeStore webRoot, DirectHttp01ChallengeStore direct, CertificateOptions options,
        CertificateMetadataRepository metadata, ILogger<AnvilAcmeService> logger, AcmeExecution execution, Func<Uri, HttpClient>? createHttpClient = null)
    {
        this._execution = execution;
        this._logger = logger;
        _transport = new AcmeDirectoryTransport(options);
        _ports = new AcmeExecutionPorts(options.DirectoryUrl, options.StorageRoot, new SemaphoreSlim(1, 1), metadata.UpsertAcmeAccountAsync, webRoot.RequireVacant,
            (isDirect, token, value, ct) => Store(isDirect).PutAsync(token, value, ct),
            (isDirect, token, owned, ct) => owned is null ? Store(isDirect).RemoveAsync(token, ct) : webRoot.RemoveOwnedAsync(owned, ct),
            _transport, createHttpClient);

        IHttp01ChallengeStore Store(bool isDirect) => isDirect ? direct : webRoot;
    }

    public void Dispose() => _transport.Dispose();

    public Task<CertificateMaterial> IssueAsync(AcmeAccountAccess access, Guid certificateId, IReadOnlyList<string> domains, CertificateChallengeType challengeType,
        CertificateKeyAlgorithm keyAlgorithm, string contactEmail, CancellationToken cancellationToken,
        Func<AcmeOrderIdentity, Task>? recordOrder = null, Func<WebRootChallengeFile, Task>? recordChallenge = null,
        Func<string, Task>? recordCertificateKey = null) =>
        InvokeAsync(acme => acme.IssueAsync(access, certificateId, domains, challengeType, keyAlgorithm, contactEmail, cancellationToken,
            recordOrder is null ? null : identity => CheckpointAsync(recordOrder, identity),
            recordChallenge is null ? null : file => CheckpointAsync(recordChallenge, file),
            recordCertificateKey is null ? null : key => CheckpointAsync(recordCertificateKey, key)), cancellationToken);

    public Task<string> ObserveOrderAsync(AcmeOrderIdentity identity, CancellationToken ct) =>
        InvokeAsync(acme => acme.ObserveOrderAsync(identity, ct), ct);

    public Task<AcmeIssuedCertificate> ReadIssuedCertificateAsync(AcmeOrderIdentity identity, CancellationToken ct) =>
        InvokeAsync(acme => acme.ReadIssuedCertificateAsync(identity, ct), ct);

    public Task RevokeAsync(X509Certificate2 certificate, string contactEmail, CancellationToken ct) =>
        InvokeAsync(async acme => { await acme.RevokeAsync(certificate, contactEmail, ct); return true; }, ct);

    public Task<AcmeRenewalWindow?> GetRenewalWindowAsync(X509Certificate2 certificate, string contactEmail, CancellationToken ct) =>
        InvokeAsync(acme => ((IAcmeRenewalInfoProvider)acme).GetRenewalWindowAsync(certificate, contactEmail, ct), ct);

    public Task MarkReplacedAsync(X509Certificate2 certificate, string contactEmail, CancellationToken ct) =>
        InvokeAsync(async acme => { await ((IAcmeRenewalInfoProvider)acme).MarkReplacedAsync(certificate, contactEmail, ct); return true; }, ct);

    private static async Task CheckpointAsync<T>(Func<T, Task> persist, T value)
    {
        try { await persist(value); }
        catch (ResidentWorkCompletionException) { throw new AcmeCheckpointException(); }
    }

    private async Task<T> InvokeAsync<T>(Func<IAcmeService, Task<T>> run, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var lease = _execution.Acquire(_ports, _logger);
        try { return await run(lease.Executor); }
        catch (AcmeCleanupException error)
        {
            throw new CertificateChallengeCleanupException([new CertificateOperationException(error.OwnershipConflict
                ? "certificate.challenge_ownership_unconfirmed" : "certificate.challenge_cleanup_unconfirmed")]);
        }
        catch (AcmeCheckpointException) { throw new ResidentWorkCompletionException(new InvalidOperationException("ACME checkpoint could not be persisted.")); }
        catch (CertificateOperationException error) { throw new CertificateOperationException(error.ProblemCode); }
        catch (OperationCanceledException) { throw new OperationCanceledException(ct); }
        catch (Exception error)
        {
            _logger.LogWarning("ACME execution failed at the module boundary. ErrorType={ErrorType}", error.GetType().Name);
            throw new CertificateOperationException("certificate.operation_failed");
        }
    }
}

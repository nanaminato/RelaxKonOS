using System.Net;
using RelaxKonOS.Protocol.Certificates;

namespace RelaxKonOS.AppSDK;

/// <summary>A certificate operation rejected by the server with a stable problem code.</summary>
public sealed class CertificateApiException(string problemCode, HttpStatusCode statusCode)
    : HttpRequestException(problemCode, null, statusCode)
{
    public string ProblemCode { get; } = problemCode;
}

/// <summary>
/// Client-side facade for the host-global TLS certificate API. Long-running operations
/// (request/renew/deploy/revoke/delete) return an operation id that is polled to completion;
/// the API never exposes private keys or ACME account material.
/// </summary>
public interface IServerCertificates
{
    Task<IReadOnlyList<CertificateRenewalRunDto>> ListRenewalRunsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CertificateRenewalAttemptDto>> GetRenewalHistoryAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CertificateDto>> ListAsync(CancellationToken cancellationToken = default);
    Task<CertificateDto?> GetAsync(Guid id, CancellationToken cancellationToken = default);
    Task<CertificatePreflightResultDto> PreflightAsync(CertificatePreflightRequest request, CancellationToken cancellationToken = default);
    Task<CertificateOperationDto> RequestAsync(RequestCertificateRequest request, CancellationToken cancellationToken = default);
    Task<CertificateOperationDto> CreateSelfSignedAsync(CreateSelfSignedCertificateRequest request, CancellationToken cancellationToken = default);
    Task<KestrelCertificateDeploymentDto> GetKestrelDeploymentAsync(Guid id, CancellationToken cancellationToken = default);
    Task<CertificateOperationDto> DeployKestrelAsync(Guid id, CancellationToken cancellationToken = default);
    Task<CertificateOperationDto> RenewAsync(Guid id, CancellationToken cancellationToken = default);
    Task<CertificateOperationDto> RevokeAsync(Guid id, RevokeCertificateRequest request, CancellationToken cancellationToken = default);
    Task<CertificateOperationDto> DeleteAsync(Guid id, DeleteCertificateRequest request, CancellationToken cancellationToken = default);
    Task<CertificateUninstallReview> ReviewUninstallAsync(Guid id, CancellationToken token = default);
    Task<CertificateUninstallAuthorization> AuthorizeUninstallAsync(CertificateUninstallRequest request, CancellationToken token = default);
    Task<bool> RevokeUninstallAsync(RevokeCertificateUninstallRequest request, CancellationToken token = default);
    Task<CertificateUninstallReceipt?> GetUninstallReceiptAsync(string planId, CancellationToken token = default);
    Task<CertificateOperationDto?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
    Task<CertificateOperationDto?> CancelOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
}

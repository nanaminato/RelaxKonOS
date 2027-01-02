using RelaxKonOS.AppSDK;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Client.Apps.Certificates;

/// <summary>
/// HTTP implementation of <see cref="IServerCertificates"/>. Queued certificate operations require an
/// Idempotency-Key header (server-enforced); each invocation generates a fresh key. Retrying an accepted intent must retain its original key;
/// issuing another invocation creates a new intent. 202 Accepted responses carry the operation dto in the body.
/// </summary>
public sealed class RemoteCertificateClient(HttpClient http, IAuthSession session, IHostElevationBroker elevations) : IServerCertificates
{
    public Task<IReadOnlyList<CertificateRenewalRunDto>> ListRenewalRunsAsync(CancellationToken cancellationToken = default)
        => SendAsync<IReadOnlyList<CertificateRenewalRunDto>>(HttpMethod.Get, CertificateApiRoutes.RenewalRuns, null, null, cancellationToken);
    public Task<IReadOnlyList<CertificateRenewalAttemptDto>> GetRenewalHistoryAsync(Guid id, CancellationToken cancellationToken = default)
        => SendAsync<IReadOnlyList<CertificateRenewalAttemptDto>>(HttpMethod.Get, CertificateApiRoutes.RenewalHistory.Replace("{id}", id.ToString("D")), null, null, cancellationToken,
            valid: history => history.All(item => item?.Operation?.CertificateId == id));

    public Task<IReadOnlyList<CertificateDto>> ListAsync(CancellationToken cancellationToken = default)
        => SendAsync<IReadOnlyList<CertificateDto>>(HttpMethod.Get, CertificateApiRoutes.Certificates, null, null, cancellationToken);

    public Task<CertificateDto?> GetAsync(Guid id, CancellationToken cancellationToken = default)
        => SendAsync<CertificateDto?>(HttpMethod.Get, CertificateApiRoutes.ById.Replace("{id}", id.ToString("N")), null, null, cancellationToken, returnNullOnNotFound: true, valid: item => item?.Id == id);

    public Task<CertificatePreflightResultDto> PreflightAsync(CertificatePreflightRequest request, CancellationToken cancellationToken = default)
        => SendAsync<CertificatePreflightResultDto>(HttpMethod.Post, CertificateApiRoutes.Preflight, request, null, cancellationToken);

    public Task<CertificateOperationDto> RequestAsync(RequestCertificateRequest request, CancellationToken cancellationToken = default)
        => AuthorizedMutationAsync(HostElevationCapability.CertificateIssue, "certificates/issue", HttpMethod.Post, CertificateApiRoutes.Request, request, cancellationToken);

    public Task<CertificateOperationDto> CreateSelfSignedAsync(CreateSelfSignedCertificateRequest request, CancellationToken cancellationToken = default)
        => AuthorizedMutationAsync(HostElevationCapability.CertificateCreateSelfSigned, "certificates/self-signed",
            HttpMethod.Post, CertificateApiRoutes.SelfSigned, request, cancellationToken);

    public Task<KestrelCertificateDeploymentDto> GetKestrelDeploymentAsync(Guid id, CancellationToken cancellationToken = default)
        => SendAsync<KestrelCertificateDeploymentDto>(HttpMethod.Get, CertificateApiRoutes.Deploy.Replace("{id}", id.ToString("N")), null, null, cancellationToken, valid: deployment => deployment.CertificateId == id);

    public Task<CertificateOperationDto> DeployKestrelAsync(Guid id, CancellationToken cancellationToken = default)
        => AuthorizedMutationAsync(HostElevationCapability.CertificateReplaceServerHttps, $"certificates/{id:D}/server-https",
            HttpMethod.Post, CertificateApiRoutes.Deploy.Replace("{id}", id.ToString("N")), null, cancellationToken);

    public Task<CertificateOperationDto> RenewAsync(Guid id, CancellationToken cancellationToken = default)
        => AuthorizedMutationAsync(HostElevationCapability.CertificateRenew, $"certificates/{id:D}/renew", HttpMethod.Post, CertificateApiRoutes.Renew.Replace("{id}", id.ToString("N")), null, cancellationToken);

    public Task<CertificateOperationDto> RevokeAsync(Guid id, RevokeCertificateRequest request, CancellationToken cancellationToken = default)
        => AuthorizedMutationAsync(HostElevationCapability.CertificateRevoke, $"certificates/{id:D}/revoke", HttpMethod.Post, CertificateApiRoutes.Revoke.Replace("{id}", id.ToString("N")), request, cancellationToken);

    public Task<CertificateOperationDto> DeleteAsync(Guid id, DeleteCertificateRequest request, CancellationToken cancellationToken = default)
        => AuthorizedMutationAsync(HostElevationCapability.CertificateDelete, request.ElevationTarget(id), HttpMethod.Delete, CertificateApiRoutes.ById.Replace("{id}", id.ToString("N")), request, cancellationToken);

    public Task<CertificateUninstallReview> ReviewUninstallAsync(Guid id, CancellationToken token = default) =>
        SendAsync<CertificateUninstallReview>(HttpMethod.Post, CertificateApiRoutes.UninstallReview(id), null, null, token, valid: review => review.CertificateId == id);

    public Task<CertificateUninstallAuthorization> AuthorizeUninstallAsync(CertificateUninstallRequest request, CancellationToken token = default)
    {
        var binding = new WorkspaceRequest.Window(session);
        return elevations.ExecuteAsync(HostElevationCapability.CertificateDelete, request.Review.ElevationTarget(),
            () => SendAsync<CertificateUninstallAuthorization>(HttpMethod.Post, CertificateApiRoutes.UninstallAuthorize(request.Review.CertificateId),
                request, null, token, binding: binding, valid: grant => grant.CertificateId == request.Review.CertificateId &&
                    grant.PlanId == request.Review.PlanId), token);
    }

    public Task<bool> RevokeUninstallAsync(RevokeCertificateUninstallRequest request, CancellationToken token = default) =>
        SendAsync<bool>(HttpMethod.Post, CertificateApiRoutes.UninstallRevoke, request, null, token, returnNullOnNotFound: true,
            statusOnly: code => code == HttpStatusCode.NoContent);

    public Task<CertificateUninstallReceipt?> GetUninstallReceiptAsync(string planId, CancellationToken token = default) =>
        SendAsync<CertificateUninstallReceipt?>(HttpMethod.Get, CertificateApiRoutes.UninstallReceipt(planId), null, null, token, returnNullOnNotFound: true, requireControl: true, valid: receipt => receipt?.PlanId == planId);

    public Task<CertificateOperationDto?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
        => SendAsync<CertificateOperationDto?>(HttpMethod.Get, CertificateApiRoutes.Operations.Replace("{operationId}", operationId.ToString("N")), null, null, cancellationToken, returnNullOnNotFound: true, valid: operation => operation?.OperationId == operationId);

    public Task<CertificateOperationDto?> CancelOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
        => SendAsync<CertificateOperationDto?>(HttpMethod.Post, CertificateApiRoutes.CancelOperation.Replace("{operationId}", operationId.ToString("N")), null, null, cancellationToken, returnNullOnNotFound: true, valid: operation => operation?.OperationId == operationId);

    private Task<CertificateOperationDto> AuthorizedMutationAsync(HostElevationCapability capability, string target,
        HttpMethod method, string route, object? body, CancellationToken cancellationToken)
    {
        var binding = new WorkspaceRequest.Window(session);
        var key = NewKey();
        return elevations.ExecuteAsync(capability, target,
            () => SendAsync<CertificateOperationDto>(method, route, body, key, cancellationToken, binding: binding), cancellationToken);
    }

    private static string NewKey() => Guid.NewGuid().ToString("N");

    private Task<T> SendAsync<T>(HttpMethod method, string route, object? body, string? idempotencyKey, CancellationToken cancellationToken,
        bool returnNullOnNotFound = false, Func<HttpStatusCode, T>? statusOnly = null, bool requireControl = false,
        WorkspaceRequest.Window? binding = null, Func<T, bool>? valid = null) =>
        (binding ?? new WorkspaceRequest.Window(session)).SendOnceAsync<T>(http, method, route, body, idempotencyKey,
            cancellationToken, "Certificate session changed.", async (response, cancellationToken) =>
        {
            // Only lookup endpoints opt into a null result. Treating a collection or mutation 404 as
            // null hides a bad API route and leads to secondary null-reference failures in the UI.
            if (response.StatusCode == HttpStatusCode.NotFound && returnNullOnNotFound)
                return default!;
            if (!response.IsSuccessStatusCode)
            {
                throw new CertificateApiException(await ReadProblemCodeAsync(response, cancellationToken)
                    ?? FallbackProblemCode(response.StatusCode), response.StatusCode);
            }
            if (statusOnly != null) return statusOnly(response.StatusCode);
            var result = await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, cancellationToken)
                ?? throw new InvalidOperationException("RelaxKonOS returned an empty response.");
            if (valid?.Invoke(result) == false) throw new InvalidDataException("Unexpected certificate response identity.");
            return result;
        }, requireControl);

    private static async Task<string?> ReadProblemCodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var payload = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(payload)) return null;
        try { return JsonSerializer.Deserialize<CertificateProblemDetails>(payload, RelaxKonOsJsonOptions.Default)?.ProblemCode; }
        catch (JsonException) { return null; }
    }

    private static string FallbackProblemCode(HttpStatusCode statusCode) => $"certificate.http_{(int)statusCode}";

    private sealed record CertificateProblemDetails(string? ProblemCode);
}

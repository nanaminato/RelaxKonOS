using System.Net.Http.Headers;
using System.Net.Http.Json;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Capabilities;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Client.Services.AppPermissions;

/// <summary>Host-only client for issuing app-scoped file credentials and maintaining media leases.</summary>
public interface IAppCapabilityClient
{
    Task<FileCapabilityTokenDto> IssueFileTokenAsync(string appId, IReadOnlyList<string> scopes, CancellationToken cancellationToken = default);
    Task<MediaLeaseDto> CreateMediaLeaseAsync(string appId, string path, CancellationToken cancellationToken = default);
    Task<MediaLeaseDto> RenewMediaLeaseAsync(string leaseId, CancellationToken cancellationToken = default);
    Task RevokeMediaLeaseAsync(string leaseId, CancellationToken cancellationToken = default);
}

public sealed class AppCapabilityClient(HttpClient http, IAuthSession session) : IAppCapabilityClient
{
    public Task<FileCapabilityTokenDto> IssueFileTokenAsync(string appId, IReadOnlyList<string> scopes, CancellationToken cancellationToken = default)
        => IssueAsync<FileCapabilityTokenDto>(AppCapabilityRoutes.FileToken,
            new IssueFileCapabilityRequest(appId, scopes), cancellationToken);

    public Task<MediaLeaseDto> CreateMediaLeaseAsync(string appId, string path, CancellationToken cancellationToken = default)
        => IssueAsync<MediaLeaseDto>(AppCapabilityRoutes.MediaLeases,
            new CreateMediaLeaseRequest(appId, path), cancellationToken);

    public Task<MediaLeaseDto> RenewMediaLeaseAsync(string leaseId, CancellationToken cancellationToken = default)
        => IssueAsync<MediaLeaseDto>(AppCapabilityRoutes.MediaLease(leaseId) + "/renew", null, cancellationToken);

    public async Task RevokeMediaLeaseAsync(string leaseId, CancellationToken cancellationToken = default)
    {
        var binding = new WorkspaceRequest.Window(session);
        if (!binding.Current(false) || session.Tokens is not { } tokens)
            throw new InvalidOperationException("The media login ended.");
        using var request = new HttpRequestMessage(HttpMethod.Delete,
            new Uri(new Uri(binding.Origin!), AppCapabilityRoutes.MediaLease(leaseId).TrimStart('/')));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        AuthenticatedHttpHandler.BindLogin(request, session, () => binding.Current(false));
        AuthenticatedHttpHandler.PreventReplay(request);
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    // These POSTs issue credentials for files the caller can already access.
    // They do not modify a workspace resource or require the controller role.
    private Task<T> IssueAsync<T>(string route, object? body, CancellationToken cancellationToken) =>
        WorkspaceRequest.SendAsync(http, session, HttpMethod.Post, route, (request, _) =>
        {
            var tokens = session.Tokens ?? throw new InvalidOperationException("The login ended.");
            request.Headers.Authorization = new("Bearer", tokens.AccessToken);
            if (body is not null) request.Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default);
            AuthenticatedHttpHandler.PreventReplay(request);
        }, async (response, ct) =>
        {
            if (!response.IsSuccessStatusCode)
            {
                ProblemDetailsDto? problem = null;
                if (response.Content.Headers.ContentType?.MediaType == "application/problem+json")
                    problem = await response.Content.ReadFromJsonAsync<ProblemDetailsDto>(RelaxKonOsJsonOptions.Default, ct);
                var message = problem?.Detail ?? problem?.Title
                    ?? $"The capability request failed with HTTP {(int)response.StatusCode}.";
                throw new HttpRequestException(message, null, response.StatusCode);
            }
            return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, ct)
                ?? throw new InvalidOperationException("The server returned an empty capability response.");
        }, cancellationToken, "common.workspace_session_changed", "common.workspace_control_required", readOnlyPost: true);

    private sealed record ProblemDetailsDto(string? Title, string? Detail);
}

using System.Net.Http.Headers;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Protocol.Workspace;

namespace RelaxKonOS.Client.Services.Auth;

/// <summary>
/// Adds the current bearer token to upload-data-plane requests, and does nothing else.
/// </summary>
/// <remarks>
/// This handler exists because <see cref="AuthenticatedHttpHandler"/> cannot be used for an upload body:
/// it reads the entire request content into a managed byte array before the first send so it can replay
/// the request after a 401. For a multi-gigabyte file that is an out-of-memory failure, and it also makes
/// progress reporting lie, because the bytes counted are the ones written into memory rather than the ones
/// on the wire. A 401 is deliberately returned to the caller here: the resumable protocol retries by
/// re-reading the session offset, which needs no copy of the body at all.
/// </remarks>
public sealed class UploadAuthenticationHandler(IAuthSession session) : DelegatingHandler
{
    private static readonly TimeSpan RenewBefore = TimeSpan.FromMinutes(1);

    private sealed record Target(string Service, string Address, SessionDto Login, Uri Uri)
    {
        public bool Matches(IAuthSession current, HttpRequestMessage request) =>
            current.State == AuthSessionState.Authenticated && ReferenceEquals(Login, current.CurrentSession)
            && current.ServiceId == Service && current.EffectiveBaseUrl == Address && request.RequestUri == Uri
            && current.CurrentUser?.Id == Login.UserId && current.CurrentWorkspace?.Id == Login.WorkspaceId
            && current.CurrentDevice?.Id == Login.DeviceId
            && (request.Method == HttpMethod.Get || current.AssignedRole == DeviceRole.Controller);
    }

    private static readonly HttpRequestOptionsKey<Target> Binding = new("RelaxKonOS.UploadTarget");

    internal static HttpRequestMessage CreateRequest(IAuthSession current, HttpMethod method, string route)
    {
        if (current.CurrentSession is not { } login || current.ServiceId is not { } service
            || current.EffectiveBaseUrl is not { } address || current.State != AuthSessionState.Authenticated)
            throw Expired();
        var uri = new Uri(new Uri(address, UriKind.Absolute), route.TrimStart('/'));
        var request = new HttpRequestMessage(method, uri);
        request.Options.Set(Binding, new Target(service, address, login, uri));
        return request;
    }

    private static UnauthorizedAccessException Expired() =>
        new(LocalizedText.Get("explorer.upload.problem.session_expired"));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!request.Options.TryGetValue(Binding, out var target) || !target.Matches(session, request))
            throw Expired();
        var accessToken = await session.GetAccessTokenAsync(RenewBefore, ct: cancellationToken).ConfigureAwait(false);
        if (!target.Matches(session, request)) throw Expired();
        if (accessToken is null)
            throw session.State == AuthSessionState.Authenticated
                ? new HttpRequestException("Unable to refresh the RelaxKonOS session. Check the network connection.")
                : new InvalidOperationException("The RelaxKonOS session has expired. Sign in again.");

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (target.Matches(session, request)) return response;
        response.Dispose();
        throw Expired();
    }
}

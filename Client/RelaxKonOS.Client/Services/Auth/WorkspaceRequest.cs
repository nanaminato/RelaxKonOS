using RelaxKonOS.Client.Localization;
using RelaxKonOS.Protocol.Workspace;

namespace RelaxKonOS.Client.Services.Auth;

internal sealed class WorkspaceSessionException(string message) : InvalidOperationException(message);

/// <summary>Bind requests to the current workspace. Management reads also require control.</summary>
internal static class WorkspaceRequest
{
    public static Task<T> SendSettingsAsync<T>(HttpClient http, IAuthSession session, HttpMethod method, string route,
        string serverUrl, Guid workspaceId, string accessToken, Action<HttpRequestMessage>? configure,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken ct) =>
        SendAsync(http, session, method, route, request =>
        {
            // Validate the caller's original destination before the handler obtains a token.
            // Once bound to this login a normal token refresh remains valid.
            if (session.EffectiveBaseUrl != serverUrl || session.CurrentWorkspace?.Id != workspaceId ||
                string.IsNullOrEmpty(accessToken) || session.Tokens?.AccessToken != accessToken)
                throw new WorkspaceSessionException(LocalizedText.Get("common.app_settings_session_changed"));
            configure?.Invoke(request);
        }, read, ct, "common.app_settings_session_changed", "common.app_settings_control_required");

    public static async Task<T> SendAsync<T>(HttpClient http, IAuthSession session, HttpMethod method, string route,
        Action<HttpRequestMessage>? configure, Func<HttpResponseMessage, CancellationToken, Task<T>> read,
        CancellationToken ct, string sessionError, string controlError, bool requireControl = false)
    {
        requireControl |= method != HttpMethod.Get;
        var login = session.CurrentSession;
        var service = session.ServiceId;
        var origin = session.EffectiveBaseUrl;
        bool Current() => login is not null && session.State == AuthSessionState.Authenticated &&
            ReferenceEquals(session.CurrentSession, login) && session.ServiceId == service &&
            session.EffectiveBaseUrl == origin && session.CurrentUser?.Id == login.UserId &&
            session.CurrentDevice?.Id == login.DeviceId && session.CurrentWorkspace?.Id == login.WorkspaceId &&
            (!requireControl || session.AssignedRole == DeviceRole.Controller);

        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (!Current()) throw new WorkspaceSessionException(LocalizedText.Get(sessionError));
        }

        if (requireControl && session.State == AuthSessionState.Authenticated &&
            session.AssignedRole != DeviceRole.Controller)
            throw new WorkspaceSessionException(LocalizedText.Get(controlError));
        Check();
        if (string.IsNullOrWhiteSpace(service) || string.IsNullOrWhiteSpace(origin))
            throw new WorkspaceSessionException(LocalizedText.Get(sessionError));
        using var request = new HttpRequestMessage(method, new Uri(new Uri(origin, UriKind.Absolute), route.TrimStart('/')));
        AuthenticatedHttpHandler.BindLogin(request, session, Current);
        configure?.Invoke(request);
        Check();
        using var response = await http.SendAsync(request, ct);
        Check();
        var result = await read(response, ct);
        Check();
        return result;
    }
}

using System.Net.Http.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Protocol.Workspace;

namespace RelaxKonOS.Client.Services.Auth;

internal sealed class WorkspaceSessionException(string message) : InvalidOperationException(message);

/// <summary>Bind requests to the current workspace. Management reads also require control.</summary>
internal static class WorkspaceRequest
{
    // The SDK exposes cancellation, not host permission delegates. Carry the host check through the
    // current async call only. Capture it on the request before a token refresh can switch threads.
    private static readonly AsyncLocal<Action?> Access = new();

    internal static Action? CaptureAccessCheck() => Access.Value;

    internal static async Task<T> WithAccessCheckAsync<T>(Action check, Func<Task<T>> send)
    {
        var parent = Access.Value;
        void Verify() { parent?.Invoke(); check(); }
        Access.Value = Verify;
        try
        {
            Verify();
            var result = await send();
            Verify();
            return result;
        }
        finally { Access.Value = parent; }
    }

    // Clients created for a window must never rebind when the active account changes.
    internal sealed class Window(IAuthSession session)
    {
        private readonly SessionDto? _login = session.CurrentSession;
        private readonly string? _service = session.ServiceId;
        internal string? Origin { get; } = session.EffectiveBaseUrl;

        internal bool Current(bool control) => _login is not null && session.State == AuthSessionState.Authenticated &&
            ReferenceEquals(session.CurrentSession, _login) && !string.IsNullOrWhiteSpace(_service) &&
            session.ServiceId == _service && !string.IsNullOrWhiteSpace(Origin) && session.EffectiveBaseUrl == Origin &&
            session.CurrentUser?.Id == _login.UserId && session.CurrentDevice?.Id == _login.DeviceId &&
            session.CurrentWorkspace?.Id == _login.WorkspaceId &&
            (!control || session.AssignedRole == DeviceRole.Controller);

        // The proxy clients acquire their own bearer. They never retry a request, even with an operation key.
        internal async Task<T> SendOnceAsync<T>(HttpClient http, HttpMethod method, string route, object? body,
            string? key, CancellationToken ct, string error, Func<HttpResponseMessage, CancellationToken, Task<T>> read,
            bool requireControl)
        {
            requireControl |= method != HttpMethod.Get;
            var access = Access.Value;
            void Verify()
            {
                ct.ThrowIfCancellationRequested();
                access?.Invoke();
                if (!Current(requireControl)) throw new WorkspaceSessionException(error);
            }
            Verify();
            var token = await session.GetAccessTokenAsync(TimeSpan.FromMinutes(1), ct: ct);
            Verify();
            if (string.IsNullOrWhiteSpace(token)) throw new WorkspaceSessionException(error);
            var endpoint = new Uri(new Uri(Origin!), route.TrimStart('/'));
            using var request = new HttpRequestMessage(method, endpoint);
            request.Headers.Authorization = new("Bearer", token);
            if (key is not null) request.Headers.Add("Idempotency-Key", key);
            request.Options.Set(Diagnostics.NetworkDiagnosticsHandler.SkipRequestBodyCapture, true);
            if (body is not null) request.Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default);
            AuthenticatedHttpHandler.BindLogin(request, session, () => { Verify(); return true; });
            AuthenticatedHttpHandler.PreventReplay(request);
            Verify();
            using var response = await http.SendAsync(request, ct);
            Verify();
            if (response.RequestMessage?.RequestUri is { } actual && actual != endpoint ||
                (int)response.StatusCode is >= 300 and < 400)
                throw new HttpRequestException(error, null, response.StatusCode);
            T result;
            try { result = await read(response, ct); }
            catch { Verify(); throw; }
            Verify();
            return result;
        }
    }

    public static Task<T> SendJsonAsync<T>(HttpClient http, IAuthSession session, HttpMethod method, string route,
        object? body, Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken ct,
        bool requireControl = false, bool idempotent = false) =>
        SendAsync(http, session, method, route, (request, _) =>
        {
            var tokens = session.Tokens ?? throw new WorkspaceSessionException(LocalizedText.Get("common.workspace_session_changed"));
            request.Headers.Authorization = new("Bearer", tokens.AccessToken);
            if (body is not null) request.Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default);
            if (idempotent) request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
            else if (method != HttpMethod.Get) AuthenticatedHttpHandler.PreventReplay(request);
        }, read, ct, "common.workspace_session_changed", "common.workspace_control_required", requireControl);

    public static Task<T> SendSettingsAsync<T>(HttpClient http, IAuthSession session, HttpMethod method, string route,
        string serverUrl, Guid workspaceId, string accessToken, Action<HttpRequestMessage>? configure,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken ct) =>
        SendAsync(http, session, method, route, (request, _) =>
        {
            // Validate the caller's original destination before the handler obtains a token.
            // Once bound to this login a normal token refresh remains valid.
            if (session.EffectiveBaseUrl != serverUrl || session.CurrentWorkspace?.Id != workspaceId ||
                string.IsNullOrEmpty(accessToken) || session.Tokens?.AccessToken != accessToken)
                throw new WorkspaceSessionException(LocalizedText.Get("common.app_settings_session_changed"));
            configure?.Invoke(request);
        }, read, ct, "common.app_settings_session_changed", "common.app_settings_control_required");

    public static async Task<T> SendAsync<T>(HttpClient http, IAuthSession session, HttpMethod method, string route,
        Action<HttpRequestMessage, Action>? configure, Func<HttpResponseMessage, CancellationToken, Task<T>> read,
        CancellationToken ct, string sessionError, string controlError, bool requireControl = false, bool readOnlyPost = false)
    {
        requireControl |= method != HttpMethod.Get && !(readOnlyPost && method == HttpMethod.Post);
        var binding = new Window(session);
        var access = Access.Value;
        bool Current()
        {
            if (!binding.Current(requireControl)) return false;
            access?.Invoke();
            return true;
        }

        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (!Current()) throw new WorkspaceSessionException(LocalizedText.Get(sessionError));
        }

        if (requireControl && session.State == AuthSessionState.Authenticated &&
            session.AssignedRole != DeviceRole.Controller)
            throw new WorkspaceSessionException(LocalizedText.Get(controlError));
        Check();
        using var request = new HttpRequestMessage(method, new Uri(new Uri(binding.Origin!, UriKind.Absolute), route.TrimStart('/')));
        AuthenticatedHttpHandler.BindLogin(request, session, Current);
        configure?.Invoke(request, Check);
        Check();
        using var response = await http.SendAsync(request, ct);
        Check();
        var result = await read(response, ct);
        Check();
        return result;
    }
}

using HostSettingsConnection = RelaxKonOS.AppSDK.HostSettingsConnection;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Client.Services.HostSettings;

/// <summary>Shared connection-bound HTTP transport for host settings; never replays writes.</summary>
public abstract class HostSettingsService(HttpClient http, IAuthSession session)
{
    protected IAuthSession Session => session;

    private readonly object _sessionChangedGate = new();
    private EventHandler? _sessionChanged;
    public event EventHandler? SessionChanged
    {
        add
        {
            if (value is null) return;
            lock (_sessionChangedGate)
            {
                if (_sessionChanged is null) session.StateChanged += OnSessionChanged;
                _sessionChanged += value;
            }
        }
        remove
        {
            if (value is null) return;
            lock (_sessionChangedGate)
            {
                if (_sessionChanged is null) return;
                _sessionChanged -= value;
                if (_sessionChanged is null) session.StateChanged -= OnSessionChanged;
            }
        }
    }

    private void OnSessionChanged(object? sender, AuthSessionStateChangedEventArgs args) =>
        Volatile.Read(ref _sessionChanged)?.Invoke(this, EventArgs.Empty);

    public HostSettingsConnection CaptureConnection()
    {
        if (session.State != AuthSessionState.Authenticated || session.ServiceId is not { } serviceId
            || session.CurrentSession is not { } login || session.CurrentUser is not { } user)
            throw Problem(401, "settings.unauthenticated");
        return new HostSettingsConnection(serviceId, login.Id, user.Id);
    }

    public bool IsCurrent(HostSettingsConnection connection) => session.State == AuthSessionState.Authenticated
        && session.ServiceId == connection.ServiceId && session.CurrentSession?.Id == connection.SessionId
        && session.CurrentUser?.Id == connection.UserId;

    protected async Task<T> SendAsync<T>(HostSettingsConnection connection, HttpMethod method, string route, object? body, CancellationToken ct,
        Func<bool>? isTargetCurrent = null)
    {
        var access = WorkspaceRequest.CaptureAccessCheck();
        CheckTarget();
        var baseUrl = CurrentBaseUrl(connection);
        var token = await session.GetAccessTokenAsync(TimeSpan.FromSeconds(30), ct: ct);
        CheckTarget();
        baseUrl = CurrentBaseUrl(connection);
        if (string.IsNullOrEmpty(token)) throw Problem(401, "settings.unauthenticated");
        using var request = new HttpRequestMessage(method, new Uri(new Uri(baseUrl), route))
        {
            Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) }
        };
        AuthenticatedHttpHandler.BindLogin(request, session, () =>
        {
            CheckTarget();
            return IsCurrent(connection) && session.EffectiveBaseUrl == baseUrl;
        });
        if (body is not null) request.Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default);
        using var response = await http.SendAsync(request, ct);
        CheckTarget();
        CheckConnection(connection);
        if (!response.IsSuccessStatusCode)
        {
            ProblemDetails? problem = null;
            try { problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(RelaxKonOsJsonOptions.Default, ct); }
            catch (System.Text.Json.JsonException) { }
            throw problem is null ? Problem((int)response.StatusCode, "settings.http_error") : new RelaxKonOsAuthException(problem);
        }
        var result = await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, ct)
            ?? throw Problem(502, "settings.empty_response");
        CheckConnection(connection);
        CheckTarget();
        return result;

        void CheckTarget()
        {
            access?.Invoke();
            if (isTargetCurrent?.Invoke() == false) throw Problem(409, "settings.connection_changed");
        }
    }

    private void CheckConnection(HostSettingsConnection connection)
    {
        if (!IsCurrent(connection)) throw Problem(409, "settings.connection_changed");
    }

    /// <summary>
    /// Reads the transport address at call time. The stable identity decides whether the write still
    /// belongs to the same login; a verified tunnel rebind changes only this address.
    /// </summary>
    private string CurrentBaseUrl(HostSettingsConnection connection)
    {
        CheckConnection(connection);
        return session.EffectiveBaseUrl ?? throw Problem(409, "settings.connection_changed");
    }

    private static RelaxKonOsAuthException Problem(int status, string code)
        => new(new ProblemDetails("https://relaxkonos.app/problems/" + code, code, status, null, null));
}

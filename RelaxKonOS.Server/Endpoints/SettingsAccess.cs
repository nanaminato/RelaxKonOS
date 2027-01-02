using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.Endpoints;

/// <summary>Bind a settings request to its original login, including any registry elevation.</summary>
internal sealed class SettingsAccess
{
    internal sealed class Ended : Exception;
    private readonly HttpContext _http;
    private readonly ClaimsPrincipal _principal;
    private readonly BusinessRemovalScope _login;
    private readonly string? _appId;
    private readonly IAuthorizationService _authorization;
    private Func<bool>? _elevation;

    private SettingsAccess(HttpContext http, BusinessRemovalScope login)
    {
        _http = http;
        _principal = http.User;
        _login = login;
        _appId = _principal.FindFirstValue("app_id");
        _authorization = http.RequestServices.GetRequiredService<IAuthorizationService>();
    }

    internal static SettingsAccess From(HttpContext http) => http.Features.Get<SettingsAccess>() ?? throw new Ended();

    internal bool BindElevation(IHostElevationSessionStore elevations, HostElevationCapability capability, string target)
    {
        _elevation = () => elevations.IsGranted(_principal, capability, target);
        return _elevation();
    }

    private bool Matches() => ReferenceEquals(_principal, _http.User)
        && BusinessRemovalScope.From(_principal) == _login && _principal.FindFirstValue("app_id") == _appId
        && _principal.Claims.Where(c => c.Type is "sub" or ClaimTypes.NameIdentifier)
            .All(c => Guid.TryParse(c.Value, out var id) && id == _login.UserId);

    private async Task CheckAsync(string policy)
    {
        _http.RequestAborted.ThrowIfCancellationRequested();
        if (!Matches() || !(await _authorization.AuthorizeAsync(_principal, null, policy).ConfigureAwait(false)).Succeeded
            || _elevation?.Invoke() == false || !Matches()) throw new Ended();
        _http.RequestAborted.ThrowIfCancellationRequested();
    }

    internal Guid UserId => _login.UserId;

    internal void RequireControl() => CheckAsync(WorkspaceEndpoints.ManagePolicy).GetAwaiter().GetResult();

    internal static RouteHandlerBuilder Protect(RouteHandlerBuilder route, string policy)
        => route.RequireAuthorization(policy).AddEndpointFilter(async (invocation, next) =>
        {
            var http = invocation.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            if (BusinessRemovalScope.From(http.User) is not { } login)
                return Results.Problem(statusCode: 403, title: "settings.access_ended");
            var access = new SettingsAccess(http, login);
            if (!access.Matches()) return Results.Problem(statusCode: 403, title: "settings.access_ended");
            http.Features.Set(access);
            try
            {
                var result = await next(invocation);
                if (result is not IStatusCodeHttpResult { StatusCode: >= 400 })
                    await access.CheckAsync(policy);
                return result;
            }
            catch (Ended)
            {
                http.Response.Headers.Remove("ETag");
                return Results.Problem(statusCode: 403, title: "settings.access_ended");
            }
        });
}

internal static class SettingsRouteExtensions
{
    internal static RouteHandlerBuilder RequireSettingsAccess(this RouteHandlerBuilder route, string policy)
        => SettingsAccess.Protect(route, policy);
}

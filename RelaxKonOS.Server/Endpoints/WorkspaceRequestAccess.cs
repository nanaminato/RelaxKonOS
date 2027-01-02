using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Server.Stateless;
using System.Security.Claims;

namespace RelaxKonOS.Server.Endpoints;

internal sealed class WorkspaceRequestAccess(HttpContext context, ClaimsPrincipal principal, BusinessRemovalScope login, string policy)
{
    internal BusinessRemovalScope Login => login;
    private readonly string? _app = principal.FindFirstValue("app_id");

    internal bool Matches() => ReferenceEquals(context.User, principal) &&
        BusinessRemovalScope.From(principal) == login && principal.FindFirstValue("app_id") == _app &&
        principal.Claims.Where(c => c.Type is "sub" or ClaimTypes.NameIdentifier)
            .All(c => Guid.TryParse(c.Value, out var id) && id == login.UserId);

    internal async Task<bool> CurrentAsync()
    {
        context.RequestAborted.ThrowIfCancellationRequested();
        var authorization = context.RequestServices.GetRequiredService<IAuthorizationService>();
        return Matches() && (await authorization.AuthorizeAsync(principal, context, policy)
            .ConfigureAwait(false)).Succeeded && Matches();
    }
}

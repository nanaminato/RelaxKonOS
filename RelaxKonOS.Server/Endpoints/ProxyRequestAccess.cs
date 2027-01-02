using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Proxy;

namespace RelaxKonOS.Server.Endpoints;

internal static class ProxyRequestAccess
{
    internal static Task RunAsync(HttpContext context, ModuleResidencyCoordinator coordinator, string policy,
        Func<WorkspaceRequestAccess, IServiceProvider, CancellationToken, Task<IResult>> execute)
    {
        context.Response.Headers.CacheControl = "no-store";
        var principal = context.User;
        if (BusinessRemovalScope.From(principal) is not { } login)
            return Results.Unauthorized().ExecuteAsync(context);
        var access = new WorkspaceRequestAccess(context, principal, login, policy);
        return ProxyRequestScopeOwner.ExecuteAsync(context, coordinator, (services, ct) =>
            access.Matches() ? execute(access, services, ct) : Task.FromResult<IResult>(Results.Forbid()));
    }

    internal static Task RunVerifiedAsync(HttpContext context, ModuleResidencyCoordinator coordinator, string policy,
        Func<WorkspaceRequestAccess, IServiceProvider, CancellationToken, Task<IResult>> execute) =>
        RunAsync(context, coordinator, policy, async (access, services, ct) =>
        {
            if (!await access.CurrentAsync()) return Results.Forbid();
            var response = await execute(access, services, ct);
            return await access.CurrentAsync() ? response : Results.Forbid();
        });
}

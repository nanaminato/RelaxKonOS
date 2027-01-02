using System.Security.Claims;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.UserExecution;

namespace RelaxKonOS.Server.Endpoints;

public static class FileOperationEndpoints
{
    public static void MapFileOperationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(FileApiRoutes.Operations).RequireAuthorization(FileAuthorizationPolicies.Manage).WithTags("Files");
        group.MapPost("", (StartFileOperationRequest request, HttpContext http, FileOperationService jobs) =>
            ExecuteAsync(http, (owner, principal, authorized) => Results.Ok(jobs.Start(authorized, owner, principal, request))));
        group.MapGet("", (HttpContext http, FileOperationService jobs) =>
            ExecuteAsync(http, (owner, _, _) => Results.Ok(jobs.List(owner))));
        group.MapGet("/{id:guid}", (Guid id, HttpContext http, FileOperationService jobs) =>
            ExecuteAsync(http, (owner, _, _) => Results.Ok(jobs.Get(owner, id))));
        group.MapPost("/{id:guid}/cancel", (Guid id, HttpContext http, FileOperationService jobs) =>
            ExecuteAsync(http, (owner, _, authorized) => Results.Ok(jobs.Cancel(authorized, owner, id))));
        group.MapPost("/{id:guid}/decision", (Guid id, FileOperationDecisionRequest request, HttpContext http, FileOperationService jobs) =>
            ExecuteAsync(http, (owner, principal, authorized) => Results.Ok(jobs.Decide(authorized, owner, id, request, principal))));
    }

    private static Task<IResult> ExecuteAsync(HttpContext http,
        Func<string, ClaimsPrincipal, Func<FileOperationKind, bool>, IResult> action)
    {
        var scopes = http.RequestServices.GetRequiredService<ObservationScopeFactory>();
        var validity = http.RequestServices.GetRequiredService<SessionValidityService>();
        return scopes.ReadAsync(http, ObservationPolicy.FileJobs, (principal, scope, _) =>
        {
            var capability = principal.HasClaim(RelaxKonOsAuthSchemes.TokenTypeClaim, RelaxKonOsAuthSchemes.FileCapabilityTokenType);
            // A renewed token may reattach to its application's work. A sibling app cannot
            // discover the job, reuse its idempotency key, or answer its pending decisions.
            var actor = capability ? $"app/{scope.AppId}" : "user";
            var owner = $"{scope.SubjectId:N}/{scope.WorkspaceId:N}/{scope.DeviceId:N}/{actor}";
            bool HasScope(string policy) => principal.HasClaim(RelaxKonOsAuthSchemes.ScopeClaim,
                FileAuthorizationPolicies.ScopeForPolicy(policy));
            bool Authorized(FileOperationKind kind) =>
                ReferenceEquals(principal, http.User) && !http.RequestAborted.IsCancellationRequested &&
                validity.HasFileControl(principal) &&
                (!capability || HasScope(FileAuthorizationPolicies.Manage) &&
                    (kind is not (FileOperationKind.CloudUpload or FileOperationKind.CloudDownload) ||
                     HasScope(FileAuthorizationPolicies.Read) && HasScope(FileAuthorizationPolicies.Write)));
            return Task.FromResult(Execute(() => action(owner, principal, Authorized)));
        }, http.RequestAborted);
    }

    private static IResult Execute(Func<IResult> action)
    {
        try { return action(); }
        catch (KeyNotFoundException) { return Results.NotFound(); }
        catch (UserExecutionException exception) { return UserExecutionProblemResult.From(exception); }
        catch (UnauthorizedAccessException) { return Results.Problem(statusCode: 403, title: "Host identity changed", type: "https://relaxkonos.app/problems/identity-changed"); }
        catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: "Invalid operation", detail: ex.Message); }
        catch (InvalidOperationException ex) { return Results.Problem(statusCode: 409, title: "Operation unavailable", detail: ex.Message); }
    }
}

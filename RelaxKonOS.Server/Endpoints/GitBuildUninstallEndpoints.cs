using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Git;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.Server.Endpoints;

public static partial class GitBuildEndpoints
{
    private static void MapBuildUninstall(IEndpointRouteBuilder app)
    {
        const string manage = ApplicationDeploymentEndpoints.ManagePolicy;
        app.MapPost(GitApiRoutes.BuildUninstallReview, (HttpContext http, GitBuildUninstallTarget target) =>
            ReviewOrAuthorizeAsync(http, target, null))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024)).RequireAuthorization(manage).WithTags("GitBuilds");
        app.MapPost(GitApiRoutes.BuildUninstallAuthorize, (HttpContext http, GitBuildUninstallRequest request) =>
            ReviewOrAuthorizeAsync(http, request.ConfirmedTarget, request))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192)).RequireAuthorization(manage).WithTags("GitBuilds");
        app.MapPost(GitApiRoutes.BuildUninstallRevoke, (HttpContext http, GitBuildUninstallRevoke request) =>
        {
            Private(http);
            if (http.Request.QueryString.HasValue || !GitApiRoutes.IsBuildAuthorization(request.AuthorizationId))
                return Results.BadRequest();
            if (BusinessRemovalScope.From(http.User) is not { } scope ||
                http.RequestServices.GetService<BusinessUninstall>() is not { } business) return Results.Forbid();
            return business.Revoke(scope, http.User, request.AuthorizationId) ? Results.NoContent() : Results.Conflict();
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024)).RequireAuthorization(manage).WithTags("GitBuilds");
    }

    private static async Task<IResult> ReviewOrAuthorizeAsync(HttpContext http, GitBuildUninstallTarget? target,
        GitBuildUninstallRequest? request)
    {
        Private(http);
        if (http.Request.QueryString.HasValue || target == null || target.RecordId == Guid.Empty ||
            target.DataId is not (GitCredentialRemovalReview.Target or GitHistoryRemovalReview.Target) ||
            request != null && request.Review?.Target != target) return Results.BadRequest();
        var services = http.RequestServices;
        if (BusinessRemovalScope.From(http.User) is not { } scope ||
            services.GetService<BusinessUninstall>() is not { } business) return Results.Forbid();

        // An online removal proof cannot be handed to an uninstaller, or vice versa.
        var purpose = "uninstall/" + target.DataId;
        var plan = request == null ? GitBuildRemovalProof.Create("", null) :
            GitBuildRemovalProof.Verify(scope, purpose, target.RecordId, request.Review.PlanId,
                request.Review.ExpiresAt, request.Review.Proof);
        if (plan == null) return Results.Conflict();
        try
        {
            var selection = GitBuildUninstallSelection.Capture(services.GetRequiredService<IWebHostEnvironment>().ContentRootPath,
                services.GetRequiredService<GitBuildOptions>(), services.GetRequiredService<IGitBuildService>(),
                scope, target, plan.PlanId, plan.ExpiresAt);
            if (selection == null || request != null && selection.Revision != plan.Revision) return Results.Conflict();
            if (!(await services.GetRequiredService<IAuthorizationService>().AuthorizeAsync(http.User, null,
                ApplicationDeploymentEndpoints.ManagePolicy)).Succeeded) return Results.Forbid();
            if (request == null)
            {
                var proof = (plan with { Revision = selection.Revision }).Protect(scope, purpose, target.RecordId);
                return Results.Ok(new GitBuildUninstallReview(plan.PlanId, target, plan.ExpiresAt, proof));
            }
            var grant = business.AuthorizeGitBuild(http.User, selection, http.RequestAborted);
            return grant == null ? Results.Conflict() : Results.Ok(grant);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or System.Text.Json.JsonException or Microsoft.Data.Sqlite.SqliteException)
        {
            return Results.Conflict();
        }
    }
}

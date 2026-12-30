using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Git;
using RelaxKonOS.ServerModule.Abstractions;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.Server.Endpoints;

/// <summary>
/// Git build ledger and credential routes. Domain failures (<see cref="GitBuildProblem"/>) are not
/// translated here: they carry their own problem code, and the request pipeline maps every
/// <see cref="IProblemException"/> through <see cref="ProblemMapping"/>.
/// </summary>
public static partial class GitBuildEndpoints
{
    public static IEndpointRouteBuilder MapGitBuildEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(GitApiRoutes.Builds).RequireAuthorization().WithTags("GitBuilds");
        group.MapGet("/credentials", (ClaimsPrincipal principal, IGitBuildService service) =>
            Results.Ok(service.Credentials(principal.UserId())));
        group.MapPost("/credentials", (GitBuildCredentialRequest request, ClaimsPrincipal principal, IGitBuildService service) =>
            Results.Ok(service.SetCredential(principal.UserId(), request)))
            .RequireAuthorization(ApplicationDeploymentEndpoints.ManagePolicy);
        group.MapPost("/resolve", async (GitBuildResolveRequest request, ClaimsPrincipal principal,
            IGitBuildService service, CancellationToken ct) =>
            Results.Ok(await service.ResolveAsync(principal.UserId(), request, ct)));
        group.MapPost("/refs", async (GitBuildResolveRequest request, ClaimsPrincipal principal,
            IGitBuildService service, CancellationToken ct) =>
            Results.Ok(await service.RefsAsync(principal.UserId(), request, ct)));
        group.MapGet("", (ClaimsPrincipal principal, IGitBuildService service) =>
            Results.Ok(service.Builds(principal.UserId())));
        group.MapPost("", async (GitBuildRequest request, HttpContext http, IGitBuildService service, CancellationToken ct) =>
        {
            var operation = await service.StartAsync(http.User.UserId(), request,
                http.Request.Headers["Idempotency-Key"].ToString(), ct);
            return Results.Accepted($"{GitApiRoutes.Builds}/{operation.Id:D}", operation);
        }).RequireAuthorization(ApplicationDeploymentEndpoints.ManagePolicy);
        group.MapGet("/{id:guid}", (Guid id, ClaimsPrincipal principal, IGitBuildService service) =>
            service.Get(principal.UserId(), id) is { } operation ? Results.Ok(operation) : Results.NotFound());
        group.MapPost("/{id:guid}/cancel", (Guid id, ClaimsPrincipal principal, IGitBuildService service) =>
            Results.Ok(service.Cancel(principal.UserId(), id)))
            .RequireAuthorization(ApplicationDeploymentEndpoints.ManagePolicy);
        const string manage = ApplicationDeploymentEndpoints.ManagePolicy;
        app.MapPost(GitApiRoutes.BuildCredentialRemovalReview, async (HttpContext http, Guid credentialId,
            IGitBuildService service, IAuthorizationService authorization) =>
        {
            Private(http);
            if (http.Request.QueryString.HasValue) return Results.BadRequest();
            if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
            var review = GitCredentialRemoval.Review(service, scope, credentialId);
            if (!(await authorization.AuthorizeAsync(http.User, null, manage)).Succeeded) return Results.Forbid();
            return review == null ? Results.Conflict() : Results.Ok(review);
        }).RequireAuthorization(manage).WithTags("GitBuilds");

        app.MapPost(GitApiRoutes.BuildCredentialRemovalApply, (HttpContext http, Guid credentialId,
            GitCredentialRemovalRequest request, IGitBuildService service, IAuthorizationService authorization) =>
        {
            Private(http);
            if (http.Request.QueryString.HasValue) return Results.BadRequest();
            if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
            bool Current() => authorization.AuthorizeAsync(http.User, null, manage).GetAwaiter().GetResult().Succeeded;
            var receipt = GitCredentialRemoval.Apply(service, scope, credentialId, request, Current, http.RequestAborted);
            return receipt == null ? Results.Conflict() : Results.Ok(receipt);
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192)).RequireAuthorization(manage).WithTags("GitBuilds");

        app.MapGet(GitApiRoutes.BuildCredentialRemovalReceipt, async (HttpContext http, string planId,
            IGitBuildService service, IAuthorizationService authorization) =>
        {
            Private(http);
            if (http.Request.QueryString.HasValue || !GitApiRoutes.IsBuildRemovalPlan(planId)) return Results.BadRequest();
            if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
            var receipt = service.CredentialRemovalReceipt(scope.UserId, scope.WorkspaceId, planId);
            if (!(await authorization.AuthorizeAsync(http.User, null, manage)).Succeeded) return Results.Forbid();
            return receipt == null ? Results.NotFound() : Results.Ok(receipt);
        }).RequireAuthorization(manage).WithTags("GitBuilds");

        app.MapPost(GitApiRoutes.BuildHistoryRemovalReview, async (HttpContext http, Guid operationId,
            IGitBuildService service, IAuthorizationService authorization) =>
        {
            Private(http);
            if (http.Request.QueryString.HasValue) return Results.BadRequest();
            if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
            var review = GitHistoryRemoval.Review(service, scope, operationId);
            if (!(await authorization.AuthorizeAsync(http.User, null, manage)).Succeeded) return Results.Forbid();
            return review == null ? Results.Conflict() : Results.Ok(review);
        }).RequireAuthorization(manage).WithTags("GitBuilds");

        app.MapPost(GitApiRoutes.BuildHistoryRemovalApply, (HttpContext http, Guid operationId,
            GitHistoryRemovalRequest request, IGitBuildService service, IAuthorizationService authorization) =>
        {
            Private(http);
            if (http.Request.QueryString.HasValue) return Results.BadRequest();
            if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
            bool Current() => authorization.AuthorizeAsync(http.User, null, manage).GetAwaiter().GetResult().Succeeded;
            var receipt = GitHistoryRemoval.Apply(service, scope, operationId, request, Current, http.RequestAborted);
            return receipt == null ? Results.Conflict() : Results.Ok(receipt);
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192)).RequireAuthorization(manage).WithTags("GitBuilds");

        app.MapGet(GitApiRoutes.BuildHistoryRemovalReceipt, async (HttpContext http, string planId,
            IGitBuildService service, IAuthorizationService authorization) =>
        {
            Private(http);
            if (http.Request.QueryString.HasValue || !GitApiRoutes.IsBuildRemovalPlan(planId)) return Results.BadRequest();
            if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
            var receipt = service.HistoryRemovalReceipt(scope.UserId, scope.WorkspaceId, planId);
            if (!(await authorization.AuthorizeAsync(http.User, null, manage)).Succeeded) return Results.Forbid();
            return receipt == null ? Results.NotFound() : Results.Ok(receipt);
        }).RequireAuthorization(manage).WithTags("GitBuilds");
        MapBuildUninstall(app);
        return app;
    }

    private static void Private(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
    }
}

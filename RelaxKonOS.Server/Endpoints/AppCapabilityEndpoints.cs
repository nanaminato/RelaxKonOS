using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.StaticFiles;
using RelaxKonOS.Protocol.Capabilities;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.UserExecution;

namespace RelaxKonOS.Server.Endpoints;

/// <summary>Host-authenticated issuance of file API capabilities and single-file media leases.</summary>
public static class AppCapabilityEndpoints
{
    private static readonly HashSet<string> FileScopes =
    [
        FileCapabilityScopes.List,
        FileCapabilityScopes.Read,
        FileCapabilityScopes.Write,
        FileCapabilityScopes.Manage,
    ];
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    public static IEndpointRouteBuilder MapAppCapabilityEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(AppCapabilityRoutes.FileToken, (
            IssueFileCapabilityRequest request,
            HttpContext http,
            JwtTokenService tokens, SessionValidityService validity) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var principal = http.User;
            if (!TryGetOwner(principal, out var owner) || !validity.IsLiveSession(principal, requireActive: true))
                return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(request.AppId)
                || request.Scopes is null
                || request.Scopes.Count == 0
                || request.Scopes.Any(scope => !FileScopes.Contains(scope)))
                return Results.BadRequest();

            var write = request.Scopes.Any(scope => scope is FileCapabilityScopes.Manage or FileCapabilityScopes.Write);
            if (write && !validity.HasFileControl(principal)) return Results.Forbid();
            var token = tokens.IssueFileCapability(owner, request.AppId, request.Scopes);
            if (!ReferenceEquals(principal, http.User) || !validity.IsLiveSession(principal, requireActive: true))
                return Results.Unauthorized();
            return write && !validity.HasFileControl(principal) ? Results.Forbid() : Results.Ok(token);
        })
        .RequireAuthorization()
        .WithTags("Application capabilities");

        app.MapPost(AppCapabilityRoutes.MediaLeases, (
            CreateMediaLeaseRequest request,
            ClaimsPrincipal principal,
            IFileService files,
            IUserExecutionContextResolver executionContexts,
            MediaLeaseStore leases) =>
        {
            if (!TryGetOwner(principal, out var owner))
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                    title: "Invalid media session", detail: "The access token is missing the workspace or device identity required for media playback.");
            if (string.IsNullOrWhiteSpace(request.AppId))
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                    title: "Invalid media request", detail: "The playback application id is missing.");
            if (string.IsNullOrWhiteSpace(request.Path))
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                    title: "Invalid media request", detail: "The playback file path is missing.");

            try
            {
                var entry = files.GetInfo(request.Path);
                if (entry is null || entry.Type != FileSystemEntryType.File)
                    return Results.NotFound();
                var context = executionContexts.Resolve(principal);
                var lease = leases.Create(owner, request.AppId, request.Path, context.Identity, entry.Modified);
                return Results.Ok(new MediaLeaseDto(lease.Id, lease.ExpiresAt));
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (UserExecutionException exception)
            {
                return UserExecutionProblemResult.From(exception);
            }
            catch (InvalidOperationException)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
            catch (ArgumentException exception)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                    title: "Invalid media path", detail: exception.Message);
            }
        })
        .RequireAuthorization()
        .WithTags("Application capabilities");

        app.MapPost(AppCapabilityRoutes.MediaLeases + "/{leaseId}/renew", (
            string leaseId,
            ClaimsPrincipal principal,
            MediaLeaseStore leases) =>
        {
            if (!TryGetOwner(principal, out var owner))
                return Results.Unauthorized();
            return leases.TryRenew(leaseId, owner, out var lease)
                ? Results.Ok(new MediaLeaseDto(lease.Id, lease.ExpiresAt))
                : Results.NotFound();
        })
        .RequireAuthorization()
        .WithTags("Application capabilities");

        app.MapDelete(AppCapabilityRoutes.MediaLeases + "/{leaseId}", (
            string leaseId,
            ClaimsPrincipal principal,
            MediaLeaseStore leases) =>
        {
            if (TryGetOwner(principal, out var owner))
                leases.Revoke(leaseId, owner);
            return Results.NoContent();
        })
        .RequireAuthorization()
        .WithTags("Application capabilities");

        app.MapMethods($"/{RelaxKonOS.Protocol.Common.RelaxKonOsEndpoints.ApiVersionPrefix}/media/{{leaseId}}", ["GET", "HEAD"], async (
            string leaseId,
            HttpContext context,
            MediaLeaseFileReader files,
            MediaLeaseStore leases) =>
        {
            if (!leases.TryGetActive(leaseId, out var lease))
                return Results.NotFound();

            try
            {
                var read = await files.OpenReadAsync(lease, context.RequestAborted);
                if (read is not (var stream, _, _))
                    return Results.NotFound();

                if (!leases.TryGetActive(leaseId, out _))
                {
                    await stream.DisposeAsync();
                    return Results.NotFound();
                }
                ContentTypes.TryGetContentType(lease.Path, out var contentType);
                context.Response.Headers.CacheControl = "no-store";
                return new MediaLeaseResponse(leases, leaseId, Results.File(
                    stream,
                    contentType ?? "application/octet-stream",
                    fileDownloadName: null,
                    lastModified: lease.LastModified,
                    entityTag: null,
                    enableRangeProcessing: true));
            }
            catch (UnauthorizedAccessException) { return Results.NotFound(); }
            catch (FileNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException) { return Results.NotFound(); }
            catch (InvalidOperationException) { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
        })
        .WithTags("Media");

        return app;
    }

    private static bool TryGetOwner(ClaimsPrincipal principal, out CapabilityOwner owner)
    {
        owner = default!;
        if (!Guid.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Sub)
                ?? principal.FindFirstValue(ClaimTypes.NameIdentifier), out var user)
            || !Guid.TryParse(principal.FindFirstValue("workspace_id"), out var workspace)
            || !Guid.TryParse(principal.FindFirstValue("device_id"), out var device)
            || !Guid.TryParse(principal.FindFirstValue("sid"), out var session)
            || !long.TryParse(principal.FindFirstValue("security_version"), out var version) || version < 0
            || principal.FindFirstValue("amr") is not { } method) return false;
        owner = new(user, workspace, device, session, method, version);
        return true;
    }
}

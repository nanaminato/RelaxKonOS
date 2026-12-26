using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Privileged;

namespace RelaxKonOS.Server.WebServer.Native;

internal sealed class NginxSystemChanges(NginxReadSession reads, NginxSiteObservation presenter,
    IAuthorizationService authorization, IHostElevationSessionStore elevations, WebServerOperationStore operations,
    IPrivilegedOperationTransport helper)
{
    private static bool Success(PrivilegedOperationResult result) => result is
        { Success: true, ExitCode: 0, Version: PrivilegedOperationProtocol.Version, ProblemCode: PrivilegedProblemCode.None };

    private async Task<bool> Current(ObservationScope scope, ClaimsPrincipal user, CancellationToken ct) =>
        (await authorization.AuthorizeAsync(user, FileAuthorizationPolicies.Write)).Succeeded
        && scope == await reads.CaptureAsync(user, ct);

    internal async Task<IResult> ReadAsync(Guid operationId, ClaimsPrincipal user, CancellationToken ct)
    {
        if (operationId == Guid.Empty) return Results.BadRequest();
        var scope = await reads.CaptureAsync(user, ct);
        if (scope == null) return Results.Forbid();
        var result = await helper.ExecuteAsync(new(PrivilegedOperationKind.NginxSiteReceipt,
            OperationId: operationId, NginxChange: new(NginxApplySession.Actor(scope))), ct);
        if (scope != await reads.CaptureAsync(user, ct)) return Results.Forbid();
        if (!Success(result)) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (result.NginxChangeResult is not { } receipt) return Results.NotFound();
        return receipt.OperationId == operationId ? Results.Ok(receipt) : Results.StatusCode(StatusCodes.Status502BadGateway);
    }

    internal async Task<IResult> SubmitAsync(string id, SiteChangeIntent? intent, ApplySiteChangeRequest? apply,
        ClaimsPrincipal user, CancellationToken ct)
    {
        if (!NginxReadSession.ValidInstanceRef(id) || intent == null) return Results.BadRequest();
        if (intent.ExpectedRevision == null) return Results.StatusCode(StatusCodes.Status428PreconditionRequired);
        if (!intent.IsValid() || intent.Kind != SiteChangeKind.Update
            || intent.Changes is not [{ Kind: SiteFieldKind.ServerName or SiteFieldKind.ListenPort }]) return Results.BadRequest();
        if (apply != null && (apply.OperationId == Guid.Empty || apply.ReviewId is not { Length: 83 } review
            || !review.StartsWith("nr_", StringComparison.Ordinal) || review.AsSpan(3).IndexOfAnyExcept("0123456789abcdef") >= 0))
            return Results.BadRequest();
        var scope = await reads.CaptureAsync(user, ct);
        if (scope == null || !await Current(scope, user, ct)) return Results.Forbid();
        var key = Convert.ToHexStringLower(presenter.Session(scope));
        var command = new NginxNativeCommand(NginxApplySession.Actor(scope), id, intent, apply?.ReviewId);
        if (apply == null)
        {
            var result = await helper.ExecuteAsync(new(PrivilegedOperationKind.NginxReviewSite,
                OperationId: Guid.NewGuid(), NginxScope: key, NginxChange: command), ct);
            if (!await Current(scope, user, ct)) return Results.Forbid();
            if (result.ProblemCode == PrivilegedProblemCode.InvalidRequest) return Results.Conflict();
            if (!Success(result) || result.NginxReview is not { } preview
                || preview.ExpectedRevision != intent.ExpectedRevision)
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            return Results.Ok(preview);
        }
        bool Granted()
        {
            try { return elevations.IsGranted(user, HostElevationCapability.NginxConfigurationWrite, id); }
            catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or IOException)
            { return false; }
        }
        if (!Granted()) return Results.Json(new { problemCode = "webserver.elevation_required" }, statusCode: 403);
        var operation = apply.OperationId;
        try
        {
            return await operations.DispatchNativeSiteAsync(operation, async token =>
            {
                if (!await Current(scope, user, token) || !Granted()) return Results.Forbid();
                var result = await helper.ExecuteAsync(new(PrivilegedOperationKind.NginxPublishSite,
                    OperationId: operation, NginxScope: key, NginxChange: command), CancellationToken.None);
                if (!await Current(scope, user, token)) return Results.Forbid();
                if (!Success(result) || result.NginxChangeResult is not { } receipt || receipt.OperationId != operation)
                    return Results.StatusCode(StatusCodes.Status502BadGateway);
                return receipt.Outcome switch
                {
                    SiteChangeOutcome.Rejected => Results.Json(receipt, statusCode: 403),
                    SiteChangeOutcome.Conflict => Results.Conflict(receipt),
                    SiteChangeOutcome.ValidationFailed => Results.UnprocessableEntity(receipt),
                    _ => Results.Ok(receipt)
                };
            }, ct);
        }
        catch (InvalidOperationException e) when (e.Message == "nginx.busy") { return Results.Conflict(); }
    }
}

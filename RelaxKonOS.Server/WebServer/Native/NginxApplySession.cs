using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Privileged;
using static RelaxKonOS.Server.WebServer.NativeSiteStage;

namespace RelaxKonOS.Server.WebServer.Native;

internal interface INativeSiteExecutionFactory
{
    // Construct a side-effect-free handle. Prepare must verify the scoped target at execution.
    INativeSiteExecution Bind(ObservationScope scope, string instanceRef, ApplySiteChangeRequest request);
}

internal sealed class NginxApplySession(NginxReadSession reads, NginxPreviewSession previews,
    IHostElevationSessionStore elevations, WebServerOperationStore store, INativeSiteExecutionFactory executions)
{
    // Stable across restarts, without retaining the access token or a session-specific reference.
    internal static string Actor(ObservationScope scope) => Convert.ToHexStringLower(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { scope.HostId, scope.SubjectId, scope.WorkspaceId, scope.AppId,
            scope.Execution!.Identity })));

    private static SiteChangeResult Project(Guid id, NativeSiteCheckpoint checkpoint)
    {
        var outcome = checkpoint.Stage switch
        {
            Verified => SiteChangeOutcome.Verified,
            DiskVerified => SiteChangeOutcome.DiskVerified,
            Rejected => SiteChangeOutcome.Rejected,
            ValidationFailed => SiteChangeOutcome.ValidationFailed,
            Conflict => SiteChangeOutcome.Conflict,
            Restored => SiteChangeOutcome.Restored,
            RecoveryRequired when checkpoint.InterruptedAt is Switching or Reloading or RestoringService
                => SiteChangeOutcome.Unconfirmed,
            RecoveryRequired => SiteChangeOutcome.RecoveryRequired,
            _ => SiteChangeOutcome.InProgress
        };
        return new(id, outcome, (checkpoint.InterruptedAt ?? checkpoint.Stage).ToString(), checkpoint.Switched,
            checkpoint.ValidationPassed, checkpoint.ReloadConfirmed, checkpoint.ProbePassed, outcome != SiteChangeOutcome.InProgress);
    }

    internal async Task<IResult> GetAsync(Guid operationId, ClaimsPrincipal user, CancellationToken ct)
    {
        var scope = await reads.CaptureAsync(user, ct);
        if (scope == null) return Results.Forbid();
        var checkpoint = await store.ReadSiteChangeAsync(operationId, Actor(scope), ct);
        if (scope != await reads.CaptureAsync(user, ct)) return Results.Forbid();
        return checkpoint == null ? Results.NotFound() : Results.Ok(Project(operationId, checkpoint));
    }

    internal async Task<IResult> ApplyAsync(string id, string? siteId, ApplySiteChangeRequest request,
        ClaimsPrincipal user, CancellationToken ct)
    {
        if (request.Intent is not { } intent) return Results.BadRequest();
        if (intent.ExpectedRevision == null) return Results.StatusCode(StatusCodes.Status428PreconditionRequired);
        if (!NginxReadSession.ValidInstanceRef(id) || !intent.IsValid() || request.OperationId == Guid.Empty
            || request.ReviewId is not { Length: 83 } || !request.ReviewId.StartsWith("nr_", StringComparison.Ordinal)
            || request.ReviewId.AsSpan(3).IndexOfAnyExcept("0123456789abcdef") >= 0
            || (siteId != null) != (intent.Kind == SiteChangeKind.Delete)
            || siteId != null && siteId != intent.SiteRef) return Results.BadRequest();
        var scope = await reads.CaptureAsync(user, ct);
        if (scope == null) return Results.Forbid();
        bool Granted() => elevations.IsGranted(user, HostElevationCapability.NginxConfigurationWrite, id);
        async Task<NginxPlannedChange> Evaluate(CancellationToken token)
        {
            if (!Granted()) throw new UnauthorizedAccessException();
            var plan = await previews.EvaluateAsync(user, scope, id, intent, request.ReviewId, token);
            if (!Granted()) throw new UnauthorizedAccessException();
            return plan;
        }

        try
        {
            await previews.CheckAsync(user, scope, ct);
            if (!Granted()) return Results.Json(new { problemCode = "webserver.elevation_required" },
                statusCode: StatusCodes.Status403Forbidden);
            var checkpoint = await store.ExecuteSiteAsync(request.OperationId, Actor(scope), id, intent, request.ReviewId,
                Evaluate, executions.Bind(scope, id, request), ct);
            if (scope != await reads.CaptureAsync(user, ct)) return Results.Forbid();
            var result = Project(request.OperationId, checkpoint);
            return result.Outcome switch
            {
                SiteChangeOutcome.InProgress => Results.Accepted(WebServerApiRoutes.NativeOperations.Replace(
                    "{operationId}", request.OperationId.ToString("D")), result),
                SiteChangeOutcome.Conflict => Results.Conflict(result),
                SiteChangeOutcome.ValidationFailed => Results.UnprocessableEntity(result),
                SiteChangeOutcome.Rejected => Results.Json(result, statusCode: StatusCodes.Status403Forbidden),
                _ => Results.Ok(result)
            };
        }
        catch (UnauthorizedAccessException) { return Results.Forbid(); }
        catch (InvalidOperationException error) when (error.Message is "nginx.operation_conflict" or "nginx.busy")
        {
            return Results.Conflict();
        }
    }
}

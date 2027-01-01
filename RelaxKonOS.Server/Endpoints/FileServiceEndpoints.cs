using Microsoft.AspNetCore.Mvc;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.FileServices;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Endpoints;

public static class FileServiceEndpoints
{
    private const string ElevationTarget = "smb:managed";
    public static IEndpointRouteBuilder MapFileServiceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(FileServiceApiRoutes.Smb).RequireAuthorization().WithTags("File Services").RequireHostFeature(ServerHostFeature.FileServices);
        group.MapGet(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.Status), (HttpContext context,
            [FromServices] ShareReadSession reads, IFileServiceManager manager, CancellationToken ct) =>
            ReadAsync(context, reads, () => manager.GetStatusAsync(ct), ct)).RequireAuthorization("FileServicesRead");
        group.MapGet(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.Capabilities), (HttpContext context,
            [FromServices] ShareReadSession reads, IFileServiceManager manager, CancellationToken ct) =>
            ReadAsync(context, reads, () => manager.GetCapabilitiesAsync(ct), ct)).RequireAuthorization("FileServicesRead");
        group.MapGet(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.Shares), (HttpContext context,
            [FromServices] ShareReadSession reads, CancellationToken ct) => reads.ReadAsync(context, null, ct))
            .RequireAuthorization("FileServicesRead");
        group.MapGet(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.PendingShareOperations), (HttpContext context,
            [FromQuery] Guid? after, [FromServices] ShareReadSession reads, [FromServices] ShareOperationJournal journal, CancellationToken ct) =>
            reads.PendingAsync(context, journal, after, ct))
            .RequireAuthorization("FileServicesRead", "FileServicesManage");
        group.MapGet(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.ShareOperation), (HttpContext context,
            Guid operationId, [FromServices] ShareReadSession reads, [FromServices] ShareOperationJournal journal, CancellationToken ct) =>
            reads.OperationAsync(context, journal, operationId, ct))
            .RequireAuthorization("FileServicesRead", "FileServicesManage");
        group.MapPost(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.ShareCreationContext), (HttpContext context,
            ShareCreationLocation location, [FromServices] ShareReadSession reads, CancellationToken ct) =>
            reads.CreationContextAsync(context, location, ct))
            .RequireAuthorization("FileServicesRead", "FileServicesManage");
        group.MapPost(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.ShareApply), (HttpContext context,
            ApplyShareChange request, [FromServices] ShareChangeExecution execution, CancellationToken ct) =>
            execution.ApplyAsync(context, request, ct))
            .RequireAuthorization("FileServicesRead", "FileServicesManage");
        group.MapPost(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.SharePreview), (HttpContext context,
            ShareChangeIntent intent, [FromServices] ShareChangeReview review, CancellationToken ct) =>
            review.PreviewAsync(context, intent, ct))
            .RequireAuthorization("FileServicesRead", "FileServicesManage");
        group.MapPost(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.SharePermissionApply), (HttpContext context,
            string shareRef, ApplySharePermissions request, [FromServices] ShareChangeExecution execution, CancellationToken ct) =>
            execution.ApplyPermissionsAsync(context, shareRef, request, ct))
            .RequireAuthorization("FileServicesRead", "FileServicesManage");
        group.MapPost(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.SharePermissionPreview), (HttpContext context,
            string shareRef, SharePermissionIntent intent, [FromServices] ShareChangeReview review, CancellationToken ct) =>
            review.PreviewPermissionsAsync(context, shareRef, intent, ct))
            .RequireAuthorization("FileServicesRead", "FileServicesManage");
        group.MapGet(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.SharePermissions), (HttpContext context,
            string shareRef, [FromServices] ShareReadSession reads, CancellationToken ct) => reads.ReadAsync(context, shareRef, ct))
            .RequireAuthorization("FileServicesRead");
        group.MapGet(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.Connection), (HttpContext context,
            [FromServices] ShareReadSession reads, IFileServiceManager manager, CancellationToken ct) =>
            ReadAsync(context, reads, () => Task.FromResult(manager.GetConnectionInfo()), ct)).RequireAuthorization("FileServicesRead");
        group.MapPost(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.Start), (HttpContext context,
            [FromServices] ShareReadSession reads, IHostElevationSessionStore elevations, IFileServiceAudit audit, IFileServiceManager manager, CancellationToken ct) =>
            RunAsync(context, elevations, audit, "start", ElevationTarget, token => reads.CaptureManagementAsync(context, token),
                demand => manager.LifecycleAsync(SmbLifecycleAction.Start, demand, ct))).RequireAuthorization("FileServicesManage");
        group.MapPost(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.Stop), (HttpContext context,
            [FromServices] ShareReadSession reads, IHostElevationSessionStore elevations, IFileServiceAudit audit, IFileServiceManager manager, CancellationToken ct) =>
            RunAsync(context, elevations, audit, "stop", ElevationTarget, token => reads.CaptureManagementAsync(context, token),
                demand => manager.LifecycleAsync(SmbLifecycleAction.Stop, demand, ct))).RequireAuthorization("FileServicesManage");
        group.MapPost(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.Restart), (HttpContext context,
            [FromServices] ShareReadSession reads, IHostElevationSessionStore elevations, IFileServiceAudit audit, IFileServiceManager manager, CancellationToken ct) =>
            RunAsync(context, elevations, audit, "restart", ElevationTarget, token => reads.CaptureManagementAsync(context, token),
                demand => manager.LifecycleAsync(SmbLifecycleAction.Restart, demand, ct))).RequireAuthorization("FileServicesManage");
        // Samba credentials are Linux-only. Windows deliberately exposes neither credential
        // state nor a password endpoint because it never manages Windows host accounts.
        if (OperatingSystem.IsLinux())
        {
            group.MapGet(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.Users), (HttpContext context,
                [FromServices] ShareReadSession reads, IFileServiceManager manager, CancellationToken ct) =>
                ReadAsync(context, reads, () => manager.ListUsersAsync(ct), ct)).RequireAuthorization("FileServicesRead");
            group.MapPost(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.EnableUser), (string username, HttpContext context,
                [FromServices] ShareReadSession reads, IHostElevationSessionStore elevations, IFileServiceAudit audit, IFileServiceManager manager, CancellationToken ct) =>
                RunAsync(context, elevations, audit, "user-enable", username, token => reads.CaptureManagementAsync(context, token),
                    demand => manager.SetUserEnabledAsync(username, true, demand, ct))).RequireAuthorization("FileServicesManage");
            group.MapPost(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.DisableUser), (string username, HttpContext context,
                [FromServices] ShareReadSession reads, IHostElevationSessionStore elevations, IFileServiceAudit audit, IFileServiceManager manager, CancellationToken ct) =>
                RunAsync(context, elevations, audit, "user-disable", username, token => reads.CaptureManagementAsync(context, token),
                    demand => manager.SetUserEnabledAsync(username, false, demand, ct))).RequireAuthorization("FileServicesManage");
            group.MapPut(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.UserPassword), (string username, SetSambaPasswordRequest request, HttpContext context,
                [FromServices] ShareReadSession reads, IHostElevationSessionStore elevations, IFileServiceAudit audit, IFileServiceManager manager, CancellationToken ct) =>
                RunAsync(context, elevations, audit, "user-password", username, token => reads.CaptureManagementAsync(context, token),
                    demand => manager.SetUserPasswordAsync(username, request.Password, demand, ct))).RequireAuthorization("FileServicesManage");
        }
        return app;
    }
    internal delegate Task<FileServiceOperationResultDto> SmbMutation(Func<Task> demandAccess);
    private sealed class DispatchDenied(IResult refusal) : Exception
    {
        internal IResult Refusal { get; } = refusal;
    }

    internal static async Task<IResult> RunAsync(HttpContext context, IHostElevationSessionStore elevations,
        IFileServiceAudit audit, string action, string resource, Func<CancellationToken, Task<ObservationScope?>> capture,
        SmbMutation operation)
    {
        context.Response.Headers.CacheControl = "no-store";
        var ct = context.RequestAborted;
        var actor = context.User;
        var scope = await capture(ct);
        if (scope == null) return Results.Forbid();
        static IResult ElevationRequired() => Results.Problem(statusCode: 403, extensions: new Dictionary<string, object?>
            { ["problemCode"] = FileServiceProblemCodes.ElevationRequired });
        bool Elevated() => elevations.IsGranted(actor, HostElevationCapability.SmbManage, ElevationTarget);
        async Task DemandAccess()
        {
            if (scope != await capture(ct)) throw new DispatchDenied(Results.Forbid());
            if (!Elevated()) throw new DispatchDenied(ElevationRequired());
            ct.ThrowIfCancellationRequested();
        }

        if (!Elevated()) return ElevationRequired();
        if (!await audit.AvailableAsync(ct))
            return Results.Problem(statusCode: 503, extensions: new Dictionary<string, object?>
                { ["problemCode"] = FileServiceProblemCodes.AuditUnavailable });
        FileServiceOperationResultDto result;
        try
        {
            await DemandAccess();
            // The manager checks again under SmbGate after provider detection.
            result = await operation(DemandAccess);
        }
        catch (DispatchDenied error) { return error.Refusal; }
        catch (FileServiceReadException error)
        {
            return scope == await capture(ct) ? ReadProblem(error) : Results.Forbid();
        }

        // Always audit the original caller after dispatch, even on disconnect.
        IResult response;
        try
        {
            await audit.WriteAsync(actor, action, resource, result.Succeeded, result.ProblemCode, result.OperationId, CancellationToken.None);
            response = result.Succeeded ? Results.Ok(result) : Results.Problem(statusCode: Status(result.ProblemCode),
                extensions: new Dictionary<string, object?> { ["problemCode"] = result.ProblemCode, ["operationId"] = result.OperationId });
        }
        catch (Exception)
        {
            response = Results.Problem(statusCode: 503, extensions: new Dictionary<string, object?>
            {
                ["problemCode"] = FileServiceProblemCodes.AuditIncomplete, ["operationId"] = result.OperationId,
                ["operationSucceeded"] = result.Succeeded, ["operationProblemCode"] = result.ProblemCode
            });
        }
        return scope == await capture(CancellationToken.None) ? response : Results.Forbid();
    }
    private static int Status(string? code) => code is FileServiceProblemCodes.ShareConflict ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest;
    internal static Observation<FileShareItem> RestrictShareActions(Observation<FileShareItem> observation, bool canManage)
    {
        if (canManage) return observation;
        return observation with
        {
            Items = observation.Items.Select(item => item with
            {
                Resource = item.Resource with
                {
                    Actions = item.Resource.Actions.Select(action => new ActionDecision(action.Action,
                        ActionAvailability.Denied, "management_required")).ToArray()
                }
            }).ToArray()
        };
    }

    internal static async Task<IResult> ReadAsync<T>(HttpContext context, ShareReadSession reads,
        Func<Task<T>> read, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var scope = await reads.CaptureAsync(context.User, ct);
        if (scope == null) return Results.Forbid();
        IResult response;
        try { response = Results.Ok(await read()); }
        catch (FileServiceReadException error) { response = ReadProblem(error); }
        return scope == await reads.CaptureAsync(context.User, ct) ? response : Results.Forbid();
    }
    private static IResult ReadProblem(FileServiceReadException error) => Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
        extensions: new Dictionary<string, object?> { ["problemCode"] = error.ProblemCode });
}

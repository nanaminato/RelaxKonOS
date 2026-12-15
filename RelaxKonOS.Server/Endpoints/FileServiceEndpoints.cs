using Microsoft.AspNetCore.Mvc;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.FileServices;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.HostMode;

namespace RelaxKonOS.Server.Endpoints;

public static class FileServiceEndpoints
{
    private const string ElevationTarget = "smb:managed";
    public static IEndpointRouteBuilder MapFileServiceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(FileServiceApiRoutes.Smb).RequireAuthorization().WithTags("File Services").RequireHostFeature(ServerHostFeature.FileServices);
        group.MapGet(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.Status), (IFileServiceManager manager, CancellationToken ct) => manager.GetStatusAsync(ct)).RequireAuthorization("FileServicesRead");
        group.MapGet(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.Capabilities), (IFileServiceManager manager, CancellationToken ct) => manager.GetCapabilitiesAsync(ct)).RequireAuthorization("FileServicesRead");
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
        group.MapGet(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.Connection), (IFileServiceManager manager) => Results.Ok(manager.GetConnectionInfo())).RequireAuthorization("FileServicesRead");
        group.MapPost(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.Start), (HttpContext context, IHostElevationSessionStore elevations, IFileServiceAudit audit, IFileServiceManager manager, CancellationToken ct) => RunAsync(context, elevations, audit, "start", ElevationTarget, () => manager.LifecycleAsync(SmbLifecycleAction.Start, ct))).RequireAuthorization("FileServicesManage");
        group.MapPost(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.Stop), (HttpContext context, IHostElevationSessionStore elevations, IFileServiceAudit audit, IFileServiceManager manager, CancellationToken ct) => RunAsync(context, elevations, audit, "stop", ElevationTarget, () => manager.LifecycleAsync(SmbLifecycleAction.Stop, ct))).RequireAuthorization("FileServicesManage");
        group.MapPost(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.Restart), (HttpContext context, IHostElevationSessionStore elevations, IFileServiceAudit audit, IFileServiceManager manager, CancellationToken ct) => RunAsync(context, elevations, audit, "restart", ElevationTarget, () => manager.LifecycleAsync(SmbLifecycleAction.Restart, ct))).RequireAuthorization("FileServicesManage");
        group.MapPost(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.Shares), (UpsertFileShareRequest request, HttpContext context, IHostElevationSessionStore elevations, IFileServiceAudit audit, IFileServiceManager manager, CancellationToken ct) => RunAsync(context, elevations, audit, "share-create", request.Path, () => manager.CreateShareAsync(request, ct))).RequireAuthorization("FileServicesManage");
        group.MapPut(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.ShareById), (string shareId, UpsertFileShareRequest request, HttpContext context, IHostElevationSessionStore elevations, IFileServiceAudit audit, IFileServiceManager manager, CancellationToken ct) => RunAsync(context, elevations, audit, "share-update", shareId, () => manager.UpdateShareAsync(shareId, request, ct))).RequireAuthorization("FileServicesManage");
        // Samba credentials are Linux-only. Windows deliberately exposes neither credential
        // state nor a password endpoint because it never manages Windows host accounts.
        if (OperatingSystem.IsLinux())
        {
            group.MapGet(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.Users), (IFileServiceManager manager, CancellationToken ct) => ReadAsync(() => manager.ListUsersAsync(ct))).RequireAuthorization("FileServicesRead");
            group.MapPost(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.EnableUser), (string username, HttpContext context, IHostElevationSessionStore elevations, IFileServiceAudit audit, IFileServiceManager manager, CancellationToken ct) => RunAsync(context, elevations, audit, "user-enable", username, () => manager.SetUserEnabledAsync(username, true, ct))).RequireAuthorization("FileServicesManage");
            group.MapPost(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.DisableUser), (string username, HttpContext context, IHostElevationSessionStore elevations, IFileServiceAudit audit, IFileServiceManager manager, CancellationToken ct) => RunAsync(context, elevations, audit, "user-disable", username, () => manager.SetUserEnabledAsync(username, false, ct))).RequireAuthorization("FileServicesManage");
            group.MapPut(FileServiceApiRoutes.RelativeToSmb(FileServiceApiRoutes.UserPassword), (string username, SetSambaPasswordRequest request, HttpContext context, IHostElevationSessionStore elevations, IFileServiceAudit audit, IFileServiceManager manager, CancellationToken ct) => RunAsync(context, elevations, audit, "user-password", username, () => manager.SetUserPasswordAsync(username, request.Password, ct))).RequireAuthorization("FileServicesManage");
        }
        return app;
    }
    internal static async Task<IResult> RunAsync(HttpContext context, IHostElevationSessionStore elevations, IFileServiceAudit audit, string action, string resource, Func<Task<FileServiceOperationResultDto>> operation)
    {
        if (!elevations.IsGranted(context.User, HostElevationCapability.SmbManage, ElevationTarget))
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, extensions: new Dictionary<string, object?> { ["problemCode"] = FileServiceProblemCodes.ElevationRequired });
        if (!await audit.AvailableAsync(context.RequestAborted))
            return Results.Problem(statusCode: 503, extensions: new Dictionary<string, object?>
                { ["problemCode"] = FileServiceProblemCodes.AuditUnavailable });
        if (!elevations.IsGranted(context.User, HostElevationCapability.SmbManage, ElevationTarget))
            return Results.Problem(statusCode: 403, extensions: new Dictionary<string, object?>
                { ["problemCode"] = FileServiceProblemCodes.ElevationRequired });
        FileServiceOperationResultDto result;
        try { result = await operation(); }
        catch (FileServiceReadException error) { return ReadProblem(error); }
        // The mutation has completed; audit is part of its durable outcome and must not be
        // dropped merely because the originating HTTP request disconnected.
        try { await audit.WriteAsync(context.User, action, resource, result.Succeeded, result.ProblemCode, result.OperationId, CancellationToken.None); }
        catch (Exception)
        {
            return Results.Problem(statusCode: 503, extensions: new Dictionary<string, object?>
            {
                ["problemCode"] = FileServiceProblemCodes.AuditIncomplete, ["operationId"] = result.OperationId,
                ["operationSucceeded"] = result.Succeeded, ["operationProblemCode"] = result.ProblemCode
            });
        }
        return result.Succeeded ? Results.Ok(result) : Results.Problem(statusCode: Status(result.ProblemCode), extensions: new Dictionary<string, object?> { ["problemCode"] = result.ProblemCode, ["operationId"] = result.OperationId });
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

    private static async Task<IResult> ReadAsync<T>(Func<Task<T>> read)
    {
        try { return Results.Ok(await read()); }
        catch (FileServiceReadException error) { return ReadProblem(error); }
    }
    private static IResult ReadProblem(FileServiceReadException error) => Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
        extensions: new Dictionary<string, object?> { ["problemCode"] = error.ProblemCode });
}

using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Endpoints;

public static class InstallationEndpoints
{
    public static IEndpointRouteBuilder MapInstallationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(InstallationApiRoutes.Root).WithTags("Installations").RequireHostFeature(ServerHostFeature.AgentInstallation);
        var changes = group.MapGroup("").RequireAuthorization(RuntimeCatalogEndpoints.ManagePolicy)
            .AddEndpointFilter(AuthorizeChangeAsync);
        var reads = group.MapGroup("").RequireAuthorization(RuntimeCatalogEndpoints.ReadPolicy);
        changes.MapPost(InstallationApiRoutes.StartPattern, (string service, string kind, JsonElement request,
            HttpContext http, InstallationCoordinator coordinator, IHostElevationSessionStore elevations) =>
        {
            if (!TryEnum(service, out InstallationServiceId id) || !TryEnum(kind, out InstallationOperationKind operationKind))
                return ProblemMapping.Create(InstallationProblemCodes.InvalidRequest, 400);
            if (!CanInstall(http.User, id)) return ProblemMapping.Create("installation.permission_denied", 403);
            if (!elevations.IsGranted(http.User, Capability(id), Target(id))) return ProblemMapping.Create("elevation-required", 403);
            var access = ObservationRequestAccess.For(http);
            void RequireAdmission()
            {
                if (!access.CurrentAsync().GetAwaiter().GetResult() || !CanInstall(http.User, id))
                    throw new InstallationException("installation.permission_denied", 403);
                if (!elevations.IsGranted(http.User, Capability(id), Target(id)))
                    throw new InstallationException("elevation-required", 403);
                http.RequestAborted.ThrowIfCancellationRequested();
            }
            try
            {
                var operation = coordinator.StartInteractive(RequireAdmission, id, operationKind, request, InstallationActor(http.User, id),
                    http.Request.Headers["Idempotency-Key"].ToString());
                return Results.Accepted(InstallationApiRoutes.Operation(operation.OperationId), operation);
            }
            catch (InstallationException error) when (error.StatusCode == 403)
            {
                return ProblemMapping.Create(error.ProblemCode, error.StatusCode);
            }
        });
        changes.MapPost(InstallationApiRoutes.FileReferencePattern, (string service, CreateInstallationFileReferenceRequest request,
            HttpContext http, InstallationFileReferenceStore references) =>
        {
            if (!TryEnum(service, out InstallationServiceId id) || !ArchiveService(id) || !CanInstall(http.User, id))
                return ProblemMapping.Create("installation.permission_denied", 403);
            return Results.Ok(references.Create(id, ObservationRequestAccess.For(http).Actor, request.Path));
        });
        changes.MapPost(InstallationApiRoutes.PackagePattern, async (string service, HttpContext http,
            InstallationFileReferenceStore references) =>
        {
            if (!TryEnum(service, out InstallationServiceId id) || !ArchiveService(id) || !CanInstall(http.User, id))
                return ProblemMapping.Create("installation.permission_denied", 403);
            if (!http.Request.HasFormContentType)
                return ProblemMapping.Create(InstallationProblemCodes.FileReferenceUnavailable, 400);
            var maximumRequestBytes = InstallationFileReferenceStore.MaximumUploadedPackageBytes + 65536;
            if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = maximumRequestBytes;
            if (http.Request.ContentLength > maximumRequestBytes || !MediaTypeHeaderValue.TryParse(http.Request.ContentType, out var mediaType))
                return ProblemMapping.Create(InstallationProblemCodes.FileReferenceUnavailable, 400);
            var boundary = HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value;
            if (!mediaType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(boundary) || boundary.Length > 128)
                return ProblemMapping.Create(InstallationProblemCodes.FileReferenceUnavailable, 400);
            try
            {
                var reader = new MultipartReader(boundary, http.Request.Body);
                var section = await reader.ReadNextSectionAsync(http.RequestAborted);
                if (section is null || !ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                    || !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase)
                    || HeaderUtilities.RemoveQuotes(disposition.Name).Value != "package")
                    return ProblemMapping.Create(InstallationProblemCodes.FileReferenceUnavailable, 400);
                var fileName = HeaderUtilities.RemoveQuotes(disposition.FileNameStar.HasValue ? disposition.FileNameStar : disposition.FileName).Value;
                if (string.IsNullOrWhiteSpace(fileName))
                    return ProblemMapping.Create(InstallationProblemCodes.FileReferenceUnavailable, 400);
                var access = ObservationRequestAccess.For(http);
                if (!await access.CurrentAsync() || !CanInstall(http.User, id)) return Results.Forbid();
                var staged = await references.StageUploadAsync(id, access.Actor, fileName, section.Body,
                    declaredLength: null, cancellationToken: http.RequestAborted);
                var handedOff = false;
                try
                {
                    if (await reader.ReadNextSectionAsync(http.RequestAborted) != null)
                        return ProblemMapping.Create(InstallationProblemCodes.FileReferenceUnavailable, 400);
                    var result = Results.Ok(staged);
                    handedOff = true;
                    return result;
                }
                finally
                {
                    if (!handedOff) references.Discard(id, access.Actor, staged.Id);
                }
            }
            catch (Exception e) when (e is InvalidDataException or IOException && !http.RequestAborted.IsCancellationRequested)
            {
                return ProblemMapping.Create(InstallationProblemCodes.FileReferenceUnavailable, 400);
            }
        });
        reads.MapGet(InstallationApiRoutes.ActivePattern, (string service, HttpContext http,
            InstallationCoordinator coordinator, [Microsoft.AspNetCore.Mvc.FromServices] ObservationScopeFactory scopes) =>
            ReadReceiptAsync(http, scopes, (actor, control) =>
            {
                if (!TryEnum(service, out InstallationServiceId id))
                    return ProblemMapping.Create(InstallationProblemCodes.InvalidRequest, 400);
                var entry = coordinator.GetActive(id, InstallationActor(actor, id), control && CanInstall(actor, id));
                return entry is null ? Results.NotFound() : Results.Ok(entry.Operation);
            }));
        reads.MapGet(InstallationApiRoutes.OperationPattern, (Guid operationId, HttpContext http,
            InstallationCoordinator coordinator, [Microsoft.AspNetCore.Mvc.FromServices] ObservationScopeFactory scopes) =>
            ReadReceiptAsync(http, scopes, (actor, control) =>
            {
                var entry = coordinator.Get(operationId);
                return entry != null && CanObserve(actor, entry, control) ? Results.Ok(entry.Operation) : Results.NotFound();
            }));
        changes.MapPost(InstallationApiRoutes.CancelPattern, async (Guid operationId, HttpContext http, InstallationCoordinator coordinator) =>
        {
            var key = http.Request.Headers["Idempotency-Key"].ToString();
            if (string.IsNullOrWhiteSpace(key) || key.Length > 128) return ProblemMapping.Create(InstallationProblemCodes.IdempotencyRequired, 400);
            var entry = coordinator.Get(operationId);
            if (entry is null || !CanInstall(http.User, entry.Operation.Service)) return Results.NotFound();
            return Results.Ok(await coordinator.CancelAsync(operationId, http.RequestAborted));
        });
        return app;
    }

    private static bool ArchiveService(InstallationServiceId service) =>
        service is InstallationServiceId.Nginx or InstallationServiceId.Mihomo or InstallationServiceId.Frp;

    private static string InstallationActor(ClaimsPrincipal user, InstallationServiceId service)
    {
        if (!ArchiveService(service)) return Actor(user);
        if (!Guid.TryParse(user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier), out var subject) ||
            !Guid.TryParse(user.FindFirstValue("workspace_id"), out var workspace))
            throw new UnauthorizedAccessException();
        return ObservationRequestAccess.Owner(Environment.MachineName, subject, workspace, user.FindFirstValue("app_id"));
    }

    private static async ValueTask<object?> AuthorizeChangeAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var http = invocation.HttpContext;
        InstallationFileReferenceDto? staged = null;
        InstallationServiceId service = default;
        string? owner = null;
        try
        {
            var result = await ObservationRequestAccess.InstallationFilterAsync(invocation, async context =>
            {
                var actor = ObservationRequestAccess.For(http).Actor;
                var response = await next(context);
                if (response is IValueHttpResult { Value: InstallationFileReferenceDto reference })
                {
                    service = Enum.Parse<InstallationServiceId>((string)http.Request.RouteValues["service"]!, true);
                    owner = actor;
                    staged = reference;
                }
                return response;
            });
            if (staged != null)
            {
                if (result is not IValueHttpResult { Value: InstallationFileReferenceDto } || !CanInstall(http.User, service))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                http.RequestAborted.ThrowIfCancellationRequested();
                staged = null;
            }
            return result;
        }
        finally
        {
            if (staged != null)
                http.RequestServices.GetRequiredService<InstallationFileReferenceStore>().Discard(service, owner!, staged.Id);
        }
    }

    private static Task<IResult> ReadReceiptAsync(HttpContext http, ObservationScopeFactory scopes,
        Func<ClaimsPrincipal, bool, IResult> read) =>
        scopes.ReadAsync(http, ObservationPolicy.Components, async (actor, _, token) =>
        {
            var auth = http.RequestServices.GetRequiredService<IAuthorizationService>();
            async Task<bool> Control() =>
                (await auth.AuthorizeAsync(actor, null, RuntimeCatalogEndpoints.ManagePolicy)).Succeeded;
            var control = await Control();
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(actor, http.User)) return Results.Forbid();
            var result = read(actor, control);
            return await Control() == control ? result : Results.Forbid();
        }, http.RequestAborted);

    // A service-specific install claim can restrict future administrator roles. Ordinary app grants are never consulted.
    public static bool CanInstall(ClaimsPrincipal user, InstallationServiceId service) =>
        (user.IsInRole("controller") || user.HasClaim("role", "controller"))
        && (!user.HasClaim(x => x.Type == "installation:install") || user.HasClaim("installation:install", Target(service)));
    internal static bool CanObserve(ClaimsPrincipal user, InstallationEntry entry, bool control) =>
        control && CanInstall(user, entry.Operation.Service) ||
        entry.ActorReference == InstallationOperationStore.Reference(InstallationActor(user, entry.Operation.Service));
    public static string Actor(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub") ?? throw new UnauthorizedAccessException();
    private static bool TryEnum<T>(string value, out T result) where T : struct, Enum => Enum.TryParse(value, true, out result)
        && Enum.IsDefined(result) && !int.TryParse(value, out _);
    public static string Target(InstallationServiceId service) => service == InstallationServiceId.Frp ? "frp" : service.ToString().ToLowerInvariant();
    public static HostElevationCapability Capability(InstallationServiceId service) => service switch
    {
        InstallationServiceId.Smb => HostElevationCapability.SmbInstall,
        InstallationServiceId.Nginx => HostElevationCapability.NginxInstall,
        InstallationServiceId.Frp => HostElevationCapability.FrpInstall,
        InstallationServiceId.Mihomo => HostElevationCapability.MihomoInstall,
        InstallationServiceId.SingBox => HostElevationCapability.SingBoxInstall,
        InstallationServiceId.Docker => HostElevationCapability.DockerInstall,
        InstallationServiceId.Squid => HostElevationCapability.ProxyServiceAction,
        InstallationServiceId.PostgreSql or InstallationServiceId.MySql => HostElevationCapability.NativeServiceAction,
            InstallationServiceId.PostgreSqlAccounts or InstallationServiceId.MySqlAccounts => HostElevationCapability.DatabaseAccountsManage,
            InstallationServiceId.PostgreSqlAdminRecovery or InstallationServiceId.MySqlAdminRecovery => HostElevationCapability.DatabaseAdminRecovery,
            InstallationServiceId.PostgreSqlRemoteAccess or InstallationServiceId.MySqlRemoteAccess => HostElevationCapability.DatabaseRemoteAccess,
            InstallationServiceId.PostgreSqlMaintenance or InstallationServiceId.MySqlMaintenance => HostElevationCapability.DatabaseMaintenance,
            InstallationServiceId.PostgreSqlBackupAutomation => HostElevationCapability.DatabaseBackupAutomation,
        InstallationServiceId.Git => HostElevationCapability.GitPackageInstall,
        InstallationServiceId.Tailscale => HostElevationCapability.HostNetworkChange,
        _ => throw new ArgumentOutOfRangeException(nameof(service))
    };
}

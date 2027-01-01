using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.EventAlerts;
using RelaxKonOS.Protocol.Observability;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.Observability;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Server.Endpoints;

/// <summary>Authenticated query and controlled action API for durable operational alerts.</summary>
public static class EventAlertEndpoints
{
    public const string ReadPolicy = "EventsRead";
    public const string ManagePolicy = "EventsManage";
    public const string CriticalSuppressPolicy = "EventsCriticalSuppress";

    internal sealed record CriticalReview(IHostElevationSessionStore Grants, string Target)
    {
        internal bool IsGranted(ClaimsPrincipal principal) =>
            Grants.IsGranted(principal, HostElevationCapability.CriticalAlertSuppress, Target);
    }

    public static IEndpointRouteBuilder MapEventAlertEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(EventAlertApiRoutes.Root).RequireAuthorization().WithTags("EventAlerts");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["Referrer-Policy"] = "no-referrer";
            var principal = http.User;
            var authorization = http.RequestServices.GetRequiredService<IAuthorizationService>();
            var policy = HttpMethods.IsGet(http.Request.Method) ? ReadPolicy : ManagePolicy;
            if (!(await authorization.AuthorizeAsync(principal, http, policy)).Succeeded) return Results.Forbid();
            if (http.Request.RouteValues.TryGetValue("alertId", out var route) && Guid.TryParse(route?.ToString(), out var id))
            {
                var store = http.RequestServices.GetRequiredService<EventAlertStore>();
                OperationalAlertDto? alert;
                try { alert = await store.GetAlertAsync(id, http.RequestAborted); }
                catch (SqliteException) { return Problem(EventAlertProblemCodes.StoreUnavailable, 503); }
                if (!ReferenceEquals(principal, http.User) || !(await authorization.AuthorizeAsync(principal, http, policy)).Succeeded)
                    return Results.Forbid();
                if (alert is null) return Results.NotFound();
                if (!await new EventAlertAccess(http).CanReadAsync(alert)) return Results.Forbid();
                http.Items[ReviewedAlert] = alert;
            }
            var result = await next(context);
            if (!ReferenceEquals(principal, http.User)) return Results.Forbid();
            result = await new EventAlertAccess(http).ProjectAsync(result);
            http.RequestAborted.ThrowIfCancellationRequested();
            return ReferenceEquals(principal, http.User) &&
                (await authorization.AuthorizeAsync(principal, http, policy)).Succeeded
                ? result : Results.Forbid();
        });
        group.MapGet("/events", async (int? pageSize, string? cursor, string? type, string? severity,
            string? source, EventAlertStore store, CancellationToken ct) =>
        {
            if (!TryFilter(severity, out EventAlertSeverity? level) || !TryFilter(source, out OperationalEventSource? producer))
                return Problem(EventAlertProblemCodes.InvalidRequest, 400);
            return await HandleAsync(() => store.ListEventsAsync(pageSize ?? 50, cursor, type, level, producer, ct));
        }).RequireAuthorization(ReadPolicy);
        group.MapGet("/alerts", async (int? pageSize, string? cursor, string? status,
            string? severity, EventAlertStore store, CancellationToken ct) =>
        {
            if (!TryFilter(status, out OperationalAlertStatus? state) || !TryFilter(severity, out EventAlertSeverity? level))
                return Problem(EventAlertProblemCodes.InvalidRequest, 400);
            return await HandleAsync(() => store.ListAlertsAsync(pageSize ?? 50, cursor, state, level, ct));
        }).RequireAuthorization(ReadPolicy);
        group.MapGet("/alerts/{alertId:guid}", async (Guid alertId, HttpContext http, EventAlertStore store,
            ISecurityAuditWriter audit, ICorrelationContextAccessor correlation, CancellationToken ct) =>
        {
            var detail = await store.GetDetailAsync(alertId, ct);
            if (detail is null) return Results.NotFound();
            if (!await AuditAsync(audit, correlation, "event-alerts.detail.read", http.User, alertId, ct)) return Problem(EventAlertProblemCodes.AuditUnavailable, 503);
            return Results.Ok(detail);
        }).RequireAuthorization(ReadPolicy);
        group.MapPost("/alerts/{alertId:guid}/acknowledgement", async (Guid alertId, long expectedVersion, AcknowledgeAlertRequest request,
            HttpContext http, EventAlertStore store, IObservabilitySanitizer sanitizer, ISecurityAuditWriter audit,
            ICorrelationContextAccessor correlation, CancellationToken ct) =>
        {
            if (expectedVersion < 1) return Problem(EventAlertProblemCodes.InvalidRequest, 400);
            var scope = CaptureWrite(http, expectedVersion);
            if (!TryNote(request.Note, sanitizer, required: false, out var note)) return Problem(EventAlertProblemCodes.InvalidRequest, 400);
            if (!await AuditAsync(audit, correlation, "event-alerts.acknowledge", http.User, alertId, ct)) return Problem(EventAlertProblemCodes.AuditUnavailable, 503);
            return await MutationResultAsync(() => store.AcknowledgeAsync(alertId, scope, note, ct));
        }).RequireAuthorization(ManagePolicy);
        group.MapPost("/alerts/{alertId:guid}/resolve", async (Guid alertId, long expectedVersion, ResolveAlertRequest request,
            HttpContext http, EventAlertStore store, IObservabilitySanitizer sanitizer, ISecurityAuditWriter audit,
            ICorrelationContextAccessor correlation, CancellationToken ct) =>
        {
            if (expectedVersion < 1) return Problem(EventAlertProblemCodes.InvalidRequest, 400);
            var scope = CaptureWrite(http, expectedVersion);
            if (!TryNote(request.Reason, sanitizer, required: true, out var reason)) return Problem(EventAlertProblemCodes.InvalidRequest, 400);
            var alert = (OperationalAlertDto)http.Items[ReviewedAlert]!;
            if (alert.Version != expectedVersion) return Problem(EventAlertProblemCodes.VersionConflict, 409);
            if (!EventAlertCatalog.TryGet(alert.Type, out var definition) || !definition.AllowsManualResolution)
                return Problem(EventAlertProblemCodes.ManualResolutionNotAllowed, 409);
            if (!await AuditAsync(audit, correlation, "event-alerts.resolve", http.User, alertId, ct)) return Problem(EventAlertProblemCodes.AuditUnavailable, 503);
            return await MutationResultAsync(() => store.ResolveAsync(alertId, scope, reason!, ct));
        }).RequireAuthorization(ManagePolicy);
        group.MapPost("/alerts/{alertId:guid}/suppression", async (Guid alertId, long expectedVersion, SuppressAlertRequest request,
            HttpContext http, EventAlertStore store, EventAlertsOptions options, IObservabilitySanitizer sanitizer,
            ISecurityAuditWriter audit, ICorrelationContextAccessor correlation, IAuthorizationService authorization, CancellationToken ct) =>
        {
            if (expectedVersion < 1) return Problem(EventAlertProblemCodes.InvalidRequest, 400);
            var scope = CaptureWrite(http, expectedVersion);
            if (!TryNote(request.Reason, sanitizer, required: true, out var reason)
                || request.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1) || request.ExpiresAt > DateTimeOffset.UtcNow.AddHours(options.MaximumSuppressionHours))
                return Problem(EventAlertProblemCodes.SuppressionInvalid, 400);
            var alert = (OperationalAlertDto)http.Items[ReviewedAlert]!;
            if (alert.Version != expectedVersion) return Problem(EventAlertProblemCodes.VersionConflict, 409);
            if (alert.Severity == EventAlertSeverity.Critical)
            {
                if (request.ExpiresAt.Ticks % TimeSpan.TicksPerSecond != 0)
                    return Problem(EventAlertProblemCodes.SuppressionInvalid, 400);
                var review = new CriticalReview(http.RequestServices.GetRequiredService<IHostElevationSessionStore>(),
                    request.ElevationTarget(alertId, expectedVersion));
                if (!(await authorization.AuthorizeAsync(http.User, review, CriticalSuppressPolicy)).Succeeded)
                    return Problem("elevation-required", 403);
                var checkManage = scope.IsCurrent;
                scope = scope with { IsCurrent = async () => await checkManage() &&
                    (await authorization.AuthorizeAsync(http.User, review, CriticalSuppressPolicy)).Succeeded };
            }
            if (!await AuditAsync(audit, correlation, "event-alerts.suppress", http.User, alertId, ct)) return Problem(EventAlertProblemCodes.AuditUnavailable, 503);
            return await MutationResultAsync(() => store.SuppressAsync(alertId, scope, reason!, request.ExpiresAt, ct));
        }).RequireAuthorization(ManagePolicy);
        group.MapDelete("/alerts/{alertId:guid}/suppression", async (Guid alertId, long expectedVersion, HttpContext http, EventAlertStore store,
            ISecurityAuditWriter audit, ICorrelationContextAccessor correlation, CancellationToken ct) =>
        {
            if (expectedVersion < 1) return Problem(EventAlertProblemCodes.InvalidRequest, 400);
            var scope = CaptureWrite(http, expectedVersion);
            if (!await AuditAsync(audit, correlation, "event-alerts.unsuppress", http.User, alertId, ct)) return Problem(EventAlertProblemCodes.AuditUnavailable, 503);
            return await MutationResultAsync(() => store.RemoveSuppressionAsync(alertId, scope, ct));
        }).RequireAuthorization(ManagePolicy);
        return app;
    }

    // Minimal API query binding does not apply the JSON enum naming policy.
    // Require the same named value as the response, including multiword sources.
    private static bool TryFilter<T>(string? value, out T? filter) where T : struct, Enum
    {
        filter = null;
        if (value is null) return true;
        foreach (var item in Enum.GetValues<T>())
        {
            if (System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(item.ToString()) != value) continue;
            filter = item;
            return true;
        }
        return false;
    }

    private static async Task<IResult> HandleAsync<T>(Func<Task<T>> action)
    {
        try { return Results.Ok(await action()); }
        catch (ArgumentException exception) when (exception.Message == EventAlertProblemCodes.InvalidCursor) { return Problem(EventAlertProblemCodes.InvalidCursor, 400); }
        catch (SqliteException) { return Problem(EventAlertProblemCodes.StoreUnavailable, 503); }
    }
    private static readonly object ReviewedAlert = new();

    private static EventAlertStore.WriteScope CaptureWrite(HttpContext http, long expectedVersion)
    {
        var principal = http.User;
        var authorization = http.RequestServices.GetRequiredService<IAuthorizationService>();
        var reviewed = (OperationalAlertDto)http.Items[ReviewedAlert]!;
        return new(Actor(principal), expectedVersion, async () =>
            ReferenceEquals(principal, http.User) && !http.RequestAborted.IsCancellationRequested &&
            (await authorization.AuthorizeAsync(principal, http, ManagePolicy)).Succeeded &&
            await new EventAlertAccess(http).CanReadAsync(reviewed));
    }

    private static async Task<IResult> MutationResultAsync(Func<Task<OperationalAlertDto?>> action)
    {
        try { return await action() is { } alert ? Results.Ok(alert) : Results.NotFound(); }
        catch (UnauthorizedAccessException) { return Results.Forbid(); }
        catch (InvalidOperationException exception) when (exception.Message is EventAlertProblemCodes.InvalidTransition or EventAlertProblemCodes.VersionConflict)
        { return Problem(exception.Message, 409); }
        catch (SqliteException) { return Problem(EventAlertProblemCodes.StoreUnavailable, 503); }
    }
    private static bool TryNote(string? input, IObservabilitySanitizer sanitizer, bool required, out string? note)
    {
        note = null;
        if (string.IsNullOrWhiteSpace(input)) return !required;
        if (input.Length is < 1 or > 512) return false;
        note = sanitizer.SanitizeSummary(input, 512);
        return note.Length > 0;
    }
    private static string Actor(ClaimsPrincipal user) => user.FindFirst("sub")?.Value ?? user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "authenticated-user";
    private static async Task<bool> AuditAsync(ISecurityAuditWriter audit, ICorrelationContextAccessor correlation, string action, ClaimsPrincipal user, Guid alertId, CancellationToken ct) =>
        await audit.TryWriteAsync(new SecurityAuditEvent(1400, "configuration.changed", ObservabilityOutcome.Started, "event-alerts",
            correlation.Current?.CorrelationId ?? Guid.NewGuid(), DateTimeOffset.UtcNow, "server", action, ActorReference: Actor(user),
            ResourceType: "event-alert", ResourceReference: alertId.ToString("D")), ct);
    private static IResult Problem(string code, int status) => Results.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["problemCode"] = code });
}

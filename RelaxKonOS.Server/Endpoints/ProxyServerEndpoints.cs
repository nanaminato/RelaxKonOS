using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Server.Residency;

namespace RelaxKonOS.Server.Endpoints;

/// <summary>
/// Proxy Server management API. Reads are role-gated, runtime and configuration mutations are queued in the durable host
/// ledger with an idempotency key, and only the export endpoints can return connection secrets.
/// </summary>
public static class ProxyServerEndpoints
{
    private const string ReadPolicy = "ProxyRead";
    private const string ManagePolicy = "ProxyManage";
    private const string ExportPolicy = "ProxyServerExport";
    public const string SubscriptionRateLimitPolicy = "proxy-subscription";

    public static IEndpointRouteBuilder MapProxyServerEndpoints(this IEndpointRouteBuilder app)
    {
        InboundRemovalEndpoints.Map(app, ManagePolicy);
        app.MapGet(ProxyServerRoutes.Capabilities, (HttpContext context, ModuleResidencyCoordinator coordinator) =>
            ExecuteAsync(context, coordinator, ReadPolicy, static (service, _) => Task.FromResult<IResult>(Results.Ok(service.Capabilities()))))
            .RequireAuthorization(ReadPolicy).WithTags("Proxy Server");
        app.MapGet(ProxyServerRoutes.Status, (HttpContext context, ModuleResidencyCoordinator coordinator) =>
            ExecuteAsync(context, coordinator, ReadPolicy, static async (service, ct) => Results.Ok(await service.StatusAsync(ct))))
            .RequireAuthorization(ReadPolicy).WithTags("Proxy Server");
        app.MapGet(ProxyServerRoutes.Configuration, (HttpContext context, ModuleResidencyCoordinator coordinator) =>
            ExecuteAsync(context, coordinator, ReadPolicy, static async (service, ct) => Results.Ok(await service.ReadAsync(ct))))
            .RequireAuthorization(ReadPolicy).WithTags("Proxy Server");
        app.MapGet(ProxyServerRoutes.Principals, (HttpContext context, ModuleResidencyCoordinator coordinator) =>
            ExecuteAsync(context, coordinator, ReadPolicy, static async (service, ct) => Results.Ok((await service.ReadAsync(ct)).Principals)))
            .RequireAuthorization(ReadPolicy).WithTags("Proxy Server");
        app.MapGet(ProxyServerRoutes.Credentials, (HttpContext context, ModuleResidencyCoordinator coordinator) =>
            ExecuteAsync(context, coordinator, ReadPolicy, static async (service, ct) => Results.Ok((await service.ReadAsync(ct)).Credentials)))
            .RequireAuthorization(ReadPolicy).WithTags("Proxy Server");
        app.MapGet(ProxyServerRoutes.Subscriptions, (HttpContext context, ModuleResidencyCoordinator coordinator) =>
            ExecuteAsync(context, coordinator, ReadPolicy, static async (service, ct) => Results.Ok(await service.SubscriptionsAsync(ct))))
            .RequireAuthorization(ReadPolicy).WithTags("Proxy Server");
        app.MapGet(ProxyServerRoutes.RuntimeReleases, (HttpContext context, ModuleResidencyCoordinator coordinator) =>
            ExecuteAsync(context, coordinator, ReadPolicy, static async (service, ct) => Results.Ok(await service.ReleasesAsync(ct))))
            .RequireAuthorization(ReadPolicy).WithTags("Proxy Server");
        app.MapGet(ProxyServerRoutes.OperationPattern, (Guid id, HttpContext context, ModuleResidencyCoordinator coordinator) =>
            ProxyRequestAccess.RunVerifiedAsync(context, coordinator, ReadPolicy, async (_, services, ct) =>
            {
                var operation = await services.GetRequiredService<ProxyOperationStore>().GetAsync(id, ct);
                return operation is null || !operation.Kind.StartsWith("proxy_server.", StringComparison.Ordinal)
                    ? Results.NotFound()
                    : Results.Ok(operation);
            }))
            .RequireAuthorization(ReadPolicy).WithTags("Proxy Server");

        app.MapPut(ProxyServerRoutes.Configuration, (SaveProxyServerConfiguration? request, HttpContext context,
                ProxyServerOperationQueue queue, ProxyOperationStore operations, CancellationToken ct) =>
                request is null ? Task.FromResult(BadRequest("proxy_server.request_invalid"))
                    : QueueAsync(context, queue, operations, "configuration.save", request,
                        (execution, token) => execution.SaveAsync(request, token), ct))
            .RequireAuthorization(ManagePolicy).WithTags("Proxy Server");

        app.MapPost(ProxyServerRoutes.Validate, (HttpContext context, ModuleResidencyCoordinator coordinator) =>
            ExecuteAsync(context, coordinator, ManagePolicy, static async (service, ct) =>
            {
                try { return Results.Ok(await service.ValidateAsync(ct)); }
                catch (ProxyServerException ex) { return Problem(ex.Message); }
            })).RequireAuthorization(ManagePolicy).WithTags("Proxy Server");

        app.MapPost(ProxyServerRoutes.Apply, (HttpContext context, ProxyServerOperationQueue queue,
                ProxyOperationStore operations, CancellationToken ct) =>
                QueueIdentifiedAsync(context, queue, operations, "configuration.apply", new { },
                    (execution, id, token) => execution.ApplyAsync(token, id), ct))
            .RequireAuthorization(ManagePolicy).WithTags("Proxy Server");
        app.MapPost(ProxyServerRoutes.Rollback, (HttpContext context, ProxyServerOperationQueue queue,
                ProxyOperationStore operations, CancellationToken ct) =>
                QueueIdentifiedAsync(context, queue, operations, "configuration.rollback", new { },
                    (execution, id, token) => execution.RollbackAsync(token, id), ct))
            .RequireAuthorization(ManagePolicy).WithTags("Proxy Server");
        app.MapPost(ProxyServerRoutes.Recovery, (HttpContext context, ProxyServerOperationQueue queue,
                ProxyOperationStore operations, CancellationToken ct) =>
                QueueIdentifiedAsync(context, queue, operations, "recovery", new { },
                    (execution, _, token) => execution.RecoverAsync(token), ct, recoverPublication: true))
            .RequireAuthorization(ManagePolicy).WithTags("Proxy Server");

        app.MapPost(ProxyServerRoutes.RuntimeInstall, (HttpContext context, ProxyServerOperationQueue queue,
                ProxyOperationStore operations, CancellationToken ct) =>
                QueueAsync(context, queue, operations, "runtime.install", new { },
                    (execution, token) => execution.InstallAsync(token), ct))
            .RequireAuthorization(ManagePolicy).WithTags("Proxy Server");
        app.MapPost(ProxyServerRoutes.RuntimeUpgrade, (ProxyServerUpgradeRequest? request, HttpContext context,
                ProxyServerOperationQueue queue, ProxyOperationStore operations, CancellationToken ct) =>
                request is null ? Task.FromResult(BadRequest("proxy_server.request_invalid"))
                    : QueueAsync(context, queue, operations, "runtime.upgrade", request,
                        (execution, token) => execution.UpgradeAsync(request.Version, token), ct))
            .RequireAuthorization(ManagePolicy).WithTags("Proxy Server");
        app.MapPost(ProxyServerRoutes.RuntimeUninstall, (ProxyServerUninstallRequest? request, HttpContext context,
                ProxyServerOperationQueue queue, ProxyOperationStore operations, CancellationToken ct) =>
            {
                var keepData = request?.KeepData ?? true;
                return QueueAsync(context, queue, operations, "runtime.uninstall", new { keepData },
                    (execution, token) => execution.UninstallAsync(keepData, token), ct);
            })
            .RequireAuthorization(ManagePolicy).WithTags("Proxy Server");
        app.MapPost(Route(ProxyServerRoutes.RuntimeActionPattern), (string? action, HttpContext context,
                ProxyServerOperationQueue queue, ProxyOperationStore operations, CancellationToken ct) =>
            {
                if (!Enum.TryParse<ProxyServerAction>(action, true, out var parsed) || !Enum.IsDefined(parsed))
                    return Task.FromResult(BadRequest("proxy_server.action_invalid"));
                return QueueAsync(context, queue, operations, "runtime.action." + parsed.ToString().ToLowerInvariant(),
                    new { action = parsed }, (execution, token) => execution.ActionAsync(parsed, token), ct);
            })
            .RequireAuthorization(ManagePolicy).WithTags("Proxy Server");

        app.MapPost(ProxyServerRoutes.Principals, (SaveProxyServerPrincipal? request, HttpContext context,
                ProxyServerOperationQueue queue, ProxyOperationStore operations, CancellationToken ct) =>
                request is null ? Task.FromResult(BadRequest("proxy_server.request_invalid"))
                    : QueueAsync(context, queue, operations, "principal.save", request,
                        (execution, token) => execution.SavePrincipalAsync(request, token), ct))
            .RequireAuthorization(ManagePolicy).WithTags("Proxy Server");
        app.MapPut(Route(ProxyServerRoutes.PrincipalPattern), (Guid id, SaveProxyServerPrincipal? request, HttpContext context,
                ProxyServerOperationQueue queue, ProxyOperationStore operations, CancellationToken ct) =>
                request is null ? Task.FromResult(BadRequest("proxy_server.request_invalid"))
                    : QueueAsync(context, queue, operations, "principal.save", request with { Id = id },
                        (execution, token) => execution.SavePrincipalAsync(request with { Id = id }, token), ct))
            .RequireAuthorization(ManagePolicy).WithTags("Proxy Server");
        app.MapDelete(Route(ProxyServerRoutes.PrincipalPattern), (Guid id,
                [Microsoft.AspNetCore.Mvc.FromBody] DeleteProxyServerRecord? request, HttpContext context,
                ProxyServerOperationQueue queue, ProxyOperationStore operations, CancellationToken ct) =>
                id == Guid.Empty || request is null || !request.Valid() ? Task.FromResult(BadRequest("proxy_server.request_invalid"))
                    : QueueAsync(context, queue, operations, "principal.delete", new { id, request },
                        (execution, token) => execution.DeletePrincipalAsync(id, request, token), ct))
            .RequireAuthorization(ManagePolicy).WithTags("Proxy Server");

        app.MapPost(ProxyServerRoutes.Credentials, (ProxyServerCredentialRequest? request, HttpContext context,
                ProxyServerOperationQueue queue, ProxyOperationStore operations, CancellationToken ct) =>
                request is null ? Task.FromResult(BadRequest("proxy_server.request_invalid"))
                    : QueueAsync(context, queue, operations, "credential.save", request,
                        (execution, token) => execution.SaveCredentialAsync(request, token), ct))
            .RequireAuthorization(ManagePolicy).WithTags("Proxy Server");
        app.MapPut(Route(ProxyServerRoutes.CredentialPattern), (Guid id, ProxyServerCredentialRequest? request,
                HttpContext context, ProxyServerOperationQueue queue, ProxyOperationStore operations,
                CancellationToken ct) =>
                request is null ? Task.FromResult(BadRequest("proxy_server.request_invalid"))
                    : QueueAsync(context, queue, operations, "credential.save", request with { Id = id },
                        (execution, token) => execution.SaveCredentialAsync(request with { Id = id }, token), ct))
            .RequireAuthorization(ManagePolicy).WithTags("Proxy Server");
        app.MapDelete(Route(ProxyServerRoutes.CredentialPattern), (Guid id,
                [Microsoft.AspNetCore.Mvc.FromBody] DeleteProxyServerRecord? request, HttpContext context,
                ProxyServerOperationQueue queue, ProxyOperationStore operations, CancellationToken ct) =>
                request is null || !request.Valid() ? Task.FromResult(BadRequest("proxy_server.request_invalid"))
                    : QueueAsync(context, queue, operations, "credential.delete", new { id, request },
                        (execution, token) => execution.DeleteCredentialAsync(id, request, token), ct))
            .RequireAuthorization(ManagePolicy).WithTags("Proxy Server");
        app.MapPost(Route(ProxyServerRoutes.CredentialRotatePattern), (Guid id, ProxyServerCredentialRotation? request,
                HttpContext context, ProxyServerOperationQueue queue, ProxyOperationStore operations,
                CancellationToken ct) =>
                QueueAsync(context, queue, operations, "credential.rotate", new { id, request },
                    (execution, token) => execution.RotateCredentialAsync(id, request, token), ct))
            .RequireAuthorization(ManagePolicy).WithTags("Proxy Server");

        app.MapGet(Route(ProxyServerRoutes.CredentialExportFormatsPattern), (Guid id, HttpContext context, ModuleResidencyCoordinator coordinator) =>
            ExecuteAsync(context, coordinator, ExportPolicy, async (service, ct) =>
            {
                try { return Results.Ok(await service.ExportFormatsAsync(id, ct)); }
                catch (ProxyServerException ex) { return Problem(ex.Message); }
            }))
            .RequireAuthorization(ExportPolicy).WithTags("Proxy Server");
        app.MapPost(Route(ProxyServerRoutes.CredentialExportPattern), (Guid id, ProxyServerExportRequest? request,
                HttpContext context, ModuleResidencyCoordinator coordinator) =>
            {
                return ProxyRequestAccess.RunVerifiedAsync(context, coordinator, ExportPolicy, async (access, services, ct) =>
                {
                    if (request is null || request.CredentialId != id) return Problem("proxy_server.request_invalid");
                    var service = services.GetRequiredService<ProxyServerService>();
                    var audit = services.GetRequiredService<ProxyAuditStore>();
                    var actor = access.Login.UserId.ToString("D");
                    try
                    {
                        var export = await service.ExportAsync(request, ct);
                        await audit.RecordAsync(actor, "proxy_server.credential.export", "succeeded", null, CancellationToken.None);
                        return Results.Ok(export);
                    }
                    catch (Exception error) when (error is ProxyServerException || ProxyServerStore.RequiresRecovery(error))
                    {
                        var code = error is ProxyServerException ? error.Message : "proxy_server.recovery_required";
                        await audit.RecordAsync(actor, "proxy_server.credential.export", "failed", code, CancellationToken.None);
                        return code == ProxyProblemCodes.PermissionDenied ? Results.Forbid() : Problem(code);
                    }
                });
            })
            .RequireAuthorization(ExportPolicy).WithTags("Proxy Server");

        app.MapPost(ProxyServerRoutes.Subscriptions, (IssueProxyServerSubscription? request, HttpContext context,
                ModuleResidencyCoordinator coordinator) =>
            {
                return ProxyRequestAccess.RunVerifiedAsync(context, coordinator, ExportPolicy, async (access, services, ct) =>
                {
                    if (request is null) return Problem("proxy_server.request_invalid");
                    var service = services.GetRequiredService<ProxyServerService>();
                    var audit = services.GetRequiredService<ProxyAuditStore>();
                    var actor = access.Login.UserId.ToString("D");
                    try
                    {
                        var issued = await service.IssueSubscriptionAsync(request, actor, context.Request.Headers["Idempotency-Key"].ToString(), access.CurrentAsync, ct);
                        await audit.RecordAsync(actor, "proxy_server.subscription.issue", "succeeded", null, CancellationToken.None);
                        return Results.Created(ProxyServerRoutes.Subscriptions + "/" + issued.Subscription.Id, issued);
                    }
                    catch (ProxyOperationValidationException denied) when (denied.ProblemCode == ProxyProblemCodes.PermissionDenied)
                    {
                        await audit.RecordAsync(actor, "proxy_server.subscription.issue", "failed", denied.ProblemCode, CancellationToken.None);
                        return Results.Forbid();
                    }
                    catch (Exception error) when (error is ProxyServerException || ProxyServerStore.RequiresRecovery(error))
                    {
                        var code = error is ProxyServerException ? error.Message : "proxy_server.recovery_required";
                        await audit.RecordAsync(actor, "proxy_server.subscription.issue", "failed", code, CancellationToken.None);
                        return code == ProxyProblemCodes.PermissionDenied ? Results.Forbid() : Problem(code);
                    }
                });
            })
            .RequireAuthorization(ExportPolicy).WithTags("Proxy Server");
        app.MapPost(Route(ProxyServerRoutes.SubscriptionRemovalPattern), (Guid id,
                DeleteProxyServerRecord? request, HttpContext context, ProxyServerOperationQueue queue,
                ProxyOperationStore operations, CancellationToken ct) =>
                id == Guid.Empty || request is null || !request.Valid() || context.Request.QueryString.HasValue
                    ? Task.FromResult(BadRequest("proxy_server.request_invalid"))
                    : QueueAsync(context, queue, operations, "subscription.delete", new { id, request },
                        (execution, token) => execution.DeleteSubscriptionAsync(id, request, token), ct))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024))
            .RequireAuthorization(ManagePolicy).WithTags("Proxy Server");
        app.MapDelete(Route(ProxyServerRoutes.SubscriptionPattern), (Guid id, HttpContext context, ProxyServerOperationQueue queue,
                ProxyOperationStore operations, CancellationToken ct) =>
                QueueAsync(context, queue, operations, "subscription.revoke", new { id },
                    (execution, token) => execution.RevokeSubscriptionAsync(id, token), ct))
            .RequireAuthorization(ManagePolicy).WithTags("Proxy Server");

        // Anonymous download. The token is the only credential; the format is an explicit route value
        // so no User-Agent sniffing or content negotiation can change what a client receives.
        app.MapGet(ProxyServerRoutes.PublicSubscriptionPattern, async (string token, string format,
                HttpContext context, ProxyServerService service, CancellationToken ct) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers["Referrer-Policy"] = "no-referrer";
                try
                {
                    var export = await service.SubscriptionContentAsync(token, format, ct);
                    return Results.Text(export.Content, ContentType(format));
                }
                catch (Exception error) when (error is ProxyServerException or IOException or InvalidDataException
                    or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException
                    or System.Text.Json.JsonException or FormatException or RelaxKonOS.ManagedRuntimes.RuntimePolicyException)
                {
                    // One uniform answer: a token cannot be distinguished from a wrong format or an expired grant.
                    return Results.NotFound();
                }
            })
            .AllowAnonymous()
            .RequireRateLimiting(SubscriptionRateLimitPolicy)
            .WithTags("Proxy Server");
        return app;
    }

    private static Task ExecuteAsync(HttpContext context, ModuleResidencyCoordinator coordinator, string policy,
        Func<ProxyServerService, CancellationToken, Task<IResult>> execute) =>
        ProxyRequestAccess.RunVerifiedAsync(context, coordinator, policy, async (_, services, ct) =>
        {
            try { return await execute(services.GetRequiredService<ProxyServerService>(), ct); }
            catch (Exception error) when (ProxyServerStore.RequiresRecovery(error))
            {
                return Problem("proxy_server.recovery_required");
            }
        });

    private static Task<IResult> QueueAsync(HttpContext context, ProxyServerOperationQueue queue, ProxyOperationStore operations,
        string kind, object request, Func<ProxyServerService, CancellationToken, Task<string?>> action, CancellationToken ct) =>
        QueueIdentifiedAsync(context, queue, operations, kind, request, (execution, _, token) => action(execution, token), ct);

    private static async Task<IResult> QueueIdentifiedAsync(HttpContext context, ProxyServerOperationQueue queue, ProxyOperationStore operations,
        string kind, object request, Func<ProxyServerService, Guid, CancellationToken, Task<string?>> action, CancellationToken ct,
        bool recoverPublication = false)
    {
        context.Response.Headers.CacheControl = "no-store";
        var principal = context.User;
        if (BusinessRemovalScope.From(principal) is not { } login) return Results.Unauthorized();
        var access = new WorkspaceRequestAccess(context, principal, login, ManagePolicy);
        if (!await access.CurrentAsync()) return Results.Forbid();
        var actor = login.UserId.ToString("D");
        var scopes = context.RequestServices.GetRequiredService<IServiceScopeFactory>();
        try
        {
            Task<string?> Run(Guid id, CancellationToken token) =>
                ProxyOperationScope.RunAsync(scopes, actor, "proxy_server." + kind, async (services, executionToken) =>
                {
                    try { return await action(services.GetRequiredService<ProxyServerService>(), id, executionToken); }
                    catch (ProxyServerException ex) { return ex.Message; }
                }, token);
            var item = await queue.EnqueueIdentifiedAsync(actor, context.Request.Headers["Idempotency-Key"].ToString(), kind, request, operations,
                Run, recoverPublication ? (id, token) => ProxyOperationScope.RunAsync(scopes, actor, "proxy_server.recovery",
                    (services, executionToken) => services.GetRequiredService<ProxyServerService>().RecoverQueuedPublicationAsync(id, executionToken), token) : null, access.CurrentAsync, ct);
            return new ResidentOperationResult(RelaxKonOS.Server.Startup.ServerModules.ProxyId, Results.Accepted(ProxyServerRoutes.Root + "/operations/" + item.OperationId, new ProxyOperationAcceptedDto(item.OperationId)), access.CurrentAsync);
        }
        catch (ProxyServerException ex) { return await access.CurrentAsync() ? Problem(ex.Message) : Results.Forbid(); }
        catch (ProxyOperationValidationException ex)
        {
            return ex.ProblemCode == ProxyProblemCodes.PermissionDenied || !await access.CurrentAsync()
                ? Results.Forbid() : Problem(ex.ProblemCode);
        }
        catch (Exception error) when (ProxyServerStore.RequiresRecovery(error))
        {
            return await access.CurrentAsync() ? Problem("proxy_server.recovery_required") : Results.Forbid();
        }
    }

    private static string ContentType(string format) => format switch
    {
        ProxyServerExportFormats.SingBox => "application/json; charset=utf-8",
        ProxyServerExportFormats.Mihomo => "text/yaml; charset=utf-8",
        _ => "text/plain; charset=utf-8"
    };

    private static string Route(string pattern) => pattern;

    private static IResult BadRequest(string code) => Problem(code);

    private static IResult Problem(string code) => Results.Problem(statusCode: StatusFor(code), title: code, detail: code,
        type: "https://relaxkonos.app/problems/" + code,
        extensions: new Dictionary<string, object?> { ["problemCode"] = code });

    private static int StatusFor(string code) => code switch
    {
        "proxy_server.revision_conflict" or "proxy_server.idempotency_conflict" or "proxy_server.recovery_required"
            or "proxy_server.configuration_drift" or "proxy_server.subscription_expiry_invalid" => StatusCodes.Status409Conflict,
        "proxy_server.platform_unsupported" or "proxy_server.feature_unsupported" => StatusCodes.Status501NotImplemented,
        "proxy_server.helper_unavailable" or "proxy_server.runtime_unavailable" or "proxy_server.statistics_unavailable"
            or "proxy_server.publication_unconfirmed" => StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status400BadRequest
    };
}

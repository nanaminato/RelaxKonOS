using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using RelaxKonOS.Protocol.ProcessGuardian;
using RelaxKonOS.Server.ProcessGuardian;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.UserExecution;

namespace RelaxKonOS.Server.Endpoints;

public static class ProcessGuardianEndpoints
{
    internal const string ReadPolicy = "GuardianRead";
    internal const string ManagePolicy = "GuardianManage";
    private const string DefinitionDomain = "guardian.workload";

    public static IEndpointRouteBuilder MapProcessGuardianEndpoints(this IEndpointRouteBuilder app)
    {
        var prefix = $"/{RelaxKonOS.Protocol.Common.RelaxKonOsEndpoints.ApiVersionPrefix}/guardian";
        var read = app.MapGroup(prefix).RequireAuthorization(ReadPolicy).WithTags("Process Guardian")
            .AddEndpointFilter(ObservationRequestAccess.GuardianFilterAsync);
        var manage = app.MapGroup(prefix).RequireAuthorization(ManagePolicy).WithTags("Process Guardian")
            .AddEndpointFilter(ObservationRequestAccess.GuardianFilterAsync);
        app.MapPost(ProcessGuardianApiRoutes.Backup, (string id, HttpContext http,
            IUserExecutionContextResolver contexts, IRunAsAuthorizationService runAs, IProcessGuardianService service,
            CancellationToken ct) => TransferDefinitionAsync(http, contexts, runAs, service, id, null, ct))
            .RequireAuthorization(ManagePolicy).WithTags("Process Guardian")
            .AddEndpointFilter(ObservationRequestAccess.GuardianFilterAsync);
        app.MapPost(ProcessGuardianApiRoutes.Restore, (GuardianBackup backup, HttpContext http,
            IUserExecutionContextResolver contexts, IRunAsAuthorizationService runAs, IProcessGuardianService service,
            CancellationToken ct) => TransferDefinitionAsync(http, contexts, runAs, service, null, backup, ct))
            .WithMetadata(new RequestSizeLimitAttribute(384 * 1024)).RequireAuthorization(ManagePolicy).WithTags("Process Guardian")
            .AddEndpointFilter(ObservationRequestAccess.GuardianFilterAsync);
        read.MapGet("/status", (RelaxKonOS.Server.ProcessGuardian.IProcessGuardianService service, CancellationToken ct) => service.GetStatusAsync(ct));
        read.MapGet("/workloads", (RelaxKonOS.Server.ProcessGuardian.IProcessGuardianService service, CancellationToken ct) => ReadAsync(() => service.ListWorkloadsAsync(ct)));
        read.MapGet("/workloads/{id}", (string id, RelaxKonOS.Server.ProcessGuardian.IProcessGuardianService service, CancellationToken ct) => service.GetDefinitionAsync(id, ct));
        manage.MapPost("/workloads", (
            UpsertGuardianWorkloadRequest request,
            HttpContext http,
            IUserExecutionContextResolver executionContexts,
            RelaxKonOS.Server.ProcessGuardian.IRunAsAuthorizationService runAs,
            RelaxKonOS.Server.ProcessGuardian.IProcessGuardianService service,
            CancellationToken ct) =>
        {
            string requester;
            try { requester = executionContexts.Resolve(http.User).Identity.CanonicalAccount; }
            catch (UserExecutionException exception)
            { return Task.FromResult(new GuardianAgentResponse(false, "guardian." + exception.ProblemCode.ToString().ToLowerInvariant())); }
            var authorization = runAs.Authorize(requester, request.Definition.RunAs, request.RunAsApproval);
            if (!authorization.Success)
                return Task.FromResult(new GuardianAgentResponse(false, authorization.ProblemCode));
            return DispatchAsync(http, () => service.UpsertAsync(request.Definition with
            {
                RunAs = authorization.RunAs,
                RunAsIdentity = authorization.StableIdentity,
            }, ct));
        });
        manage.MapDelete("/workloads/{id}", (string id, RelaxKonOS.Server.ProcessGuardian.IProcessGuardianService service, CancellationToken ct) => service.DeleteAsync(id, ct));
        manage.MapPost("/workloads/{id}/{action}", (string id, string action, RelaxKonOS.Server.ProcessGuardian.IProcessGuardianService service, CancellationToken ct) => service.ApplyActionAsync(id, action, ct));
        read.MapGet("/workloads/{id}/logs", (string id, RelaxKonOS.Server.ProcessGuardian.IProcessGuardianService service, CancellationToken ct) => ReadAsync(() => service.ListLogsAsync(id, ct)));
        read.MapGet("/audit", (RelaxKonOS.Server.ProcessGuardian.IProcessGuardianService service, CancellationToken ct) => ReadAsync(() => service.ListAuditAsync(ct)));
        read.MapGet("/scripts", (HttpContext http, IUserExecutionContextResolver contexts,
            RelaxKonOS.Server.ProcessGuardian.IProcessGuardianService service, CancellationToken ct) =>
        {
            var identity = ResolveScriptIdentity(http, contexts);
            return identity is null ? Task.FromResult(new GuardianAgentResponse(false, "guardian.script_identity_unavailable"))
                : DispatchAsync(http, () => service.ListScriptsAsync(identity.Value.Stable, ct));
        });
        read.MapGet("/scripts/{id}", (string id, HttpContext http, IUserExecutionContextResolver contexts,
            RelaxKonOS.Server.ProcessGuardian.IProcessGuardianService service, CancellationToken ct) =>
        {
            var identity = ResolveScriptIdentity(http, contexts);
            return identity is null ? Task.FromResult(new GuardianAgentResponse(false, "guardian.script_identity_unavailable"))
                : DispatchAsync(http, () => service.GetScriptAsync(identity.Value.Stable, id, ct));
        });
        manage.MapPost("/scripts", (SubmitScriptTaskRequest request, HttpContext http, IUserExecutionContextResolver contexts,
            RelaxKonOS.Server.ProcessGuardian.IRunAsAuthorizationService runAs,
            RelaxKonOS.Server.ProcessGuardian.IProcessGuardianService service, CancellationToken ct) =>
        {
            var identity = ResolveScriptIdentity(http, contexts);
            if (identity is null) return Task.FromResult(new GuardianAgentResponse(false, "guardian.script_identity_unavailable"));
            if (!Guid.TryParse(http.Request.Headers["Idempotency-Key"], out var id) || id == Guid.Empty)
                return Task.FromResult(new GuardianAgentResponse(false, "guardian.script_idempotency_required"));
            if (string.IsNullOrWhiteSpace(request.ExecutablePath) || string.IsNullOrWhiteSpace(request.WorkingDirectory) ||
                request.Arguments is null || request.Environment is null || request.Arguments.Count > 64 ||
                request.Environment.Count > 32 || request.TimeoutSeconds is < 1 or > 3600)
                return Task.FromResult(new GuardianAgentResponse(false, "guardian.script_invalid"));
            var approval = runAs.Authorize(identity.Value.Account, request.RunAs, request.RunAsApproval);
            if (!approval.Success) return Task.FromResult(new GuardianAgentResponse(false, approval.ProblemCode));
            return DispatchAsync(http, () => service.SubmitScriptAsync(new ScriptTaskDefinitionDto(id.ToString("D"), identity.Value.Stable,
                request.ExecutablePath, request.Arguments, request.WorkingDirectory, request.Environment,
                request.TimeoutSeconds, approval.RunAs!, approval.StableIdentity!), ct));
        });
        manage.MapPost("/scripts/{id}/cancel", (string id, HttpContext http, IUserExecutionContextResolver contexts,
            RelaxKonOS.Server.ProcessGuardian.IProcessGuardianService service, CancellationToken ct) =>
        {
            var identity = ResolveScriptIdentity(http, contexts);
            return identity is null ? Task.FromResult(new GuardianAgentResponse(false, "guardian.script_identity_unavailable"))
                : DispatchAsync(http, () => service.CancelScriptAsync(identity.Value.Stable, id, ct));
        });
        read.MapGet("/services", (RelaxKonOS.Server.ProcessGuardian.INativeServiceAdapter services, CancellationToken ct) => services.ListAsync(ct))
            .AddEndpointFilter(new ServerModeEndpointFilter(ServerHostFeature.NativeServices));
        manage.MapPost("/services/{id}/{action}", async (string id, string action, NativeServiceActionRequest request, HttpContext http,
            IHostElevationSessionStore elevations, RelaxKonOS.Server.ProcessGuardian.INativeServiceAdapter services, CancellationToken ct) =>
        {
            if (RelaxKonOS.Server.ProcessGuardian.NativeServiceAdapter.IsIisStop(id, action)
                && !InstallationEndpoints.CanInstall(http.User, RelaxKonOS.Protocol.Installations.InstallationServiceId.Nginx))
                return Results.Forbid();
            if (!await ObservationRequestAccess.For(http).CurrentAsync()) return Results.Forbid();
            if (!elevations.IsGranted(http.User, HostElevationCapability.NativeServiceAction, id))
                return Results.Problem(statusCode: 403, title: "elevation-required", detail: "This service operation needs administrator authorization for the current session.",
                    type: "https://relaxkonos.app/problems/elevation-required");
            return Results.Ok(await services.ApplyActionAsync(id, action, request, ct));
        }).AddEndpointFilter(new ServerModeEndpointFilter(ServerHostFeature.NativeServices));
        manage.MapPost("/agent/installation/plan", (RelaxKonOS.Server.ProcessGuardian.IGuardianAgentInstaller installer, CancellationToken ct) => installer.CreatePlanAsync(ct))
            .AddEndpointFilter(new ServerModeEndpointFilter(ServerHostFeature.AgentInstallation));
        return app;
    }

    // Identity resolution and run-as approval can outlive the original controller lease.
    private static async Task<GuardianAgentResponse> DispatchAsync(HttpContext http, Func<Task<GuardianAgentResponse>> dispatch)
    {
        if (!await ObservationRequestAccess.For(http).CurrentAsync()) return new(false, "guardian.permission_denied");
        return await dispatch();
    }

    private static async Task<IResult> ReadAsync<T>(Func<Task<IReadOnlyList<T>>> read)
    {
        try { return Results.Ok(await read()); }
        catch (RelaxKonOS.Server.ProcessGuardian.GuardianReadException exception)
        {
            return Results.Problem(statusCode: exception.ProblemCode == "guardian.workload_not_found" ? 404 : 503,
                title: "Guardian read failed", extensions: new Dictionary<string, object?> { ["problemCode"] = exception.ProblemCode });
        }
    }

    private static async Task<IResult> TransferDefinitionAsync(HttpContext http, IUserExecutionContextResolver contexts,
        IRunAsAuthorizationService runAs, IProcessGuardianService agent, string? id, GuardianBackup? backup, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var access = ObservationRequestAccess.For(http);
        var userId = access.SubjectId;
        if (ResolveScriptIdentity(http, contexts) is not { } owner)
            return Results.Forbid();
        var account = runAs.Authorize(owner.Account, owner.Account, null);
        if (!account.Success || string.IsNullOrWhiteSpace(owner.Stable) || account.StableIdentity != owner.Stable)
            return Results.Forbid();
        using var scope = BusinessRecovery.Open(http.RequestServices.GetRequiredService<IConfiguration>(),
            http.RequestServices.GetRequiredService<IUserRepository>().FindById(userId));
        if (scope == null) return Results.Problem(statusCode: 409, title: "KeyUnavailable");
        ProcessDefinitionDto definition;
        if (id != null)
        {
            if (!Guid.TryParse(id, out var key) || key == Guid.Empty) return Results.BadRequest();
            if (!await access.CurrentAsync()) return Results.Forbid();
            var read = await agent.GetDefinitionAsync(id, ct);
            if (!read.Success && read.ProblemCode == "guardian.workload_not_found") return Results.NotFound();
            if (!read.Success || read.Definition?.Id != id)
                return Results.Problem(statusCode: 503, title: "guardian.definitions_unavailable");
            definition = read.Definition;
        }
        else
        {
            if (backup?.Data is not { Length: > 0 and <= GuardianBackup.MaximumBytes }) return Results.BadRequest();
            try
            {
                var result = scope.RestoreDefinition<ProcessDefinitionDto>(backup.Data, DefinitionDomain);
                if (result.Outcome != StateRestoreOutcome.Restored || result.Value == null)
                    return Results.Problem(statusCode: 409, title: result.Outcome.ToString());
                definition = result.Value;
            }
            catch (JsonException) { return Results.BadRequest(); }
        }
        // A backup never conveys authority to run as a different account, even
        // when the operator could submit a new definition with elevated approval.
        if (definition.RunAsIdentity != owner.Stable || definition.RunAs != account.RunAs ||
            ResolveScriptIdentity(http, contexts) != owner) return Results.Forbid();
        definition = definition with { EnabledOnBoot = false };
        var data = id == null ? null : EncryptedBusinessStateVault.Encode(EncryptedBusinessStateVault.Export(
            DefinitionDomain, scope.HostId, scope.SubjectId, 0, scope.Key, definition));
        if (!scope.StillBound(http.RequestServices.GetRequiredService<IConfiguration>(),
            http.RequestServices.GetRequiredService<IUserRepository>().FindById(userId)))
            return Results.Problem(statusCode: 409, title: "KeyUnavailable");
        if (!await access.CurrentAsync()) return Results.Forbid();
        ct.ThrowIfCancellationRequested();
        if (data != null)
            return data.Length > GuardianBackup.MaximumBytes ? Results.StatusCode(413) : Results.Ok(new GuardianBackup(data));
        var saved = await agent.RestoreAsync(definition, ct);
        if (!MatchesRestore(saved, definition))
            return Results.Problem(statusCode: 409, title: "guardian.restore_refused");
        return Results.Ok(new GuardianRestoreReceipt(definition.Id));
    }

    internal static bool MatchesRestore(GuardianAgentResponse saved, ProcessDefinitionDto expected) =>
        saved.Success && string.IsNullOrEmpty(saved.ProblemCode) && !expected.EnabledOnBoot &&
        saved.Definition is { Arguments: not null } actual && expected.Arguments != null &&
        actual.Arguments.SequenceEqual(expected.Arguments, StringComparer.Ordinal) &&
        (actual with { Arguments = expected.Arguments }) == expected;

    private static (string Account, string Stable)? ResolveScriptIdentity(HttpContext http, IUserExecutionContextResolver contexts)
    {
        try
        {
            var identity = contexts.Resolve(http.User).Identity;
            return (identity.CanonicalAccount, identity.StableIdentity);
        }
        catch (UserExecutionException) { return null; }
    }
}

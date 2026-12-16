using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.FileServices;

internal sealed partial class ShareReadSession
{
    internal async Task<IResult> CreationContextAsync(HttpContext context, ShareCreationLocation location, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var scope = await CaptureAsync(context.User, ct);
        if (scope == null || !await CreationAuthorizedAsync(context, scope, ct)) return Results.Forbid();
        if (!SmbValidators.ValidCreationLocation(location)) return Results.BadRequest();
        return await CheckCreationAsync(context, scope, location, null, null, ct);
    }

    internal async Task<IResult> CheckCreationAsync(HttpContext context, ObservationScope scope, ShareCreationLocation location,
        string? expectedRevision, ShareCreationTarget? expectedTarget, CancellationToken ct)
    {
        var capabilities = await manager.GetCapabilitiesAsync(ct);
        if (!await CreationAuthorizedAsync(context, scope, ct)) return Results.Forbid();
        if (capabilities is not { Supported: true, NativeSharesSupported: true, ShareCreationSupported: true,
            WindowsShareSecuritySupported: true }) return Results.Forbid();
        var inventory = await manager.ObserveSharesAsync(ct);
        if (!await CreationAuthorizedAsync(context, scope, ct)) return Results.Forbid();
        if (inventory.Summary.Outcome != ObservationOutcome.Complete) return Results.StatusCode(503);
        var revision = ShareReferences.CreationRevision(inventory, location.Name);
        if (revision == null || expectedRevision != null && expectedRevision != revision) return Results.Conflict();

        var directory = await directories.ReadAsync(context.User, scope, location.Path, ct);
        if (!await CreationAuthorizedAsync(context, scope, ct)) return Results.Forbid();
        if (directory is not { Windows: not null, Unix: null }) return Results.Forbid();
        var target = new ShareCreationTarget(location, directory);
        if (expectedTarget != null && expectedTarget != target) return Results.Conflict();
        var fresh = await manager.ObserveSharesAsync(ct);
        if (!await CreationAuthorizedAsync(context, scope, ct)) return Results.Forbid();
        if (ShareReferences.CreationRevision(fresh, location.Name) != revision) return Results.Conflict();
        var verified = await directories.ReadAsync(context.User, scope, location.Path, ct);
        if (!await CreationAuthorizedAsync(context, scope, ct)) return Results.Forbid();
        if (verified != directory) return Results.Conflict();
        if (expectedTarget != null) return Results.NoContent();
        return Results.Ok(references.BindCreation(scope, revision, target));
    }

    private async Task<bool> CreationAuthorizedAsync(HttpContext context, ObservationScope scope, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return scope == await CaptureAsync(context.User, ct) &&
            (await authorization.AuthorizeAsync(context.User, context, "FileServicesRead")).Succeeded &&
            (await authorization.AuthorizeAsync(context.User, context, "FileServicesManage")).Succeeded;
    }
}

using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.Endpoints;

internal static class DockerChangeEndpoints
{
    internal static void MapDockerChanges(this IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize)
    {
        routes.MapDockerResolutions(authorize);
        MapChanges<DockerContainerChange, ContainerSnapshot>(routes, authorize, DockerApiRoutes.ContainerReview,
            DockerApiRoutes.ContainerApply, DockerApiRoutes.ContainerOperation);
        MapChanges<DockerImageBuild, ImageBuildSnapshot>(routes, authorize, DockerApiRoutes.ImageBuildReview,
            DockerApiRoutes.ImageBuildApply, DockerApiRoutes.ImageBuildOperation);
        MapChanges<DockerImageImport, ImageImportSnapshot>(routes, authorize, DockerApiRoutes.ImageImportReview,
            DockerApiRoutes.ImageImportApply, DockerApiRoutes.ImageImportOperation);
        MapChanges<DockerImageOperationRequest, ImagePullSnapshot>(routes, authorize, DockerApiRoutes.ImagePullReview,
            DockerApiRoutes.ImagePullApply, DockerApiRoutes.ImagePullOperation);
        MapChanges<DockerImageRemoval, ImageSnapshot>(routes, authorize, DockerApiRoutes.ImageReview,
            DockerApiRoutes.ImageApply, DockerApiRoutes.ImageOperation);
        MapChanges<DockerVolumeChange, VolumeSnapshot>(routes, authorize, DockerApiRoutes.VolumeReview,
            DockerApiRoutes.VolumeApply, DockerApiRoutes.VolumeOperation);
        MapChanges<DockerContainerCreateRequest, ContainerCreationSnapshot>(routes, authorize, DockerApiRoutes.ContainerCreationReview,
            DockerApiRoutes.ContainerCreationApply, DockerApiRoutes.ContainerCreationOperation);
        MapChanges<DockerNetworkCreateRequest, NetworkCreationSnapshot>(routes, authorize, DockerApiRoutes.NetworkCreationReview,
            DockerApiRoutes.NetworkCreationApply, DockerApiRoutes.NetworkCreationOperation);
        MapChanges<DockerNetworkRemoval, NetworkSnapshot>(routes, authorize, DockerApiRoutes.NetworkReview,
            DockerApiRoutes.NetworkApply, DockerApiRoutes.NetworkOperation);
    }

    internal static void MapDockerEngineChanges(this IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize) =>
        MapChanges<DockerEngineChange, DockerEngineSnapshot>(routes, authorize, DockerApiRoutes.EngineReview,
            DockerApiRoutes.EngineApply, DockerApiRoutes.EngineOperation);

    // Outbound downloads also work on a host without a Docker CLI. This reader only
    // calls the host proxy service and never opens the local Engine connection.
    internal static void MapDockerProxyChanges(this IEndpointRouteBuilder routes) =>
        MapChanges<DockerProxyChange, DockerProxySnapshot>(routes, (scope, _) =>
            Task.FromResult<DockerReadGrant?>(scope.SessionId is Guid session && session != Guid.Empty
                ? new(scope, session, OperatingSystem.IsWindows() ? "npipe:////./pipe/docker_engine" :
                    "unix:///var/run/docker.sock", "host-outbound-proxy") : null),
            DockerProxyApiRoutes.Review, DockerProxyApiRoutes.Apply, DockerProxyApiRoutes.Operation);

    private static void MapChanges<TChange, TSnapshot>(IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize,
        string reviewRoute, string applyRoute, string operationRoute)
        where TChange : class
        where TSnapshot : class, IDockerChangeSnapshot<TChange, TSnapshot>
    {
        var control = routes.MapGroup("").RequireAuthorization(ObservationPolicy.Docker.ReadPolicy, DockerInventoryEndpoints.ManagePolicy);
        control.MapPost(reviewRoute, (HttpContext context, TChange change, CancellationToken ct) =>
            Handle(context, change, null, null, ct));
        control.MapPost(applyRoute, (HttpContext context, DockerChangeCommit<TChange> commit, CancellationToken ct) =>
            Handle(context, commit.Review?.Change, commit, null, ct));
        control.MapGet(operationRoute, (HttpContext context, Guid operationId, CancellationToken ct) =>
            Handle(context, null, null, operationId, ct));

        async Task<IResult> Handle(HttpContext context, TChange? change, DockerChangeCommit<TChange>? commit,
            Guid? lookup, CancellationToken ct)
        {
            static IResult Conflict() => DockerEndpoints.Problem("docker.resources.facts_changed", 409);
            var services = context.RequestServices;
            if (commit != null && commit.Review is not { Revision.Length: 64, ReviewId.Length: 64 })
                return DockerEndpoints.Problem("docker.review_required", 428);
            if (commit is { Confirmed: false }) return DockerEndpoints.Problem("docker.confirmation_required", 400);
            try
            {
                if (lookup == null && (change == null || !TSnapshot.Valid(change))) return DockerEndpoints.Problem("docker.validation_failed", 400);
            }
            catch (DockerProxyValidationException e) { return DockerEndpoints.Problem(e.ProblemCode, 400); }
            var scopes = services.GetRequiredService<ObservationScopeFactory>();
            var scope = await scopes.CreateAsync(context.User, ObservationPolicy.Docker, ct);
            if (scope == null) return Results.Forbid();
            var grant = await authorize(scope, ct);
            if (grant == null || grant.Scope != scope) return Results.Forbid();
            var policies = services.GetRequiredService<IAuthorizationService>();
            var journal = services.GetRequiredService<DockerChangeJournal<TChange, TSnapshot>>();
            var clock = services.GetRequiredService<TimeProvider>();
            long Now() => clock.GetUtcNow().ToUnixTimeSeconds();
            bool DriverAllowed() => change is not DockerVolumeChange volume ||
                VolumeSnapshot.Permitted(volume, services.GetRequiredService<IConfiguration>());
            async Task<bool> Current(CancellationToken token) =>
                DriverAllowed() &&
                (await policies.AuthorizeAsync(context.User, null, DockerInventoryEndpoints.ManagePolicy)).Succeeded &&
                await scopes.CreateAsync(context.User, ObservationPolicy.Docker, token) == scope &&
                await authorize(scope, token) == grant;

            try
            {
                if (lookup is { } id)
                {
                    var receipt = await journal.FindAsync(grant, id, ct);
                    if (receipt?.Phase == "acknowledged")
                        receipt = await VerifyAcknowledgedAsync(journal, grant, receipt, Current, clock, services, ct);
                    if (!await Current(ct)) return Results.Forbid();
                    return receipt == null ? Results.NotFound() : Results.Ok(receipt.Receipt);
                }
                if (commit != null)
                {
                    var previous = await journal.FindAsync(grant, commit.Review.OperationId, ct);
                    if (previous != null)
                    {
                        if (!await Current(ct)) return Results.Forbid();
                        return previous.Request == DockerChangeProof<TChange>.Hash(commit.Review) ? Results.Ok(previous.Receipt) : Conflict();
                    }
                    if (!DockerChangeProof<TChange>.Authorized(grant, commit.Review, Now())) return Conflict();
                }

                if (!DriverAllowed()) return DockerEndpoints.Problem("docker.validation_failed", 400);
                using var engine = LocalDockerInventoryReader.Open(grant.Endpoint, trackProcess: commit != null);
                if (change is DockerProxyChange) engine.Proxy = services.GetRequiredService<DockerProxyService>();
                if (change is DockerEngineChange) engine.Lifecycle = services.GetRequiredService<DockerEngineControlService>();
                if (change is DockerImageBuild build)
                {
                    try { engine.BuildContext = DockerBuildContext.Read(Convert.FromBase64String(build.ContentBase64)); }
                    catch (FormatException) { return DockerEndpoints.Problem("docker.validation_failed", 400); }
                    if (engine.BuildContext?.Digest != build.ContextDigest)
                        return DockerEndpoints.Problem("docker.validation_failed", 400);
                }
                if (change is DockerImageImport import)
                {
                    engine.ImportArchive = DockerImportArchive.Read(import.ImageId, import.ContentBase64,
                        LocalDockerInventoryReader.CheckCreationOwner);
                    if (engine.ImportArchive == null) return DockerEndpoints.Problem("docker.validation_failed", 400);
                }
                if (change is DockerImageOperationRequest pull)
                    engine.PullTarget = ImagePullSnapshot.Resolve(services, grant, pull);
                var before = await TSnapshot.InspectAsync(engine, grant, change!, ct);
                if (before == null) return Results.NotFound();
                if (!before.Matches(change!)) return Conflict();
                if (!await Current(ct)) return Results.Forbid();
                if (commit == null)
                {
                    var proof = DockerChangeProof<TChange>.Issue(grant, change!, before.Revision, Now());
                    if (before is DockerProxySnapshot)
                        return Results.Ok(new DockerProxyReview(proof.OperationId, proof.Revision, proof.ExpiresAt, proof.ReviewId));
                    if (engine.BuildContext is { } contextArchive && change is DockerImageBuild draft)
                        return Results.Ok(new DockerImageBuildReview(proof.OperationId, draft.ContextDigest, draft.Reference,
                            contextArchive.StageBases, contextArchive.FileCount, contextArchive.RunsCommands,
                            proof.Revision, proof.ExpiresAt, proof.ReviewId));
                    if (engine.ImportArchive is { } archive)
                        return Results.Ok(new DockerImageImportReview(proof.OperationId, archive.ImageId, archive.Digest,
                            archive.LayerCount, proof.Revision, proof.ExpiresAt, proof.ReviewId));
                    return before is ContainerCreationSnapshot slot
                        ? Results.Ok(new DockerContainerCreationReview(proof.OperationId, slot.ImageId, slot.NetworkId,
                            proof.Revision, proof.ExpiresAt, proof.ReviewId))
                        : Results.Ok(proof);
                }
                if (before.Revision != commit.Review.Revision || !DockerChangeProof<TChange>.Authorized(grant, commit.Review, Now()))
                    return Conflict();
                // Preference-only changes do not touch the daemon. A proxy
                // retirement does, even when the new preference is empty.
                var writesEngine = before is not DockerProxySnapshot { Applied: false } ||
                    change is DockerProxyChange { Settings.ApplyToEngine: true };
                using var admission = writesEngine ? LocalEngineWrites.TryChange() : null;
                if (writesEngine && admission == null) return DockerEndpoints.Problem("docker.engine_busy", 409);
                var record = DockerChangeRecord<TChange, TSnapshot>.Create(grant, commit.Review, before)
                    with { DispatchProcess = engine.DaemonProcess };
                using var lease = HostOperationLease.TryEnter("Docker" + DockerChangeJournal<TChange, TSnapshot>.Resource, record.OperationId);
                if (lease == null || !await journal.SaveAsync(record, ct))
                    return DockerEndpoints.Problem("docker.engine_busy", 409);

                // Once reserved, finish recording the result even when the HTTP client disconnects.
                bool Unchanged(TSnapshot? current) => before is ImagePullSnapshot
                    ? before.Revision == current?.Revision : before.Equals(current);
                var phase = "refused";
                using var budget = new CancellationTokenSource(before switch
                {
                    ImagePullSnapshot or ImageBuildSnapshot => TimeSpan.FromMinutes(15),
                    DockerProxySnapshot => TimeSpan.FromMinutes(7),
                    DockerEngineSnapshot => TimeSpan.FromMinutes(4),
                    _ => TimeSpan.FromSeconds(50)
                });
                var token = budget.Token;
                try
                {
                    if (!ct.IsCancellationRequested && await Current(token) &&
                        Unchanged(await TSnapshot.InspectAsync(engine, grant, change!, token)) &&
                        (change is not DockerImageOperationRequest image || engine.PullTarget == ImagePullSnapshot.Resolve(services, grant, image)) &&
                        await Current(token) &&
                        DockerChangeProof<TChange>.Authorized(grant, commit.Review, Now()) && !ct.IsCancellationRequested)
                    {
                        phase = "reconcile";
                        var response = await TSnapshot.DispatchAsync(engine, change!, token);
                        if (response.Status == TSnapshot.Accepted(change!))
                        {
                            record = record with { Phase = "acknowledged", CreatedId = response.CreatedId };
                            if (!await journal.SaveAsync(record, CancellationToken.None)) return Conflict();
                            if (record.CanVerify(await TSnapshot.InspectAsync(engine, grant, change!, token))) phase = "verified";
                        }
                        else if (response.Status == System.Net.HttpStatusCode.Conflict)
                            phase = before.DispatchPhase(change!, response.Status, await TSnapshot.InspectAsync(engine, grant, change!, token));
                    }
                }
                catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or TimeoutException or OperationCanceledException
                    or DockerReadException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
                if (record.Phase != "acknowledged" || phase == "verified")
                {
                    record = record with { Phase = phase, Finished = clock.GetUtcNow() };
                    if (!await journal.SaveAsync(record, CancellationToken.None)) return Conflict();
                }
                return await Current(ct) ? Results.Ok(record.Receipt) : Results.Forbid();
            }
            catch (DockerProxyValidationException e) { return DockerEndpoints.Problem(e.ProblemCode, 409); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (DockerReadException ex) when (ex.ProblemCode is DockerApplicationResourcePolicy.ManagedResource or "docker.resources.facts_changed")
            { return DockerEndpoints.Problem(ex.ProblemCode, 409); }
            catch (Exception ex) when (ex is SqliteException or CryptographicException or InvalidDataException or HttpRequestException or DockerReadException or System.Text.Json.JsonException or TimeoutException)
            { return DockerEndpoints.Problem("docker.operation_unavailable", 503); }
        }
    }

    // This path only reads the same local Engine. An acknowledgement lost before its durable checkpoint
    // cannot be inferred from the current state, even if another operator reached the target.
    private static async Task<DockerChangeRecord<TChange, TSnapshot>> VerifyAcknowledgedAsync<TChange, TSnapshot>(
        DockerChangeJournal<TChange, TSnapshot> journal, DockerReadGrant grant, DockerChangeRecord<TChange, TSnapshot> prior,
        Func<CancellationToken, Task<bool>> current, TimeProvider clock, IServiceProvider services, CancellationToken ct)
        where TChange : class
        where TSnapshot : class, IDockerChangeSnapshot<TChange, TSnapshot>
    {
        using var lease = HostOperationLease.TryEnter("Docker" + DockerChangeJournal<TChange, TSnapshot>.Resource, prior.OperationId);
        if (lease == null) return prior;
        var record = await journal.FindAsync(grant, prior.OperationId, ct) ?? throw new InvalidDataException();
        if (record.Phase != "acknowledged") return record;
        if (!await current(ct)) throw new UnauthorizedAccessException();
        try
        {
            using var engine = LocalDockerInventoryReader.Open(grant.Endpoint);
            if (record.Before is DockerProxySnapshot) engine.Proxy = services.GetRequiredService<DockerProxyService>();
            if (record.Before is DockerEngineSnapshot) engine.Lifecycle = services.GetRequiredService<DockerEngineControlService>();
            if (record.Before is ImagePullSnapshot pull) engine.PullTarget = pull.Target;
            if (!record.CanVerify(await TSnapshot.InspectAsync(engine, grant, record.Change, ct))) return record;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or TimeoutException or DockerReadException
            or System.Text.Json.JsonException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return record;
        }
        if (!await current(ct)) throw new UnauthorizedAccessException();
        var verified = record with { Phase = "verified", Finished = clock.GetUtcNow() };
        if (!await journal.SaveAsync(verified, ct)) throw new InvalidDataException();
        return verified;
    }
}

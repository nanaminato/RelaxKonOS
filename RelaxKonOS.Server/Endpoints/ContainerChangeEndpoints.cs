using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.Endpoints;

internal static class ContainerChangeEndpoints
{
    internal static void MapContainerChanges(this IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize)
    {
        var control = routes.MapGroup("").RequireAuthorization(ObservationPolicy.Docker.ReadPolicy, DockerInventoryEndpoints.ManagePolicy);
        control.MapPost(DockerApiRoutes.ContainerReview, (HttpContext context, DockerContainerChange change, CancellationToken ct) =>
            Handle(context, change, null, null, ct));
        control.MapPost(DockerApiRoutes.ContainerApply, (HttpContext context, DockerContainerCommit commit, CancellationToken ct) =>
            Handle(context, commit.Review?.Change, commit, null, ct));
        control.MapGet(DockerApiRoutes.ContainerOperation, (HttpContext context, Guid operationId, CancellationToken ct) =>
            Handle(context, null, null, operationId, ct));

        async Task<IResult> Handle(HttpContext context, DockerContainerChange? change, DockerContainerCommit? commit,
            Guid? lookup, CancellationToken ct)
        {
            static IResult Conflict() => DockerEndpoints.Problem("docker.resources.facts_changed", 409);
            var services = context.RequestServices;
            if (commit != null && commit.Review is not { Revision.Length: 64, ReviewId.Length: 64 })
                return DockerEndpoints.Problem("docker.review_required", 428);
            if (commit is { Confirmed: false }) return DockerEndpoints.Problem("docker.confirmation_required", 400);
            if (lookup == null && !ContainerSnapshot.Valid(change)) return DockerEndpoints.Problem("docker.validation_failed", 400);
            var scopes = services.GetRequiredService<ObservationScopeFactory>();
            var scope = await scopes.CreateAsync(context.User, ObservationPolicy.Docker, ct);
            if (scope == null) return Results.Forbid();
            var grant = await authorize(scope, ct);
            if (grant == null || grant.Scope != scope) return Results.Forbid();
            var policies = services.GetRequiredService<IAuthorizationService>();
            var journal = services.GetRequiredService<ContainerChangeJournal>();
            var clock = services.GetRequiredService<TimeProvider>();
            long Now() => clock.GetUtcNow().ToUnixTimeSeconds();
            async Task<bool> Current(CancellationToken token) =>
                (await policies.AuthorizeAsync(context.User, null, DockerInventoryEndpoints.ManagePolicy)).Succeeded &&
                await scopes.CreateAsync(context.User, ObservationPolicy.Docker, token) == scope &&
                await authorize(scope, token) == grant;

            try
            {
                if (lookup is { } id)
                {
                    var receipt = await journal.FindAsync(grant, id, ct);
                    if (receipt?.Phase == "acknowledged")
                        receipt = await VerifyAcknowledgedAsync(journal, grant, receipt, Current, clock, ct);
                    if (!await Current(ct)) return Results.Forbid();
                    return receipt == null ? Results.NotFound() : Results.Ok(receipt.Receipt);
                }
                if (commit != null)
                {
                    var previous = await journal.FindAsync(grant, commit.Review.OperationId, ct);
                    if (previous != null)
                    {
                        if (!await Current(ct)) return Results.Forbid();
                        return previous.Request == ContainerSnapshot.Hash(commit.Review) ? Results.Ok(previous.Receipt) : Conflict();
                    }
                    if (!ContainerSnapshot.Authorized(grant, commit.Review, Now())) return Conflict();
                }

                using var engine = LocalDockerInventoryReader.Open(grant.Endpoint);
                var before = await engine.InspectAsync(grant, change!.ContainerId, ct);
                if (before == null) return Results.NotFound();
                if (!before.Matches(change)) return Conflict();
                if (!await Current(ct)) return Results.Forbid();
                if (commit == null) return Results.Ok(before.Issue(grant, change, Now()));
                if (before.Revision != commit.Review.Revision || !ContainerSnapshot.Authorized(grant, commit.Review, Now()))
                    return Conflict();
                var record = ContainerChangeRecord.Create(grant, commit.Review, before);
                using var lease = HostOperationLease.TryEnter("DockerContainer", record.OperationId);
                if (lease == null || !await journal.SaveAsync(record, ct))
                    return DockerEndpoints.Problem("docker.engine_busy", 409);

                // Once reserved, finish recording the result even when the HTTP client disconnects.
                var phase = "refused";
                using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(50));
                var token = budget.Token;
                try
                {
                    if (!ct.IsCancellationRequested && await Current(token) &&
                        await engine.InspectAsync(grant, change.ContainerId, token) == before &&
                        ContainerSnapshot.Authorized(grant, commit.Review, Now()) && !ct.IsCancellationRequested)
                    {
                        phase = "reconcile";
                        var status = await engine.DispatchAsync(change, token);
                        if (status == System.Net.HttpStatusCode.NoContent)
                        {
                            record = record with { Phase = "acknowledged" };
                            if (!await journal.SaveAsync(record, CancellationToken.None)) return Conflict();
                        }
                        if (status is System.Net.HttpStatusCode.NoContent or System.Net.HttpStatusCode.Conflict)
                            phase = before.DispatchPhase(change, status, await engine.InspectAsync(grant, change.ContainerId, token));
                    }
                }
                catch (Exception e) when (e is HttpRequestException or IOException or TimeoutException or OperationCanceledException
                    or DockerReadException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
                if (record.Phase != "acknowledged" || phase == "verified")
                {
                    record = record with { Phase = phase, Finished = clock.GetUtcNow() };
                    if (!await journal.SaveAsync(record, CancellationToken.None)) return Conflict();
                }
                return await Current(ct) ? Results.Ok(record.Receipt) : Results.Forbid();
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (DockerReadException ex) when (ex.ProblemCode == DockerApplicationResourcePolicy.ManagedResource)
            { return DockerEndpoints.Problem(ex.ProblemCode, 409); }
            catch (Exception ex) when (ex is SqliteException or CryptographicException or InvalidDataException or HttpRequestException)
            { return DockerEndpoints.Problem("docker.operation_unavailable", 503); }
        }
    }

    // This path only reads the same local Engine. A 204 lost before its durable checkpoint
    // cannot be inferred from the current state, even if another operator reached the target.
    private static async Task<ContainerChangeRecord> VerifyAcknowledgedAsync(
        ContainerChangeJournal journal, DockerReadGrant grant, ContainerChangeRecord prior,
        Func<CancellationToken, Task<bool>> current, TimeProvider clock, CancellationToken ct)
    {
        using var lease = HostOperationLease.TryEnter("DockerContainer", prior.OperationId);
        if (lease == null) return prior;
        var record = await journal.FindAsync(grant, prior.OperationId, ct) ?? throw new InvalidDataException();
        if (record.Phase != "acknowledged") return record;
        if (!await current(ct)) throw new UnauthorizedAccessException();
        try
        {
            using var engine = LocalDockerInventoryReader.Open(grant.Endpoint);
            if (!record.CanVerify(await engine.InspectAsync(grant, record.Before.Id, ct))) return record;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException or DockerReadException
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

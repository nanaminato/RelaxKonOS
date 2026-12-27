using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Storage;
using Proof = RelaxKonOS.Server.Docker.DockerChangeProof<RelaxKonOS.Protocol.Docker.DockerResolution>;
using Commit = RelaxKonOS.Protocol.Docker.DockerChangeCommit<RelaxKonOS.Protocol.Docker.DockerResolution>;

namespace RelaxKonOS.Server.Endpoints;

// This closes an unconfirmed reservation after the owner reviews the observed effect.
// It cannot dispatch a Docker command or turn an unknown response into Engine confirmation.
internal static class DockerResolutionEndpoints
{
    private interface IResource
    {
        string Kind { get; }
        Task<List<DockerResolutionTarget>> ListAsync(IServiceProvider services, DockerReadGrant grant, CancellationToken ct);
        Task<IResult> HandleAsync(IServiceProvider services, DockerReadGrant grant, Guid id, Commit? commit,
            Func<Task<bool>> current, CancellationToken ct);
    }

    private static readonly IResource[] Resources =
    [
        new Resource<DockerContainerChange, ContainerSnapshot>(),
        new Resource<DockerContainerCreateRequest, ContainerCreationSnapshot>(),
        new Resource<DockerNetworkRemoval, NetworkSnapshot>(),
        new Resource<DockerNetworkCreateRequest, NetworkCreationSnapshot>(),
        new Resource<DockerImageRemoval, ImageSnapshot>(),
        new Resource<DockerImageOperationRequest, ImagePullSnapshot>(),
        new Resource<DockerImageBuild, ImageBuildSnapshot>(),
        new Resource<DockerImageImport, ImageImportSnapshot>(),
        new Resource<DockerVolumeChange, VolumeSnapshot>()
    ];

    private static IResult Conflict() => DockerEndpoints.Problem("docker.resources.facts_changed", 409);

    internal static void MapDockerResolutions(this IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize)
    {
        var control = routes.MapGroup("").RequireAuthorization(ObservationPolicy.Docker.ReadPolicy, DockerInventoryEndpoints.ManagePolicy);
        control.MapGet(DockerApiRoutes.PendingResolutions, (HttpContext context, CancellationToken ct) =>
            Handle(context, null, null, ct));
        control.MapPost(DockerApiRoutes.ResolutionReview, (HttpContext context, DockerResolutionTarget target, CancellationToken ct) =>
            Handle(context, target, null, ct));
        control.MapPost(DockerApiRoutes.ResolutionApply, (HttpContext context, Commit commit, CancellationToken ct) =>
            Handle(context, commit.Review?.Change?.Target, commit, ct))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192));

        async Task<IResult> Handle(HttpContext context, DockerResolutionTarget? target, Commit? commit, CancellationToken ct)
        {
            if (commit != null && (target == null || !commit.Confirmed || commit.Review.OperationId != target.OperationId))
                return DockerEndpoints.Problem("docker.confirmation_required", 400);
            var resource = Resources.SingleOrDefault(r => r.Kind == target?.Resource);
            if (target != null && (resource == null || target.OperationId == Guid.Empty))
                return DockerEndpoints.Problem("docker.validation_failed", 400);
            var services = context.RequestServices;
            var scopes = services.GetRequiredService<ObservationScopeFactory>();
            var policies = services.GetRequiredService<IAuthorizationService>();
            try
            {
                var scope = await scopes.CreateAsync(context.User, ObservationPolicy.Docker, ct);
                if (scope == null) return Results.Forbid();
                var grant = await authorize(scope, ct);
                if (grant == null || grant.Scope != scope) return Results.Forbid();
                async Task<bool> Current() =>
                    (await policies.AuthorizeAsync(context.User, null, DockerInventoryEndpoints.ManagePolicy)).Succeeded &&
                    await scopes.CreateAsync(context.User, ObservationPolicy.Docker, ct) == scope &&
                    await authorize(scope, ct) == grant;

                if (target != null)
                    return await resource!.HandleAsync(services, grant, target.OperationId, commit, Current, ct);
                var pending = new List<DockerResolutionTarget>();
                foreach (var item in Resources) pending.AddRange(await item.ListAsync(services, grant, ct));
                return await Current() ? Results.Ok(pending) : Results.Forbid();
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (DockerReadException ex) when (ex.ProblemCode is DockerApplicationResourcePolicy.ManagedResource or "docker.resources.facts_changed")
            { return Conflict(); }
            catch (Exception ex) when (ex is SqliteException or CryptographicException or InvalidDataException or IOException or
                HttpRequestException or DockerReadException or System.Text.Json.JsonException or TimeoutException or FormatException)
            { return DockerEndpoints.Problem("docker.operation_unavailable", 503); }
        }
    }

    private sealed class Resource<TChange, TSnapshot> : IResource
        where TChange : class
        where TSnapshot : class, IDockerChangeSnapshot<TChange, TSnapshot>
    {
        public string Kind => TSnapshot.Kind;
        public Task<List<DockerResolutionTarget>> ListAsync(IServiceProvider services, DockerReadGrant grant, CancellationToken ct) =>
            services.GetRequiredService<DockerChangeJournal<TChange, TSnapshot>>().UnconfirmedAsync(grant, ct);

        public async Task<IResult> HandleAsync(IServiceProvider services, DockerReadGrant grant, Guid id, Commit? commit,
            Func<Task<bool>> current, CancellationToken ct)
        {
            using var lease = HostOperationLease.TryEnter("Docker" + DockerChangeJournal<TChange, TSnapshot>.Resource, id);
            if (lease == null) return DockerEndpoints.Problem("docker.engine_busy", 409);
            var journal = services.GetRequiredService<DockerChangeJournal<TChange, TSnapshot>>();
            var record = await journal.FindAsync(grant, id, ct);
            if (record == null) return Results.NotFound();
            var clock = services.GetRequiredService<TimeProvider>();
            long Now() => clock.GetUtcNow().ToUnixTimeSeconds();
            if (commit != null && !Proof.Authorized(grant, commit.Review, Now())) return Conflict();
            if (!record.RequiresResolution || !record.Before.Matches(record.Change)) return Conflict();
            if (!await current()) return Results.Forbid();
            using var engine = LocalDockerInventoryReader.Open(grant.Endpoint, trackProcess: true);
            if (record.Before is ImagePullSnapshot pull) engine.PullTarget = pull.Target;
            var after = await TSnapshot.InspectAsync(engine, grant, record.Change, ct);
            var replaced = record.DispatchProcess?.SupersededBy(engine.DaemonProcess) == true;
            var facts = Describe(record, after, replaced);
            if (facts == null) return Conflict();
            var revision = Proof.Hash(new
            {
                record.Owner, record.Target, record.Request, record.Phase, record.Created, facts,
                Replacement = facts.Effect == "expected" ? null : engine.DaemonProcess
            });
            if (!await current()) return Results.Forbid();
            if (commit == null) return Results.Ok(Proof.IssueForOperation(grant, id, facts, revision, Now()));
            if (commit.Review.Change != facts || commit.Review.Revision != revision ||
                !Proof.Authorized(grant, commit.Review, Now())) return Conflict();

            var accepted = record with { Phase = "resolved", Finished = clock.GetUtcNow(), Resolution = facts };
            if (!await journal.SaveAsync(accepted, ct)) return Conflict();
            return await current() ? Results.Ok(accepted.Receipt) : Results.Forbid();
        }
    }

    internal static DockerResolution? Describe<TChange, TSnapshot>(DockerChangeRecord<TChange, TSnapshot> record, TSnapshot? after, bool replaced = false)
        where TChange : class
        where TSnapshot : class, IDockerChangeSnapshot<TChange, TSnapshot>
    {
        if (!record.RequiresResolution || !record.Before.Matches(record.Change)) return null;
        var expected = record.Before.Verified(record.Change, after);
        if (!expected && !replaced) return null;
        var effect = expected ? "expected" : after?.Revision == record.Before.Revision ? "unchanged" : "diverged";
        // Never include the stored command, labels, mirror target, environment or archive.
        var (action, identity) = record.Change switch
        {
            DockerContainerChange change => (change.Action, change.ContainerId),
            DockerContainerCreateRequest change => ("create", change.Name),
            DockerNetworkCreateRequest change => ("create", change.Name),
            DockerNetworkRemoval change => ("remove", change.NetworkId),
            DockerImageRemoval change => ("remove", change.ImageId),
            DockerImageBuild change => ("build", change.Reference),
            DockerImageImport change => ("import", change.ImageId),
            DockerImageOperationRequest change => ("pull", change.ImageReference),
            DockerVolumeChange change => (change.Action, change.Name),
            _ => throw new InvalidDataException()
        };
        var observed = after switch
        {
            null or VolumeSnapshot { Vacant: true } or ImageImportSnapshot { Vacant: true } or
                ContainerCreationSnapshot { Vacant: true } or NetworkCreationSnapshot { Vacant: true } or
                ImageBuildSnapshot { ImageId: null } or ImagePullSnapshot { LocalId: null } => "absent",
            ContainerSnapshot container => container.State,
            _ => "present"
        };
        var observedId = observed == "absent" ? null : after switch
        {
            null or VolumeSnapshot => null,
            ImageBuildSnapshot build => build.ImageId,
            ImagePullSnapshot image => image.LocalId,
            _ => after.Id
        };
        return new(new(TSnapshot.Kind, record.OperationId), action, identity, observed, observedId,
            (after as ContainerSnapshot)?.Name, record.Before.Revision, after?.Revision ?? Proof.Hash(new { identity, observed }), effect);
    }
}

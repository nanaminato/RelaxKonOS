using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

// The executor stages only reviewed bytes. It must call the guard after staging and before up,
// then supply the full container IDs from a successful project-scoped ps in the same workspace.
internal interface IComposePublisher
{
    Task<IReadOnlyList<string>> PublishAsync(DockerReadGrant grant, VerifiedComposeCandidate candidate,
        Func<CancellationToken, Task> beforeLaunch, CancellationToken ct);
}

internal sealed class LocalReviewedComposeHost(IComposePublisher publisher, TimeProvider clock,
    Func<DockerReadGrant, IDockerInventoryReader> open) : IReviewedComposeHost
{
    internal static LocalReviewedComposeHost Create(IsolatedComposeRenderer renderer, TimeProvider clock) =>
        new(renderer, clock, grant => LocalDockerInventoryReader.Open(grant.Endpoint));

    public IDockerInventoryReader OpenInventory(DockerReadGrant grant) => open(grant);

    public async Task<ComposeCompletion> DispatchAsync(DockerReadGrant grant, Guid operation,
        VerifiedComposeCandidate candidate,
        Func<CancellationToken, Task<bool>> canObserve, Func<CancellationToken, Task> beginDispatch, CancellationToken ct)
    {
        if (operation == Guid.Empty) throw Conflict();
        var retained = candidate.Impacts.Where(i => i.Change == "retain_orphan")
            .Select(i => i.Service).ToHashSet(StringComparer.Ordinal);
        Dictionary<string, EngineFact>? originalVolumes = null;
        string? volumeDigest = null;
        var started = 0;
        HashSet<ComposeMemberProof>? orphans = null;

        async Task Guard(CancellationToken token)
        {
            if (Interlocked.Exchange(ref started, 1) != 0) throw Conflict();
            var before = await ReadAsync(true, token);
            if (clock.GetUtcNow() >= candidate.ExpiresAt) throw Conflict();
            await beginDispatch(token);
            orphans = before.Where(p => retained.Contains(p.Service)).ToHashSet();
        }

        var ids = await publisher.PublishAsync(grant, candidate, Guard, ct);
        ct.ThrowIfCancellationRequested();
        if (orphans == null || ids.Count is 0 or > 4096 || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count)
            throw Conflict();
        var after = await ReadAsync(false, ct);
        if (after.Length != ids.Count || !after.Select(p => p.ContainerId).ToHashSet(StringComparer.Ordinal).SetEquals(ids) ||
            !orphans.SetEquals(after.Where(p => retained.Contains(p.Service)))) throw Conflict();
        return new(operation, grant.EngineId, candidate.Fingerprint, after, volumeDigest ?? throw Conflict());

        async Task<ComposeMemberProof[]> ReadAsync(bool checkBaseline, CancellationToken token)
        {
            var reader = open(grant);
            using var cleanup = reader as IDisposable;
            IReadOnlyList<EngineFact>? facts = null;
            var snapshot = await new DockerEngineObservation(reader, clock).ObserveAsync(grant, token, rows => facts = rows,
                checkBaseline ? canObserve : null);
            var inventory = DockerComposeSources.InventoryDigest(snapshot);
            if (facts == null || inventory == null || checkBaseline && inventory != candidate.Inventory)
                throw Conflict();
            if (checkBaseline) originalVolumes = candidate.Volumes.Check(facts, true);
            else
            {
                candidate.Volumes.CheckApplied(facts, candidate.Impacts, originalVolumes ?? throw Conflict());
                volumeDigest = ComposeVolumePlan.Evidence(candidate.Project, candidate.Impacts,
                    facts.Where(f => f.Kind == EngineResourceKind.Container).ToArray(),
                    facts.Where(f => f.Kind == EngineResourceKind.Volume).ToArray());
            }
            return facts.Where(f => f.Kind == EngineResourceKind.Container && f.Compose?.Project == candidate.Project)
                .Select(ComposeMemberProof.From).ToArray();
        }
    }

    private static DockerReadException Conflict() => new("docker.source_conflict");
}

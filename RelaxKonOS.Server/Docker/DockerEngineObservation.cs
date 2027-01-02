using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

// A grant is issued after host, subject and Engine authorization. Never take it from a request body.
internal sealed record DockerReadGrant(ObservationScope Scope, Guid Generation, string Endpoint, string EngineId);
internal sealed record EnginePort(string Protocol, int Target, string Address, int? Published);
internal sealed record EngineMount(string Type, string Source, string Destination, bool Writable);
internal sealed record ComposeHint(string Project, string WorkingDirectory, string OrderedFiles, string Service);
internal sealed record EngineFact(EngineResourceKind Kind, string Name, string Id, string State,
    string Driver = "", string Scope = "", string Created = "", IReadOnlyList<EngineMount>? Mounts = null,
    ComposeHint? Compose = null, string ImageId = "", IReadOnlyList<EnginePort>? Ports = null,
    ComposeVolumeIdentity? VolumeIdentity = null);
internal interface IDockerInventoryReader
{
    // The reader must pin every read to the authorized endpoint, including identity probes.
    Task<string> EngineIdAsync(DockerReadGrant grant, CancellationToken ct);
    Task<IReadOnlyList<EngineFact>> ReadAsync(DockerReadGrant grant, EngineResourceKind kind,
        Func<Task> requireCurrent, CancellationToken ct);
}

internal sealed partial class DockerEngineObservation(IDockerInventoryReader reader, TimeProvider clock)
{
    private sealed class AccessRevokedException : UnauthorizedAccessException;

    // Readers are single-connection. References must survive a fresh reader within this process.
    private static readonly byte[] Secret = RandomNumberGenerator.GetBytes(32);

    private static string Digest(params object?[] values) =>
        Convert.ToHexString(HMACSHA256.HashData(Secret, JsonSerializer.SerializeToUtf8Bytes(values)));

    internal async Task<Observation<ObservedResource<DockerResourceItem>>> ObserveEngineResourcesAsync(
        DockerReadGrant grant, CancellationToken ct) =>
        (await ObserveAsync(grant, ct)).Resources;

    internal Task<DockerInventorySnapshot> ObserveAsync(DockerReadGrant grant, CancellationToken ct) =>
        ObserveAsync(grant, ct, null, null);

    // Internal evidence only. Keep native IDs and labels off the wire.
    internal async Task<DockerInventorySnapshot> ObserveAsync(DockerReadGrant grant, CancellationToken ct,
        Action<IReadOnlyList<EngineFact>>? capture, Func<CancellationToken, Task<bool>>? current)
    {
        ct.ThrowIfCancellationRequested();
        if (grant.Scope.Policy != ObservationPolicy.Docker || grant.Scope.SubjectId == Guid.Empty ||
            grant.Generation == Guid.Empty || string.IsNullOrWhiteSpace(grant.Endpoint) ||
            string.IsNullOrWhiteSpace(grant.EngineId)) throw new UnauthorizedAccessException();

        var sources = new List<ObservationSource>();
        var facts = new List<EngineFact>();
        // Session and controller loss must escape the native I/O error filters.
        // Otherwise a denial looks like a partial list and the next GET still runs.
        async Task CheckAsync()
        {
            ct.ThrowIfCancellationRequested();
            if (current != null && !await current(ct)) throw new AccessRevokedException();
            ct.ThrowIfCancellationRequested();
        }

        async Task<DockerInventorySnapshot?> IdentityFailureAsync()
        {
            await CheckAsync();
            bool unsupported = false;
            try
            {
                if (await reader.EngineIdAsync(grant, ct) == grant.EngineId) return null;
            }
            catch (Exception e) when (ReadFailure(e)) { unsupported = e is NotSupportedException; }
            await CheckAsync();
            return Missing(unsupported);
        }

        if (await IdentityFailureAsync() is { } initialFailure) return initialFailure;
        foreach (var kind in Enum.GetValues<EngineResourceKind>())
        {
            await CheckAsync();
            var source = "docker." + kind.ToString().ToLowerInvariant();
            try
            {
                var rows = await reader.ReadAsync(grant, kind, CheckAsync, ct);
                ValidateRows(kind, rows, ct, healthOnly: false);
                facts.AddRange(rows);
                sources.Add(new(source, ObservationSourceStatus.Succeeded, []));
            }
            catch (Exception e) when (e is not AccessRevokedException && ReadFailure(e))
            {
                sources.Add(Failed(source, e is NotSupportedException));
            }
        }
        if (await IdentityFailureAsync() is { } finalFailure) return finalFailure;
        await CheckAsync();
        var scope = grant.Scope;
        var engine = Digest(scope.HostId, scope.SubjectId, scope.WorkspaceId, scope.DeviceId, scope.SessionId,
            scope.AppId, grant.Generation, grant.Endpoint, grant.EngineId);
        string Key(EngineFact item) => item.Kind == EngineResourceKind.Volume
            ? Digest(engine, item.Kind, item.Name, item.Driver, item.Scope, item.Created)
            : Digest(engine, item.Kind, item.Id);

        var consumers = facts.Where(x => x.Kind == EngineResourceKind.Container)
            .SelectMany(c => c.Mounts!.Where(m => m.Type == "volume").Select(m => (m.Source, Container: Key(c))))
            .ToLookup(x => x.Source, x => x.Container, StringComparer.Ordinal);
        var summary = ObservationSummary.Create(clock.GetUtcNow(), sources);
        var result = new List<ObservedResource<DockerResourceItem>>();
        foreach (var fact in facts)
        {
            ct.ThrowIfCancellationRequested();
            var key = Key(fact);
            string[] usedBy = fact.Kind == EngineResourceKind.Volume
                ? consumers[fact.Name].Distinct().Order(StringComparer.Ordinal).ToArray() : [];
            var mounts = fact.Mounts?.OrderBy(m => m.Destination, StringComparer.Ordinal).ToArray();
            var revision = Digest(key, fact.Name, fact.State, fact.Driver, fact.Scope, fact.Created,
                mounts, OrderedPorts(fact), fact.Compose, fact.ImageId, fact.VolumeIdentity, usedBy, summary.Outcome);
            var reason = usedBy.Length > 0 ? "volume_in_use" :
                summary.Outcome != ObservationOutcome.Complete ? "inventory_incomplete" : "ownership_unverified";
            result.Add(new("docker.engine", key, "native", revision,
                new(fact.Kind, fact.Name, fact.State, usedBy, fact.Compose != null),
                [new("remove", ActionAvailability.Denied, reason),
                 new("deploy", ActionAvailability.Denied, "source_unverified")]));
        }
        var projects = ObserveProjects(summary, facts, result, ct);
        ct.ThrowIfCancellationRequested();
        if (summary.Outcome == ObservationOutcome.Complete) capture?.Invoke(facts);
        return new(new(summary, result), projects);

        DockerInventorySnapshot Missing(bool unsupported = false)
        {
            ct.ThrowIfCancellationRequested();
            var failure = ObservationSummary.Create(clock.GetUtcNow(), [Failed("docker.engine", unsupported)]);
            return new(new(failure, []), new(failure, []));
        }
    }

    // Only the list probe can accept an unknown binding set. It never returns
    // resource facts to callers or produces a revision from the summary.
    internal static void ValidateListHealth(EngineResourceKind kind, IReadOnlyList<EngineFact> rows, CancellationToken ct) =>
        ValidateRows(kind, rows, ct, healthOnly: true);

    private static void ValidateRows(EngineResourceKind kind, IReadOnlyList<EngineFact> rows, CancellationToken ct, bool healthOnly)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (row.Kind != kind || !Valid(row, healthOnly) || !seen.Add(kind == EngineResourceKind.Volume ? row.Name : row.Id))
                throw new DockerReadException("docker.invalid_inventory");
        }
    }

    private static bool ReadFailure(Exception e) => e is DockerReadException or IOException or TimeoutException
        or UnauthorizedAccessException or NotSupportedException or JsonException;

    private static ObservationSource Failed(string source, bool unsupported) => new(source,
        unsupported ? ObservationSourceStatus.Unsupported : ObservationSourceStatus.Failed,
        [new(source, unsupported ? "unsupported" : "inventory_unavailable", !unsupported)]);

    private static bool ImageId(string id) => id is { Length: 71 } && id.StartsWith("sha256:", StringComparison.Ordinal) && FullId(id[7..]);
    private static bool FullId(string id) => id is { Length: 64 } && id.All(char.IsAsciiHexDigitLower);

    internal static EnginePort[]? OrderedPorts(EngineFact row) => row.Ports?
        .OrderBy(p => p.Protocol, StringComparer.Ordinal).ThenBy(p => p.Target)
        .ThenBy(p => p.Address, StringComparer.Ordinal).ThenBy(p => p.Published).ToArray();

    internal static bool Valid(EngineFact row) => Valid(row, healthOnly: false);

    private static bool Valid(EngineFact row, bool healthOnly) => !string.IsNullOrWhiteSpace(row.Name) && row.Kind switch
    {
        EngineResourceKind.Container => FullId(row.Id) && ImageId(row.ImageId)
            && !string.IsNullOrWhiteSpace(row.State) && row.Mounts != null &&
            (row.Ports == null ? healthOnly && row.State == "running" :
                row.Ports.Distinct().Count() == row.Ports.Count && row.Ports.All(p => p.Protocol is "tcp" or "udp" or "sctp" &&
                p.Target is > 0 and <= 65535 && (p.Published == null ? p.Address.Length == 0 :
                    p.Published is > 0 and <= 65535 && System.Net.IPAddress.TryParse(p.Address, out _)))) &&
            row.Mounts.All(m => m.Type is "volume" or "bind" or "tmpfs" &&
                (m.Type == "tmpfs" || !string.IsNullOrWhiteSpace(m.Source)) && !string.IsNullOrWhiteSpace(m.Destination)) &&
            row.Mounts.DistinctBy(m => m.Destination).Count() == row.Mounts.Count,
        EngineResourceKind.Network => FullId(row.Id) && !string.IsNullOrWhiteSpace(row.Driver) && !string.IsNullOrWhiteSpace(row.Scope),
        EngineResourceKind.Image => ImageId(row.Id),
        EngineResourceKind.Volume => !string.IsNullOrWhiteSpace(row.Driver) && !string.IsNullOrWhiteSpace(row.Scope)
            && System.Text.RegularExpressions.Regex.IsMatch(row.Created, @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,9})?(Z|[+-]\d{2}:\d{2})$")
            && DateTimeOffset.TryParse(row.Created, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var created) && created > DateTimeOffset.UnixEpoch,
        _ => false
    };
}

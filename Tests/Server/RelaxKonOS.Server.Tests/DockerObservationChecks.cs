using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Observations;
using static RelaxKonOS.Server.Docker.EngineResourceKind;

internal static class DockerObservationChecks
{
    internal static async Task RunAsync()
    {
        var scope = new ObservationScope("host", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "docker", ObservationPolicy.Docker, null);
        var grant = new DockerReadGrant(scope, Guid.NewGuid(), "private-endpoint", "engine-a");
        await DockerInventoryWireChecks.RunAsync(grant);
        var reader = new Inventory();
        var observer = new DockerEngineObservation(reader, TimeProvider.System);
        Task<Observation<ObservedResource<DockerResourceItem>>> Read(DockerReadGrant? target = null) =>
            observer.ObserveEngineResourcesAsync(target ?? grant, default);
        try
        {
            await Read(grant with { Scope = scope with { Policy = ObservationPolicy.Smb } });
            throw new Exception("Foreign policy accepted");
        }
        catch (UnauthorizedAccessException) { }
        try
        {
            await observer.ObserveEngineResourcesAsync(grant, new CancellationToken(true));
            throw new Exception("Cancellation ignored");
        }
        catch (OperationCanceledException) { }
        TestAssert.Assert(reader.Probes == 0, "Invalid scope or cancellation invoked the Engine");
        var empty = await Read();
        TestAssert.Assert(empty is { Summary.Outcome: ObservationOutcome.Complete, Items.Count: 0 }, "Successful empty inventory");

        var image = "sha256:" + new string('a', 64);
        var volume = new EngineFact(Volume, "data", "", "", "local", "local", "2025-01-01T00:00:00Z");
        var stopped = new EngineFact(Container, "api", new string('b', 64), "exited",
            Mounts: [new("bind", "/private-token", "/app", false), new("volume", "data", "/data", true)],
            Compose: new("team", "/private-root", "/private-files", "api"), ImageId: image);
        reader.Rows = [stopped, volume, new(Image, "repo:tag", image, ""), new(Network, "internal", new string('c', 64), "")];
        var full = await Read();
        var wire = JsonSerializer.Serialize(full);
        var copy = JsonSerializer.Deserialize<Observation<ObservedResource<DockerResourceItem>>>(wire)!;
        var container = copy.Items.Single(x => x.Value.Kind == Container);
        var data = copy.Items.Single(x => x.Value.Kind == Volume);
        TestAssert.Assert(copy.Summary.Outcome == ObservationOutcome.Complete && copy.Items.Count == 4 &&
            container.Value.HasComposeHint && data.Value.VolumeConsumers.SequenceEqual([container.ResourceKey]) &&
            data.Actions.Any(a => a.ReasonCode == "volume_in_use") &&
            copy.Items.SelectMany(i => i.Actions).All(a => a.Availability == ActionAvailability.Denied) &&
            !wire.Contains("private-") && !wire.Contains("engine-a"), "Stopped container volume protection or redaction failed");

        reader.Rows[0] = stopped with { Mounts = stopped.Mounts!.Reverse().ToArray() };
        reader.Rows.Reverse();
        TestAssert.Assert((await Read()).Items.All(row => full.Items.ContainsRevision(row)),
            "Ordering or sampling time changed revision");
        reader.Rows[reader.Rows.IndexOf(volume)] = volume with { Created = "2026-01-01T00:00:00Z" };
        TestAssert.Assert((await Read()).Items.Single(x => x.Value.Kind == Volume).ResourceKey != data.ResourceKey,
            "Replaced volume inherited old reference");
        foreach (var other in new[] { grant with { Generation = Guid.NewGuid() }, grant with { Endpoint = "other" },
            grant with { Scope = scope with { SubjectId = Guid.NewGuid() } },
            grant with { Scope = scope with { SessionId = Guid.NewGuid() } } })
            TestAssert.Assert(!(await Read(other)).Items.Any(row => full.Items.Any(old => old.ResourceKey == row.ResourceKey)),
                "Reference reused across authorization boundaries");

        reader.Failure = Container;
        var partial = await Read();
        TestAssert.Assert(partial.Summary.Outcome == ObservationOutcome.Partial && partial.Items.Count == 3 &&
            partial.Items.Single(x => x.Value.Kind == Volume).Actions.Any(a => a.ReasonCode == "inventory_incomplete") &&
            !JsonSerializer.Serialize(partial).Contains("private-"), "Missing consumers presented as safe to remove");
        reader.Failure = null;
        reader.Rows = [stopped with { Id = "123456789abc" }, volume with { Created = "" }];
        TestAssert.Assert((await Read()) is { Summary.Outcome: ObservationOutcome.Partial, Items.Count: 0 },
            "Short container ID or unproven volume identity accepted");
        reader.Rows = [stopped, stopped, volume];
        TestAssert.Assert((await Read()) is { Summary.Outcome: ObservationOutcome.Partial, Items.Count: 1 },
            "Duplicate identity treated as distinct containers");
        reader.SwitchAfterProbe = reader.Probes + 1;
        TestAssert.Assert((await Read()) is { Summary.Outcome: ObservationOutcome.Unavailable, Items.Count: 0 },
            "Mixed Engine response disclosed");
        Console.WriteLine("PASS Docker scoped native inventory, volume consumers, missing evidence and endpoint switch.");
    }

    private static bool ContainsRevision(this IReadOnlyList<ObservedResource<DockerResourceItem>> items,
        ObservedResource<DockerResourceItem> row) => items.Any(x => x.ResourceKey == row.ResourceKey && x.Revision == row.Revision);

    private sealed class Inventory : IDockerInventoryReader
    {
        internal int Probes;
        internal int SwitchAfterProbe = int.MaxValue;
        internal EngineResourceKind? Failure;
        internal List<EngineFact> Rows = [];
        public Task<string> EngineIdAsync(DockerReadGrant grant, CancellationToken ct) =>
            Task.FromResult(++Probes > SwitchAfterProbe ? "engine-b" : "engine-a");
        public Task<IReadOnlyList<EngineFact>> ReadAsync(DockerReadGrant grant, EngineResourceKind kind, CancellationToken ct) =>
            kind == Failure ? throw new DockerReadException("private-failure") :
                Task.FromResult<IReadOnlyList<EngineFact>>(Rows.Where(x => x.Kind == kind).ToArray());
    }
}

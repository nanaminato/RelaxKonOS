using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Observations;
using static RelaxKonOS.Protocol.Docker.EngineResourceKind;

internal static class DockerObservationChecks
{
    internal static async Task CheckBindingsAsync(string container, int published)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;
        var scope = new ObservationScope(Environment.MachineName, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), "docker", ObservationPolicy.Docker, null);
        var engine = new DockerCliEngineService(new(), new DisabledDockerProxyResolver(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DockerCliEngineService>.Instance);
        var grant = await LocalDockerInventoryReader.AuthorizeAsync(engine, scope, null, ct)
            ?? throw new Exception("Missing local Engine grant.");
        using var reader = LocalDockerInventoryReader.Open(grant.Endpoint);
        IReadOnlyList<EngineFact>? evidence = null;
        var snapshot = await new DockerEngineObservation(reader, TimeProvider.System)
            .ObserveAsync(grant, ct, rows => evidence = rows, null);
        TestAssert.Assert(snapshot.Resources.Summary.Outcome == ObservationOutcome.Complete &&
            evidence!.Single(r => r.Kind == Container && r.Id == container).Ports is
                [{ Protocol: "tcp", Target: 5432, Address: "127.0.0.1", Published: var host }] && host == published,
            "Missing native binding or incomplete inventory.");
        var catalog = await LocalDockerInventoryReader.CatalogAsync(grant, null, static _ => Task.FromResult(true), ct);
        TestAssert.Assert(catalog != null && catalog.Containers.Single(c => c.Id == container).State == "running" &&
            catalog.Networks.Any(n => n.Name == "bridge" && n.Driver == "bridge" && n.Scope == "local"),
            "Catalog missing the live container or bridge.");
        using var probe = LocalDockerInventoryReader.Open(grant.Endpoint);
        TestAssert.Assert(await probe.CheckInventoryAsync(ct) == true &&
            grant == await LocalDockerInventoryReader.AuthorizeAsync(engine, scope, null, ct),
            "Unattended inventory or final Engine check failed.");
        Console.WriteLine("PASS native Engine grant, exact loopback port, bridge driver and scope, catalog and background inventory.");
        var root = Directory.CreateTempSubdirectory("docker-stats-handoff-");
        try
        {
            var sanitizer = new ObservabilitySanitizer(new ObservabilityOptions
                { AuditHmacKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) });
            await TunnelAlertChecks.DockerStandbyAsync(root.FullName, sanitizer, container, grant.Endpoint);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(recursive: true);
        }
    }

    internal static async Task LiveAsync(string executable, string sha256)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;
        var scope = new ObservationScope(Environment.MachineName, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), "docker", ObservationPolicy.Docker, null);
        var engine = new DockerCliEngineService(new(), new DisabledDockerProxyResolver(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DockerCliEngineService>.Instance);
        var grant = await LocalDockerInventoryReader.AuthorizeAsync(engine, scope, null, ct)
            ?? throw new Exception("Local Engine was not authorized.");
        var snapshot = await LocalDockerInventoryReader.ObserveAsync(grant, null, static _ => Task.FromResult(true), ct);
        snapshot.OnDeserialized();
        foreach (var source in snapshot.Resources.Summary.Sources)
            Console.WriteLine($"{source.SourceId} {source.Status}");
        if (snapshot.Resources.Summary.Outcome != ObservationOutcome.Complete ||
            grant != await LocalDockerInventoryReader.AuthorizeAsync(engine, scope, null, ct))
            throw new Exception("Incomplete inventory or changed daemon");
        foreach (var kind in Enum.GetValues<RelaxKonOS.Protocol.Docker.EngineResourceKind>())
            Console.WriteLine($"{kind} count={snapshot.Resources.Items.Count(row => row.Value.Kind == kind)}");
        await CheckLiveCatalogAsync(grant, ct);
        var renderer = new IsolatedComposeRenderer(executable, sha256);
        var rendered = await renderer.RenderAsync("rkcheck",
            [new("compose.yml", false, "services: {api: {image: rk-check:1}}"u8.ToArray())], [], ct);
        using var doc = JsonDocument.Parse(rendered.Json);
        if (rendered.HasWarnings ||
            doc.RootElement.GetProperty("services").GetProperty("api").GetProperty("image").GetString() != "rk-check:1")
            throw new Exception("Isolated Compose rendering failed");
        Console.WriteLine("PASS native Docker inventory and isolated Compose config");
    }

    private static async Task CheckLiveCatalogAsync(DockerReadGrant grant, CancellationToken ct)
    {
        var root = Directory.CreateTempSubdirectory("docker-live-health-");
        try
        {
            var store = DockerAlertHandoffChecks.Ledger(root.FullName);
            var health = new DockerApiHealth(store, new() { InstanceId = Guid.NewGuid().ToString() },
                NullLogger<DockerApiHealth>.Instance);
            for (var allowed = 0; allowed <= 6; allowed++)
            {
                var checks = 0;
                try
                {
                    await LocalDockerInventoryReader.CatalogAsync(grant, health, _ => Task.FromResult(checks++ < allowed), ct);
                    throw new Exception("Revoked live catalog returned.");
                }
                catch (UnauthorizedAccessException) when (checks == allowed + 1) { }
            }
            Console.WriteLine("PASS live native catalog refused all seven simulated authorization cutoffs.");
            var catalog = await LocalDockerInventoryReader.CatalogAsync(grant, health, static _ => Task.FromResult(true), ct);
            TestAssert.Assert(catalog != null && (await store.ListAlertsAsync(1, null, null, null, ct)).Items.Count == 0,
                "Incomplete live catalog or unexpected alert.");
            Console.WriteLine("PASS live native Docker catalog with health enabled, no spurious alert.");
            if (OperatingSystem.IsWindows() && grant.Endpoint == "npipe:////./pipe/dockerDesktopLinuxEngine")
            {
                foreach (var kind in Enum.GetValues<RelaxKonOS.Protocol.Docker.EngineResourceKind>())
                {
                    var list = health.ListFor(kind);
                    await list.ReportAsync(list.Begin(), true, static () => true, ct);
                    await list.ReportAsync(list.Begin(), false, static () => true, ct);
                }
                var desktop = await LocalDockerInventoryReader.CatalogAsync(grant, health, static _ => Task.FromResult(true), ct);
                var alerts = (await store.ListAlertsAsync(10, null, null, null, ct)).Items;
                TestAssert.Assert(desktop != null && alerts.Count == 4 && alerts.All(a =>
                    a.Status == RelaxKonOS.Protocol.EventAlerts.OperationalAlertStatus.Open && a.OccurrenceCount == 1),
                    "Docker Desktop must not clear native daemon incidents.");
                Console.WriteLine("PASS real Docker Desktop catalog left four simulated native list outages open.");
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(true);
        }
    }

    internal static async Task RunAsync(IComposePreviewRenderer? real = null)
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
            Ports: [], Compose: new("team", "/private-root", "/private-files", "api"), ImageId: image);
        reader.Rows = [stopped, volume, new(Image, "repo:tag", image, ""), new(Network, "internal", new string('c', 64), "", "bridge", "local")];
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
        await CheckProjectsAsync(grant, reader, observer, stopped, real);
        reader.SwitchAfterProbe = reader.Probes + 1;
        TestAssert.Assert((await Read()) is { Summary.Outcome: ObservationOutcome.Unavailable, Items.Count: 0 },
            "Mixed Engine response disclosed");
        Console.WriteLine("PASS Docker scoped native inventory, volume consumers, missing evidence and endpoint switch.");
    }

    private static async Task CheckProjectsAsync(DockerReadGrant grant, Inventory reader,
        DockerEngineObservation observer, EngineFact first, IComposePreviewRenderer? real)
    {
        var hint = first.Compose!;
        var second = first with { Id = new string('d', 64), Name = "worker", State = "running",
            Compose = hint with { Service = "worker" } };
        var external = first with { Id = new string('e', 64), Name = "external", Compose = null };
        reader.Rows = [first, second, external];
        var snapshot = await observer.ObserveAsync(grant, default);
        var project = snapshot.Projects.Items.Single();
        await CheckPublisherAsync(grant, reader, snapshot);
        await DockerComposeSourceChecks.RunAsync(grant, observer, new(project.ResourceKey, project.Revision!), real, state =>
        {
            reader.Failure = state == "partial" ? Volume : null;
            reader.Rows = [first, second, external];
            if (state == "changed")
                reader.Rows.Add(new(Volume, "team_data", "", "", "local", "local", "2026-01-01T00:00:00Z"));
        });
        var wire = JsonSerializer.Serialize(snapshot);
        TestAssert.Assert(snapshot.Resources.Items.Count == 3 && project.Value is
            { Name: "team", AssociationConflict: false, Members.Count: 2 } &&
            project.Value.Members.All(m => snapshot.Resources.Items.Any(r => r.ResourceKey == m.ContainerRef)) &&
            project.Value.Members.Any(m => m.State == "exited") &&
            project.Value.MissingInputs.Contains("authorized_source") && !wire.Contains("private-") &&
            project.Actions.All(a => a.Availability == ActionAvailability.Denied),
            "Runtime grouping hid an external member, disclosed a path or inferred deployment rights");
        reader.Rows.Reverse();
        var reordered = (await observer.ObserveAsync(grant, default)).Projects.Items.Single();
        TestAssert.Assert(reordered.ResourceKey == project.ResourceKey && reordered.Revision == project.Revision,
            "Member order affected project identity");
        var switched = (await observer.ObserveAsync(grant with { Generation = Guid.NewGuid() }, default)).Projects.Items.Single();
        TestAssert.Assert(switched.ResourceKey != project.ResourceKey, "Project reference crossed a connection generation");
        foreach (var changed in new[] { hint with { WorkingDirectory = "/other" }, hint with { OrderedFiles = "b,a" },
            hint with { WorkingDirectory = "" }, hint with { OrderedFiles = "" }, hint with { Service = "" } })
        {
            reader.Rows = [first, second with { Compose = changed }];
            var split = (await observer.ObserveAsync(grant, default)).Projects;
            TestAssert.Assert(split.Items.Count == 2 && split.Items.All(p => p.Value.AssociationConflict &&
                p.Value.Members.Count == 1 && p.Actions.All(a => a.ReasonCode == "association_conflict")),
                "Ambiguous project membership was merged by name");
        }
        reader.Rows = [first with { Compose = hint with { Project = "/private-name", Service = "/private-service" } }];
        var invalid = (await observer.ObserveAsync(grant, default)).Projects;
        TestAssert.Assert(invalid.Items.Single().Value.AssociationConflict && !JsonSerializer.Serialize(invalid).Contains("private-"),
            "Untrusted display labels escaped into the project response");
        reader.Failure = Container;
        var missing = await observer.ObserveAsync(grant, default);
        TestAssert.Assert(missing.Resources.Summary.Outcome == ObservationOutcome.Partial &&
            missing.Projects.Summary.Outcome == ObservationOutcome.Unavailable,
            "Missing container source presented as empty project list");
        reader.Failure = null;
        Console.WriteLine("PASS Docker Compose member grouping, source gaps, conflicting labels and generation isolation.");
    }

    private static async Task CheckPublisherAsync(DockerReadGrant grant, Inventory reader, DockerInventorySnapshot snapshot)
    {
        var original = reader.Rows.ToArray();
        var api = original[0] with { Id = new string('f', 64), State = "running",
            Mounts = [new("volume", "team_data", "/data", true)] };
        var worker = original[1];
        CheckVolumeProtection(api);
        var publisher = new Publisher(reader, api, worker);
        var host = new LocalReviewedComposeHost(publisher, TimeProvider.System, _ => reader);
        var candidate = new VerifiedComposeCandidate("team", new("", [], [], "rev"), "fingerprint",
            DateTimeOffset.UtcNow.AddMinutes(1), [new("api", "possible_replacement", 1, 1, 0),
                new("worker", "retain_orphan", 1, 0, 0)], DockerComposeSources.InventoryDigest(snapshot)!, "fixture",
            new("team", [new("api", api.Mounts[0])]));
        int began = 0;
        var operation = Guid.NewGuid();
        int checks = 0;
        Task<ComposeCompletion> Launch() => host.DispatchAsync(grant, operation, candidate,
            _ => Task.FromResult(++checks <= 7),
            _ => { began++; return Task.CompletedTask; }, default);
        async Task Reject()
        {
            checks = 0;
            try { await Launch(); }
            catch (DockerReadException) { return; }
            throw new Exception("Unverified Compose dispatch accepted");
        }

        for (var allowed = 0; allowed <= 6; allowed++)
        {
            var seen = 0;
            try
            {
                await host.DispatchAsync(grant, operation, candidate, _ => Task.FromResult(seen++ < allowed),
                    _ => throw new Exception("Revoked baseline entered Dispatching."), default);
                throw new Exception("Revoked publisher returned.");
            }
            catch (UnauthorizedAccessException) when (seen == allowed + 1) { }
        }
        TestAssert.Assert(publisher.Writes == 0, "Revoked baseline published.");
        Console.WriteLine("PASS Compose staged baseline refused seven authorization cutoffs before dispatch.");
        reader.Rows[0] = original[0] with { Id = api.Id };
        await Reject();
        reader.Rows = [.. original];
        reader.Failure = Volume;
        await Reject();
        reader.Failure = null;
        await RejectForeignGeneration();
        TestAssert.Assert(began == 0 && publisher.Writes == 0, "Changed baseline reached up");
        foreach (var drift in new[] { "missing", "duplicate", "short", "wrong", "orphan" })
        {
            reader.Rows = [.. original];
            publisher.Drift = drift;
            await Reject();
        }
        reader.Rows = [.. original];
        publisher.Drift = "";
        checks = 0;
        var receipt = await Launch();
        TestAssert.Assert(receipt.Operation == operation && receipt.EngineId == grant.EngineId &&
            receipt.Fingerprint == candidate.Fingerprint && receipt.Members.ToHashSet().SetEquals(
                [ComposeMemberProof.From(api), ComposeMemberProof.From(worker)]) && began == 6 && publisher.Writes == 6,
            "Executor evidence lost operation or retained member");
        reader.Rows = [.. original];
        Console.WriteLine("PASS Compose launch guard, command policy, exact ps IDs and retained orphan identity.");

        async Task RejectForeignGeneration()
        {
            try
            {
                await host.DispatchAsync(grant with { Generation = Guid.NewGuid() }, operation, candidate,
                    _ => Task.FromResult(true), _ => throw new Exception("Stale connection reached launch"), default);
            }
            catch (DockerReadException) { return; }
            throw new Exception("Foreign generation accepted");
        }
    }

    private static void CheckVolumeProtection(EngineFact api)
    {
        var volume = new EngineFact(Volume, "team_data", "", "", "local", "local", "2025-01-01T00:00:00Z",
            VolumeIdentity: new("team", "data"));
        var mount = api.Mounts!.Single();
        var plan = new ComposeVolumePlan("team", [new("api", mount)]);
        ComposeServiceImpact[] impacts = [new("api", "possible_replacement", 1, 1, 0)];
        var baseline = plan.Check([api, volume], true);
        plan.CheckApplied([api, volume], impacts, baseline);

        static void Deny(Action action)
        {
            try { action(); }
            catch (DockerReadException error) when (error.ProblemCode == "docker.source_conflict") { return; }
            throw new Exception("Unverified volume accepted");
        }

        Deny(() => plan.Check([volume], true));
        Deny(() => plan.Check([api], true));
        Deny(() => plan.Check([api, volume with { VolumeIdentity = null }], true));
        Deny(() => plan.Check([api, volume with { VolumeIdentity = new("other", "data") }], true));
        Deny(() => plan.Check([api, volume with { Driver = "plugin" }], true));
        Deny(() => plan.Check([api, volume with { Scope = "global" }], true));
        var external = api with { Name = "outside", Id = new string('8', 64), State = "exited", Compose = null };
        Deny(() => plan.Check([api, volume, external], true));
        Deny(() => plan.CheckApplied([api, volume, external], impacts, baseline));
        Deny(() => plan.CheckApplied([api, volume with { Created = "2026-02-01T00:00:00Z" }], impacts, baseline));
        foreach (var changed in new[] { mount with { Writable = !mount.Writable }, mount with { Destination = "/elsewhere" },
            mount with { Source = "foreign" }, mount with { Type = "bind" } })
            Deny(() => plan.CheckApplied([api with { Mounts = [changed] }, volume], impacts, baseline));
        TestAssert.Assert(ComposeVolumePlan.Evidence("team", impacts, [api, external], [volume]) == null,
            "Late external consumer accepted during recovery");
        Console.WriteLine("PASS Compose volume ownership, stopped foreign consumer, recreation and mount mode drift.");
    }

    private sealed class Publisher(Inventory reader, EngineFact api, EngineFact worker) : IComposePublisher
    {
        internal string Drift = "";
        internal int Writes;
        public Task<IReadOnlyList<string>> PublishAsync(DockerReadGrant grant, VerifiedComposeCandidate candidate,
            Func<CancellationToken, Task> beforeLaunch, CancellationToken ct)
        {
            var start = new System.Diagnostics.ProcessStartInfo();
            start.ArgumentList.Add("--project-name");
            start.ArgumentList.Add(candidate.Project);
            return IsolatedComposeRenderer.UpAndListAsync(start, beforeLaunch, (info, up, _) =>
            {
                var prefix = new[] { "--project-name", "team" };
                var expected = up ? new[] { "up", "--detach", "--no-build", "--pull", "never", "--wait", "--wait-timeout", "120" }
                    : ["ps", "--all", "--quiet", "--no-trunc", "--orphans=true"];
                TestAssert.Assert(info.ArgumentList.SequenceEqual(prefix.Concat(expected)), "Unsafe Compose command");
                if (up)
                {
                    Writes++;
                    reader.Rows[0] = api;
                    reader.Rows.Add(new(Volume, "team_data", "", "", "local", "local",
                        "2025-01-01T00:00:00Z", VolumeIdentity: new("team", "data")));
                    if (Drift == "orphan") reader.Rows[1] = worker with { Id = new string('9', 64) };
                    return Task.FromResult(ReadOnlyMemory<byte>.Empty);
                }
                var output = Drift switch
                {
                    "missing" => api.Id,
                    "duplicate" => api.Id + "\n" + api.Id,
                    "short" => api.Id[..12],
                    "wrong" => api.Id + "\n" + new string('8', 64),
                    _ => reader.Rows[1].Id + "\r\n" + api.Id + "\n"
                };
                return Task.FromResult<ReadOnlyMemory<byte>>(System.Text.Encoding.ASCII.GetBytes(output));
            }, ct);
        }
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
        public Task<IReadOnlyList<EngineFact>> ReadAsync(DockerReadGrant grant, EngineResourceKind kind,
            Func<Task> requireCurrent, CancellationToken ct) =>
            kind == Failure ? throw new DockerReadException("private-failure") :
                Task.FromResult<IReadOnlyList<EngineFact>>(Rows.Where(x => x.Kind == kind).ToArray());
    }
}

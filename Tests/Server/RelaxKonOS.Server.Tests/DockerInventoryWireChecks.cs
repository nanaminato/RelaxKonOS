using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.EventAlerts;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Docker;

internal static class DockerInventoryWireChecks
{
    internal static async Task RunAsync(DockerReadGrant grant)
    {
        try
        {
            using var unexpected = LocalDockerInventoryReader.Open("tcp://localhost:2375");
            throw new Exception("Unselected transport accepted");
        }
        catch (NotSupportedException) { }

        var version = new { Version = "28.5.0-ce", ApiVersion = "1.51" };
        foreach (var item in new[] { version, version with { Version = " " }, version with { Version = "bad\ntext" },
                     version with { ApiVersion = "1.2.3" }, version with { ApiVersion = "01.42" }, version with { ApiVersion = "v1" } })
            TestAssert.Assert(LocalDockerInventoryReader.IsEngineVersion(JsonSerializer.SerializeToElement(item)) ==
                (item == version), "Unexpected version response accepted.");
        TestAssert.Assert(!LocalDockerInventoryReader.IsEngineVersion(JsonSerializer.SerializeToElement(new { Version = "1" })),
            "An incomplete Engine response cannot prove recovery.");

        var none = new { Id = new string('d', 64), Name = "none", Driver = "null", Scope = "local" };
        foreach (var network in new[] { none, none with { Name = "other" }, none with { Driver = "bridge" },
                     none with { Scope = "swarm" }, none with { Id = "short" }, none with { Id = new string('g', 64) } })
            TestAssert.Assert(LocalDockerInventoryReader.IsNullNetwork(JsonSerializer.SerializeToElement(network)) ==
                (network == none), "The network inspection baseline accepted an unexpected identity.");

        var targetId = new string('e', 64);
        var networkProbe = DockerResourceProbe.TargetNetworkInspect(targetId)!;
        TestAssert.Assert(networkProbe.Path == $"networks/{targetId}", "Wrong network inspection path.");
        foreach (var invalid in new[] { "none", "bridge", targetId[..12], targetId.ToUpperInvariant(),
                     targetId + "/json", targetId + "?verbose=1", targetId[..63] + "\n" })
        {
            try { DockerResourceProbe.TargetNetworkInspect(invalid); throw new Exception("Unsafe network target."); }
            catch (InvalidOperationException) { }
        }
        var local = new { Id = targetId, Name = "private-bridge", Driver = "bridge", Scope = "local" };
        foreach (var item in new[] { local, local with { Id = none.Id }, local with { Scope = "swarm" },
                     local with { Name = " " }, local with { Driver = "bad\ntext" } })
            TestAssert.Assert(networkProbe.Accepts(JsonSerializer.SerializeToElement(item)) == (item == local),
                "Unexpected network inspection baseline.");
        foreach (var endpoints in new object[] { new { }, new[] { "bad" } })
            TestAssert.Assert(networkProbe.Accepts(JsonSerializer.SerializeToElement(new
                { local.Id, local.Name, local.Driver, local.Scope, Containers = endpoints })) == (endpoints is not Array),
                "Malformed network endpoints accepted.");
        var imageId = "sha256:" + targetId;
        var inspect = DockerResourceProbe.ImageInspect(imageId)!;
        TestAssert.Assert(inspect.Path == $"images/{imageId}/json", "Wrong image inspection path.");
        foreach (var invalid in new[] { "repo:latest", targetId, imageId[..^1], imageId.ToUpperInvariant(),
                     "sha256:" + targetId.ToUpperInvariant(), imageId + "/json", "sha256:" + new string('g', 64) })
        {
            try { DockerResourceProbe.ImageInspect(invalid); throw new Exception("Unsafe image target."); }
            catch (InvalidOperationException) { }
        }
        var inspected = new { Id = imageId, Size = 0L, RootFS = new { Type = "layers" } };
        foreach (var item in new[] { inspected, inspected with { Size = -1 }, inspected with { RootFS = new { Type = "unknown" } } })
            TestAssert.Assert(inspect.Accepts(JsonSerializer.SerializeToElement(item)) == (item == inspected),
                "Invalid image inspection baseline.");
        var targeted = new[]
        {
            DockerResourceProbe.ContainerInspect(targetId)!,
            DockerResourceProbe.ContainerStats(targetId)!,
            DockerResourceProbe.ContainerLogs(targetId)!,
            inspect,
            networkProbe,
            DockerResourceProbe.VolumeInspect("probe-vol")!
        };
        foreach (var invalid in new[] { "a", "x/y", "/abc", "ab#c", "a%2fb", "a?b", ".hidden", "ab\n", new string('a', 256) })
        {
            try { DockerResourceProbe.VolumeInspect(invalid); throw new Exception("Unsafe probe volume."); }
            catch (InvalidOperationException) { }
        }
        foreach (var invalid in new[] { "short", targetId.ToUpperInvariant(), targetId + "/", " " })
        {
            try { DockerResourceProbe.ContainerLogs(invalid); throw new Exception("Unsafe log ID."); }
            catch (InvalidOperationException) { }
            try { DockerResourceProbe.ContainerStats(invalid); throw new Exception("Unsafe probe ID."); }
            catch (InvalidOperationException) { }
        }
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        var calls = new List<string>();
        var mode = "ok";
        var stalledList = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var image = "sha256:" + new string('f', 64);
        var volumeLabels = new Dictionary<string, string>
        {
            ["com.docker.compose.project"] = "secret-project",
            ["com.docker.compose.volume"] = "secret-key"
        };
        var options = new Dictionary<string, string>();
        var container = new
        {
            Id = new string('a', 64), Names = new[] { "/web", "/other/link" }, State = "exited", ImageID = image[7..],
            Image = "demo:1", Status = "Exited (0)", Command = "secret-command",
            Ports = new[] { new { Type = "tcp", PrivatePort = 80, PublicPort = 8080, IP = "127.0.0.1" } },
            Labels = new Dictionary<string, string>
            {
                ["com.docker.compose.project"] = "team", ["com.docker.compose.service"] = "web",
                ["com.docker.compose.project.working_dir"] = "/secret-source",
                ["com.docker.compose.project.config_files"] = "/secret-file",
                ["other"] = "secret-label"
            },
            Mounts = new[] { new { Type = "volume", Name = "db", Source = "/secret-data", Destination = "/db", RW = false } }
        };
        app.Run(async context =>
        {
            var path = context.Request.Path + context.Request.QueryString;
            calls.Add(context.Request.Method + " " + path);
            if (path.StartsWith("/v1.47/containers/" + targetId) || path == "/v1.47/volumes/probe-vol" ||
                path == $"/v1.47/images/{imageId}/json" || path == $"/v1.47/networks/{targetId}")
            {
                if (mode == "denied") { context.Response.StatusCode = 403; return; }
                if (mode == "missing") { context.Response.StatusCode = 404; return; }
                if (mode == "stall")
                {
                    await Task.Delay(Timeout.Infinite, context.RequestAborted);
                    return;
                }
                if (path == $"/v1.47/containers/{targetId}/logs?stdout=true&stderr=true&follow=false&tail=0")
                {
                    if (mode == "redirect") { context.Response.Redirect("/unexpected"); return; }
                    context.Response.ContentType = mode switch
                    {
                        "wrong" => "application/json",
                        "raw" => "application/vnd.docker.raw-stream",
                        _ => "application/vnd.docker.multiplexed-stream"
                    };
                    if (mode == "empty") { context.Response.ContentLength = 1; await context.Response.WriteAsync("x"); }
                    if (mode == "encoded") context.Response.Headers.ContentEncoding = "gzip";
                    if (mode is "chunked" or "nonempty" or "body-stall")
                    {
                        await context.Response.Body.FlushAsync();
                        if (mode == "nonempty") await context.Response.WriteAsync("x");
                        if (mode == "body-stall") await Task.Delay(Timeout.Infinite, context.RequestAborted);
                    }
                    return;
                }
                var id = mode == "wrong" ? new string('a', 64) : targetId;
                await context.Response.WriteAsync(mode == "empty" ? "{}" :
                    path == $"/v1.47/networks/{targetId}" ?
                        JsonSerializer.Serialize(local with { Id = id }) :
                    path == $"/v1.47/images/{imageId}/json" ?
                        JsonSerializer.Serialize(inspected with { Id = "sha256:" + id }) :
                    path == $"/v1.47/containers/{targetId}/json" ?
                        JsonSerializer.Serialize(new { Id = id, State = new { Status = "running" } }) :
                    path == $"/v1.47/containers/{targetId}/stats?stream=false&one-shot=true" ?
                        JsonSerializer.Serialize(new { id, read = DateTimeOffset.UtcNow, cpu_stats = new { }, memory_stats = new { } }) :
                        JsonSerializer.Serialize(new { Name = mode == "wrong" ? "other" : "probe-vol", Driver = "local", Scope = "local" }));
                return;
            }
            if (path == "/_ping")
            {
                if (mode == "moved") context.Response.Redirect("/unexpected");
                else context.Response.StatusCode = mode == "denied" ? 403 : 200;
                return;
            }
            if (mode == "disconnect") context.Response.Headers.Connection = "close";
            if ((path == "/v1.47/info" && (mode is "info-error" or "first-stall" || mode == "last-stall" && calls.Count > 1)) ||
                (mode is "list-error" or "catalog-list-stall" or "partial" or "large" && path == "/v1.47/networks"))
            {
                context.Response.StatusCode = mode is "catalog-list-stall" or "partial" or "large" or "first-stall" or "last-stall" ? 200 : 503;
                context.Response.ContentLength = mode == "large" ? 16 * 1024 * 1024 + 1 : 2;
                if (mode == "partial") stalledList.TrySetResult();
                await context.Response.WriteAsync("[");
                await context.Response.Body.FlushAsync();
                await Task.Delay(Timeout.Infinite, context.RequestAborted);
                return;
            }
            if (mode == "redirect" && path == "/v1.47/networks")
            {
                context.Response.Redirect("/unexpected");
                return;
            }
            if (path == $"/v1.47/containers/{container.Id}/json")
            {
                var ports = new Dictionary<string, object?>();
                var configured = new Dictionary<string, object?>();
                if (mode == "detail-live") ports["80/tcp"] = null;
                if (mode == "detail-configured") configured["80/tcp"] = null;
                await context.Response.WriteAsJsonAsync(new
                {
                    Id = mode == "detail-replaced" ? targetId : container.Id,
                    Name = mode == "detail-rename" ? "/other" : "/web",
                    State = new { Status = mode == "detail-exit" ? "exited" : "running" },
                    HostConfig = new { NetworkMode = mode == "detail-network" ? "other" : "team_default",
                        PublishAllPorts = mode == "detail-all", PortBindings = configured },
                    NetworkSettings = new { Ports = mode == "detail-null" ? null : ports },
                    Config = new { Env = new[] { "PRIVATE=inspect-secret" } }
                }, JsonSerializerOptions.Default);
                return;
            }
            await context.Response.WriteAsync(path switch
            {
                "/v1.47/containers/json?all=1" when mode.StartsWith("summary-", StringComparison.Ordinal) =>
                    JsonSerializer.Serialize(new[] { new
                    {
                        container.Id, container.Names, State = mode == "summary-stopped" ? "exited" : "running",
                        container.ImageID, container.Image, container.Status, container.Labels, container.Mounts,
                        Ports = (object?)null, HostConfig = new { NetworkMode = mode == "summary-mode" ? "other" : "team_default" },
                        NetworkSettings = new { Networks = new { team_default = new
                        {
                            NetworkID = mode == "summary-network" ? "bad" : new string('b', 64),
                            EndpointID = mode == "summary-endpoint" ? "" : new string('c', 64)
                        } } }
                    } }),
                "/v1.47/containers/json?all=1" when mode.StartsWith("sql-", StringComparison.Ordinal) =>
                    JsonSerializer.Serialize(new[] { new
                    {
                        Id = mode == "sql-short" ? container.Id[..12] : container.Id,
                        Names = mode == "sql-ambiguous" ? new[] { "/other", "/web" } : container.Names,
                        Image = mode == "sql-image" ? "" : container.Image,
                        ImageID = mode == "sql-digest" ? "sha256:short" : image,
                        State = mode == "sql-state" ? " " : container.State
                    } }),
                "/v1.47/containers/json?all=1" when mode.StartsWith("detail-", StringComparison.Ordinal) =>
                    JsonSerializer.Serialize(new[] { new
                    {
                        container.Id, container.Names, State = "running", container.ImageID, container.Image, container.Status,
                        container.Labels, container.Mounts, Ports = (object?)null, HostConfig = new { NetworkMode = "team_default" }
                    } }),
                "/v1.47/info" when mode == "restart" && calls.Count > 1 => """{"ID":"engine-b"}""",
                "/v1.47/containers/json?all=1" when mode is "none" or "bridge" => JsonSerializer.Serialize(new[] { new
                {
                    container.Id, container.Names, container.State, container.ImageID, container.Image, container.Status,
                    container.Labels, container.Mounts, Ports = (object?)null, HostConfig = new { NetworkMode = mode }
                } }),
                "/v1.47/containers/json?all=1" when mode is "duplicate-port" or "invalid-address" => JsonSerializer.Serialize(new[] { new
                {
                    container.Id, container.Names, container.State, container.ImageID, container.Image, container.Status,
                    container.Labels, container.Mounts,
                    Ports = mode == "duplicate-port" ? new[] { container.Ports[0], container.Ports[0] } :
                        new[] { new { Type = "tcp", PrivatePort = 80, PublicPort = 8080, IP = "private-invalid-host" } }
                } }),
                "/v1.47/networks" when mode is "empty-driver" or "empty-scope" => JsonSerializer.Serialize(new[] { new
                {
                    Id = new string('b', 64), Name = "test", Driver = mode == "empty-driver" ? " " : "bridge",
                    Scope = mode == "empty-scope" ? "" : "local"
                } }),
                "/v1.47/containers/json?all=1" when mode == "duplicates" => JsonSerializer.Serialize(new[] { container, container }),
                "/v1.47/info" => mode == "duplicate" ? """{"ID":"hidden","ID":"engine-a"}""" : """{"ID":"engine-a"}""",
                "/v1.47/containers/json?all=1" => JsonSerializer.Serialize(new[] { container }),
                "/v1.47/images/json?all=1" => JsonSerializer.Serialize(new[] { new { Id = image, Size = 123, Created = 1, RepoTags = new[] { "b:1", "a:1" } } }),
                "/v1.47/networks" => JsonSerializer.Serialize(new[] { new { Id = new string('b', 64), Name = "test", Driver = "bridge", Scope = "local" } }),
                "/v1.47/volumes" => mode == "warnings" ? """{"Volumes":null,"Warnings":["secret-warning"]}""" :
                    JsonSerializer.Serialize(new { Volumes = new[] { new { Name = "db", CreatedAt = "2025-01-01T00:00:00Z",
                        Driver = "local", Scope = "local", Mountpoint = "/data/db", Labels = volumeLabels, Options = options } }, Warnings = (string[]?)null }),
                _ => throw new InvalidOperationException()
            });
        });
        await app.StartAsync();
        var target = new Uri(app.Urls.Single());
        int connections = 0;
        async ValueTask<Stream> Connect(CancellationToken ct)
        {
            connections++;
            var client = new Socket(SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await client.ConnectAsync(IPAddress.Loopback, target.Port, ct);
                return new NetworkStream(client, ownsSocket: true);
            }
            catch { client.Dispose(); throw; }
        }

        async Task<Observation<ObservedResource<DockerResourceItem>>> Read(string scenario)
        {
            mode = scenario;
            calls.Clear();
            using var reader = new LocalDockerInventoryReader(grant.Endpoint, Connect);
            return await new DockerEngineObservation(reader, TimeProvider.System).ObserveEngineResourcesAsync(grant, default);
        }
        using (var reader = new LocalDockerInventoryReader("wrong", Connect))
            TestAssert.Assert((await new DockerEngineObservation(reader, TimeProvider.System)
                .ObserveEngineResourcesAsync(grant, default)).Summary.Outcome == ObservationOutcome.Unavailable &&
                connections == 0, "Wrong endpoint contacted");

        var full = await Read("ok");
        TestAssert.Assert(full.Summary.Outcome == ObservationOutcome.Complete && full.Items.Count == 4 &&
            calls.SequenceEqual(["GET /v1.47/info", "GET /v1.47/containers/json?all=1", "GET /v1.47/images/json?all=1",
                "GET /v1.47/networks", "GET /v1.47/volumes", "GET /v1.47/info"]) && connections == 1 &&
            full.Items.Single(i => i.Value.Name == "web").Value.HasComposeHint &&
            full.Items.Single(i => i.Value.Name == "db").Value.VolumeConsumers.Count == 1 &&
            full.Items.Any(i => i.Value.Name == "a:1, b:1") && !JsonSerializer.Serialize(full).Contains("secret"),
            "Engine API request, label projection, volume identity or redaction failed");
        var expectedRequests = calls.ToArray();
        var sql = grant with { Generation = grant.Scope.SessionId!.Value };
        string[] validHints = ["ok", "warnings", "empty-driver", "sql-minimal", "bridge", "detail-empty",
            "duplicate-port", "invalid-address"];
        foreach (var scenario in validHints.Concat(["restart", "duplicates", "disconnect", "duplicate",
                     "sql-short", "sql-ambiguous", "sql-image", "sql-digest", "sql-state"]))
        {
            mode = scenario;
            calls.Clear();
            var sqlConnections = connections;
            using var reader = new LocalDockerInventoryReader(sql.Endpoint, Connect);
            IReadOnlyList<DockerContainerCandidate>? rows;
            try { rows = await reader.ReadContainerCandidatesAsync(sql, _ => Task.FromResult(true), default); }
            catch (Exception ex) when (ex is IOException or JsonException or DockerReadException) { rows = null; }
            TestAssert.Assert(connections == sqlConnections + 1, "Database discovery changed connections.");
            if (validHints.Contains(scenario))
                TestAssert.Assert(rows is [{ Image: "demo:1", Name: "web" }] && rows[0].ImageId == image &&
                    !JsonSerializer.Serialize(rows).Contains("secret") && calls.SequenceEqual(
                    ["GET /v1.47/info", "GET /v1.47/containers/json?all=1", "GET /v1.47/info"]),
                    "Database discovery depended on other resources.");
            else TestAssert.Assert(rows == null, "Database discovery accepted " + scenario);
        }
        Console.WriteLine("PASS SQL candidates use identity, image and state only, no inspect for null ports, invalid identities refused.");
        mode = "ok";
        for (var allowed = 0; allowed <= 3; allowed++)
        {
            calls.Clear();
            using var reader = new LocalDockerInventoryReader(sql.Endpoint, Connect);
            try
            {
                await reader.ReadContainerCandidatesAsync(sql, _ => Task.FromResult(calls.Count < allowed), default);
                throw new Exception("Database discovery returned after revocation.");
            }
            catch (UnauthorizedAccessException) { }
            TestAssert.Assert(calls.Count == allowed, "Database discovery contacted Engine after revocation.");
        }
        Console.WriteLine("PASS Docker SQL discovery reads only containers between identity checks on one connection, rejects malformed lists, disconnect, restart and four revocation points.");
        TestAssert.Assert((await Read("none")).Summary.Outcome == ObservationOutcome.Complete &&
            (await Read("bridge")).Summary.Outcome == ObservationOutcome.Partial,
            "Disabled network or unresolved port bindings misclassified");
        Console.WriteLine("PASS Docker null ports accepted for network none and refused for stopped bridge.");
        foreach (var scenario in new[] { "detail-empty", "detail-replaced", "detail-rename", "detail-exit",
                     "detail-network", "detail-all", "detail-configured", "detail-live", "detail-null" })
        {
            var prior = connections;
            var result = await Read(scenario);
            TestAssert.Assert(result.Summary.Outcome == (scenario == "detail-empty"
                ? ObservationOutcome.Complete : ObservationOutcome.Partial) &&
                connections == prior + 1 && calls.Count == 7 && calls[2] == $"GET /v1.47/containers/{container.Id}/json" &&
                !JsonSerializer.Serialize(result).Contains("inspect-secret"), "Unexpected port evidence: " + scenario);
        }
        mode = "detail-empty";
        calls.Clear();
        using (var reader = new LocalDockerInventoryReader(grant.Endpoint, Connect))
        {
            try
            {
                await reader.ReadCatalogAsync(grant, null, _ => Task.FromResult(calls.Count != 2), default);
                throw new Exception("Revoked detail returned.");
            }
            catch (UnauthorizedAccessException) { }
            TestAssert.Assert(calls.SequenceEqual(expectedRequests.Take(2)), "Unauthorized detail or later list requested.");
        }
        Console.WriteLine("PASS Docker null ports verified by pinned inspect, eight conflicting facts rejected, revocation before inspect stopped batch.");
        string[] malformed = ["duplicate-port", "invalid-address", "empty-driver", "empty-scope"];
        foreach (var scenario in malformed)
        {
            var incomplete = await Read(scenario);
            TestAssert.Assert(incomplete.Summary.Outcome == ObservationOutcome.Partial && incomplete.Items.Count == 3 &&
                !JsonSerializer.Serialize(incomplete).Contains("private-invalid-host"), "Invalid Engine facts survived " + scenario);
        }
        foreach (var scenario in malformed.Concat(["ok", "restart", "warnings", "duplicates", "disconnect"]))
        {
            mode = scenario;
            var priorConnections = connections;
            calls.Clear();
            using var reader = new LocalDockerInventoryReader(grant.Endpoint, Connect);
            var display = await reader.ReadCatalogAsync(grant, null, static _ => Task.FromResult(true), default);
            TestAssert.Assert(connections == priorConnections + 1, "Catalog opened a replacement connection.");
            if (scenario != "ok")
                TestAssert.Assert(display == null, "Catalog returned rows after " + scenario);
            else
                TestAssert.Assert(display != null && calls.SequenceEqual(expectedRequests) &&
                    display.Containers.Single().Image == "demo:1" && display.Images.Count == 2 &&
                    display.Networks.Single().Id.Length == 64 && display.Volumes.Single().Mountpoint == "/data/db" &&
                    !JsonSerializer.Serialize(display).Contains("secret"), "Catalog lost fields or exposed private Engine data.");
        }
        Console.WriteLine("PASS Docker catalog uses one Engine connection and rejects restart, warnings, duplicates and disconnect.");
        mode = "ok";
        for (var allowed = 0; allowed <= expectedRequests.Length; allowed++)
        {
            calls.Clear();
            using var reader = new LocalDockerInventoryReader(grant.Endpoint, Connect);
            try
            {
                await reader.ReadCatalogAsync(grant, null, _ => Task.FromResult(calls.Count < allowed), default);
                throw new Exception("Revoked catalog returned.");
            }
            catch (UnauthorizedAccessException) { }
            TestAssert.Assert(calls.SequenceEqual(expectedRequests.Take(allowed)), "Catalog read beyond revocation.");
        }
        Console.WriteLine("PASS Docker catalog stopped at all seven authorization boundaries on one Engine connection.");
        var ledgerRoot = Directory.CreateTempSubdirectory("docker-inventory-");
        try
        {
            var store = DockerAlertHandoffChecks.Ledger(ledgerRoot.FullName);
            var health = new DockerApiHealth(store, new() { InstanceId = Guid.NewGuid().ToString() },
                NullLogger<DockerApiHealth>.Instance);
            async Task Observe(string scenario, bool current = true, CancellationToken token = default)
            {
                mode = scenario;
                calls.Clear();
                var prior = connections;
                using var reader = new LocalDockerInventoryReader(grant.Endpoint, Connect, currentPeer: () => current);
                var result = await reader.ReadCatalogAsync(grant, health, static _ => Task.FromResult(true), token);
                TestAssert.Assert((result != null) == (scenario == "ok") && connections == prior + 1 &&
                    calls.SequenceEqual(expectedRequests.Take(scenario switch
                    {
                        "first-stall" or "info-error" => 1,
                        "catalog-list-stall" => 4,
                        _ => 6
                    })),
                    "Unexpected monitored catalog requests for " + scenario);
            }
            async Task VerifyInfo(int cycle, OperationalAlertStatus status)
            {
                var alert = (await store.ListAlertsAsync(20, null, null, null, default)).Items.Single();
                TestAssert.Assert(alert.Type == "docker.api_timeout" && alert.Status == status &&
                    alert.OccurrenceCount == cycle, "Inventory identity timeout attributed to wrong source or cycle.");
            }
            await Observe("ok");
            await Observe("first-stall");
            await VerifyInfo(1, OperationalAlertStatus.Open);
            await Observe("info-error");
            await Observe("restart");
            await Observe("warnings");
            await Observe("ok", current: false);
            await VerifyInfo(1, OperationalAlertStatus.Open);
            await Observe("ok");
            await VerifyInfo(1, OperationalAlertStatus.Resolved);
            using var cancelRead = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try
            {
                await Observe("first-stall", token: cancelRead.Token);
                throw new Exception("Cancelled catalog returned.");
            }
            catch (OperationCanceledException) when (cancelRead.IsCancellationRequested) { }
            await VerifyInfo(1, OperationalAlertStatus.Resolved);
            await Observe("last-stall");
            await VerifyInfo(2, OperationalAlertStatus.Open);
            await Observe("ok");
            await VerifyInfo(2, OperationalAlertStatus.Resolved);
            await Observe("catalog-list-stall");
            var projections = (await store.ListAlertsAsync(20, null, null, null, default)).Items;
            TestAssert.Assert(projections.Count == 3 &&
                projections.Single(x => x.Type == "docker.network_list_timeout") is { Status: OperationalAlertStatus.Open, OccurrenceCount: 1 } &&
                projections.Single(x => x.Type == "docker.api_timeout") is { Status: OperationalAlertStatus.Resolved, OccurrenceCount: 2 } &&
                projections.Single(x => x.Type == "docker.inventory_timeout") is { Status: OperationalAlertStatus.Open, OccurrenceCount: 1 },
                "List timeout changed identity health.");
            async Task CheckNetworkAsync(OperationalAlertStatus status)
            {
                var alerts = (await store.ListAlertsAsync(20, null, null, null, default)).Items;
                TestAssert.Assert(alerts.Count == 3 && alerts.Single(a => a.Type == "docker.network_list_timeout")
                    is { OccurrenceCount: 1 } incident && incident.Status == status, "Unexpected network list incident.");
            }
            await Observe("warnings");
            await Observe("restart");
            await Observe("ok", current: false);
            await CheckNetworkAsync(OperationalAlertStatus.Open);
            Console.WriteLine("PASS Docker catalog list timeout isolated from identity health.");
            Console.WriteLine("PASS Docker catalog first and last /info timeouts, two recoveries, peer change, restart, partial, rejection and cancellation.");

            var management = ledgerRoot.CreateSubdirectory(Path.Combine("data", "module-management"));
            var settings = new EventAlertsOptions { DockerInventoryProbeEnabled = true };
            using var monitor = new DockerAvailabilityMonitor(store, settings, new(), null,
                NullLogger<DockerAvailabilityMonitor>.Instance, health, new TestHostEnvironment(ledgerRoot.FullName));
            var lease = Path.Combine(management.FullName, monitor.Inventory.File);
            async Task VerifyProbeAsync(int cutoff, bool replace)
            {
                mode = "summary-attached";
                calls.Clear();
                settings.DockerInventoryProbeEnabled = true;
                int confirmations = 0;
                bool interrupted = false;
                await monitor.ProbeAsync(monitor.Inventory, async (token, stillOwner) =>
                {
                    using var reader = new LocalDockerInventoryReader(grant.Endpoint, Connect);
                    return await reader.CheckInventoryAsync(token, next =>
                    {
                        if (calls.Count == cutoff)
                        {
                            if (replace)
                            {
                                File.Move(lease, lease + "." + cutoff);
                                File.WriteAllText(lease, "");
                            }
                            else settings.DockerInventoryProbeEnabled = false;
                            interrupted = true;
                        }
                        return stillOwner(next);
                    });
                }, _ => { confirmations++; return Task.FromResult(true); }, () => true, default,
                    (action, token) => action(token));
                var alert = (await store.ListAlertsAsync(20, null, null, null, default)).Items
                    .Single(x => x.Type == "docker.inventory_timeout");
                TestAssert.Assert(calls.SequenceEqual(expectedRequests.Take(cutoff)) && interrupted == (cutoff < 6) &&
                    confirmations == (interrupted ? 0 : 1) &&
                    alert.Status == (interrupted ? OperationalAlertStatus.Open : OperationalAlertStatus.Resolved),
                    $"Unexpected inventory probe outcome at {cutoff}, replaced={replace}, calls={calls.Count}.");
            }
            for (int cutoff = 1; cutoff <= 5; cutoff++)
            {
                await VerifyProbeAsync(cutoff, false);
                if (OperatingSystem.IsLinux()) await VerifyProbeAsync(cutoff, true);
            }
            await VerifyProbeAsync(6, false);
            await CheckNetworkAsync(OperationalAlertStatus.Open);
            await Observe("ok");
            await CheckNetworkAsync(OperationalAlertStatus.Resolved);
            Console.WriteLine("PASS Docker network list stall survived partial, restart, stale peer and aggregate recovery; complete catalog recovered the exact list.");
            Console.WriteLine("PASS inventory source disabled at five boundaries, no stale GET or recovery, attached summary recovered after takeover.");
            if (OperatingSystem.IsLinux())
                Console.WriteLine("PASS Linux inventory source lease replacement stopped each of five follow-up GETs.");

        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            ledgerRoot.Delete(true);
        }
        var takeover = Directory.CreateTempSubdirectory("relaxkonos-event-alerts-");
        try
        {
            await DockerAlertHandoffChecks.VerifyAsync(takeover.FullName, async health =>
            {
                mode = "ok";
                calls.Clear();
                var prior = connections;
                using var reader = new LocalDockerInventoryReader(grant.Endpoint, Connect, currentPeer: static () => true);
                var catalog = await reader.ReadCatalogAsync(grant, health, static _ => Task.FromResult(true), default);
                TestAssert.Assert(catalog != null && connections == prior + 1 && calls.SequenceEqual(expectedRequests),
                    "Cross-process recovery required extra Engine requests.");
            });
            Console.WriteLine("PASS cross-process catalog recovery: six incidents resolved, ten untouched, two cycles on pinned connections.");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            takeover.Delete(true);
        }
        var repeated = await Read("ok");
        TestAssert.Assert(repeated.Items.Select(i => (i.ResourceKey, i.Revision))
            .SequenceEqual(full.Items.Select(i => (i.ResourceKey, i.Revision))),
            "A fresh pinned connection invalidated an unchanged inventory in the same generation");
        options["device"] = "/secret-volume";
        var configured = await Read("ok");
        var ordinary = full.Items.Single(i => i.Value.Name == "db");
        var changed = configured.Items.Single(i => i.Value.Name == "db");
        TestAssert.Assert(ordinary.ResourceKey == changed.ResourceKey && ordinary.Revision != changed.Revision &&
            !JsonSerializer.Serialize(configured).Contains("secret"), "Local driver options did not invalidate volume eligibility");
        options.Clear();
        container.Labels.Remove("com.docker.compose.project");
        using (var reader = new LocalDockerInventoryReader(grant.Endpoint, Connect))
        {
            var snapshot = await new DockerEngineObservation(reader, TimeProvider.System).ObserveAsync(grant, default);
            var unbound = snapshot.Projects.Items.Single();
            TestAssert.Assert(unbound.Value.AssociationConflict && unbound.Value.MissingInputs.Contains("project_hint") &&
                !JsonSerializer.Serialize(snapshot).Contains("secret"), "Partial Compose labels disappeared or disclosed source");
        }
        TestAssert.Assert((await Read("warnings")) is { Summary.Outcome: ObservationOutcome.Partial, Items.Count: 3 },
            "Volume warnings treated as confirmed empty");
        TestAssert.Assert((await Read("redirect")).Summary.Outcome == ObservationOutcome.Partial &&
            calls.All(c => !c.Contains("unexpected")), "Redirect followed");
        TestAssert.Assert((await Read("duplicate")).Summary.Outcome == ObservationOutcome.Unavailable &&
            calls.Count == 1, "Duplicate Engine identity accepted");
        foreach (var scenario in new[] { "ok", "denied", "moved" })
        {
            mode = scenario;
            calls.Clear();
            using var ping = new LocalDockerInventoryReader(grant.Endpoint, Connect);
            var healthy = await ping.CheckPingAsync(default);
            TestAssert.Assert(healthy == (scenario == "ok" ? true : (bool?)null) &&
                calls.SequenceEqual(["HEAD /_ping"]), "Ping followed a redirect, read inventory or trusted a rejection.");
        }
        using (var ping = new LocalDockerInventoryReader(grant.Endpoint, Connect))
        {
            try
            {
                await ping.CheckPingAsync(new CancellationToken(canceled: true));
                throw new Exception("A cancelled ping was reported.");
            }
            catch (OperationCanceledException) { }
        }
        Console.WriteLine("PASS Docker HEAD /_ping unversioned, isolated, redirects and denial inconclusive, cancellation propagated.");
        foreach (var scenario in new[] { "ok", "wrong", "empty", "denied", "missing" })
        {
            mode = scenario;
            foreach (var resource in targeted)
            {
                calls.Clear();
                using var reader = new LocalDockerInventoryReader(grant.Endpoint, Connect);
                bool? healthy;
                try { healthy = await reader.CheckResourceAsync(resource, default); }
                catch (DockerReadException) when (scenario is "denied" or "missing") { healthy = null; }
                TestAssert.Assert(healthy == (scenario == "ok" ? true : (bool?)null) &&
                    calls.SequenceEqual(["GET /v1.47/" + resource.Path]), "Unverified targeted result or extra read.");
            }
        }
        mode = "stall";
        foreach (var resource in targeted)
        {
            using var reader = new LocalDockerInventoryReader(grant.Endpoint, Connect);
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(120));
            try { await reader.CheckResourceAsync(resource, stop.Token); throw new Exception("Cancellation swallowed."); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        Console.WriteLine("PASS targeted Docker reads, exact paths, mismatches, denial, missing resources and caller cancellation.");
        var logs = DockerResourceProbe.ContainerLogs(targetId)!;
        TestAssert.Assert(logs.Path == $"containers/{targetId}/logs?stdout=true&stderr=true&follow=false&tail=0",
            "Log health checks must never follow or request any lines.");
        foreach (var scenario in new[] { "raw", "chunked", "redirect", "encoded", "nonempty", "body-stall" })
        {
            mode = scenario;
            calls.Clear();
            using var reader = new LocalDockerInventoryReader(grant.Endpoint, Connect, localProbe: true);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                var result = await reader.CheckResourceAsync(logs, deadline.Token);
                TestAssert.Assert(scenario != "body-stall" &&
                    result == (scenario is "raw" or "chunked" ? true : (bool?)null), "Invalid empty log response.");
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && scenario == "body-stall") { }
            TestAssert.Assert(calls.SequenceEqual(["GET /v1.47/" + logs.Path]), "Log probe followed a redirect or read another resource.");
        }
        Console.WriteLine("PASS Docker zero-line log probe, finite streams only, unexpected bytes refused, cancellation propagated.");
        mode = "body-stall";
        calls.Clear();
        using (var reader = new LocalDockerInventoryReader(grant.Endpoint, Connect, localProbe: true))
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(24)))
        {
            TestAssert.Assert(await reader.CheckResourceAsync(logs, deadline.Token) == false &&
                calls.SequenceEqual(["GET /v1.47/" + logs.Path]), "A stalled log body must time out after valid headers.");
        }
        Console.WriteLine("PASS Docker zero-line log probe timed out on unfinished body after successful headers.");
        var before = connections;
        TestAssert.Assert((await Read("disconnect")) is { Summary.Outcome: ObservationOutcome.Unavailable, Items.Count: 0 } &&
            connections == before + 1 && calls.Count == 1, "Connection replaced during inventory");
        Console.WriteLine("PASS Docker local Engine wire, fixed connection, warning, redirect and duplicate rejection.");

        foreach (var (kind, route) in new[]
        {
            (EngineResourceKind.Container, "containers/json?all=1"),
            (EngineResourceKind.Image, "images/json?all=1"),
            (EngineResourceKind.Network, "networks"),
            (EngineResourceKind.Volume, "volumes")
        })
        {
            mode = "ok";
            calls.Clear();
            using var isolated = new LocalDockerInventoryReader(grant.Endpoint, Connect);
            TestAssert.Assert(await isolated.CheckListAsync(kind, default) == true &&
                calls.SequenceEqual(["GET /v1.47/" + route]), "Unexpected list request for " + kind);
        }
        foreach (var (kind, scenario) in new[]
        {
            (EngineResourceKind.Container, "duplicates"), (EngineResourceKind.Volume, "warnings"),
            (EngineResourceKind.Container, "summary-mode"), (EngineResourceKind.Container, "summary-stopped"),
            (EngineResourceKind.Container, "summary-network"), (EngineResourceKind.Container, "summary-endpoint"),
            (EngineResourceKind.Container, "detail-empty")
        })
        {
            mode = scenario;
            calls.Clear();
            using var isolated = new LocalDockerInventoryReader(grant.Endpoint, Connect);
            try { await isolated.CheckListAsync(kind, default); throw new Exception("Invalid list accepted."); }
            catch (Exception e) when (e is DockerReadException or IOException or JsonException) { }
            TestAssert.Assert(calls.Count == 1, "Unexpected retry after malformed response.");
        }
        mode = "summary-attached";
        calls.Clear();
        using (var isolated = new LocalDockerInventoryReader(grant.Endpoint, Connect))
            TestAssert.Assert(await isolated.CheckListAsync(EngineResourceKind.Container, default) == true &&
                calls.SequenceEqual(["GET /v1.47/containers/json?all=1"]), "List probe inspected a container.");
        TestAssert.Assert(await Probe("summary-attached") == true && calls.SequenceEqual(expectedRequests),
            "Background inventory fetched extra data or lost a valid summary.");
        TestAssert.Assert((await Read("summary-attached")).Summary.Outcome == ObservationOutcome.Complete &&
            calls.Count == 7 && calls[2] == $"GET /v1.47/containers/{container.Id}/json",
            "Interactive observation trusted summary port evidence.");
        Console.WriteLine("PASS Docker attached summary accepted by one and six GET health probes, interactive inventory still requires inspect.");
        Console.WriteLine("PASS four independent Docker lists each use a single GET and reject duplicates or volume warnings.");

        mode = "partial";
        calls.Clear();
        using (var networkReader = new LocalDockerInventoryReader(grant.Endpoint, Connect))
        {
            var blocked = networkReader.CheckListAsync(EngineResourceKind.Network, default);
            await stalledList.Task.WaitAsync(TimeSpan.FromSeconds(5));
            foreach (var kind in new[] { EngineResourceKind.Container, EngineResourceKind.Image, EngineResourceKind.Volume })
            {
                using var independent = new LocalDockerInventoryReader(grant.Endpoint, Connect);
                TestAssert.Assert(await independent.CheckListAsync(kind, default) == true && !blocked.IsCompleted,
                    "Blocked network list interfered with " + kind);
            }
            TestAssert.Assert(await blocked.WaitAsync(TimeSpan.FromSeconds(25)) == false && calls.Count == 4,
                "Independent list failed to detect a stalled body.");
        }
        Console.WriteLine("PASS stalled Docker network list timed out while containers, images and volumes completed independently.");

        async Task<bool?> Probe(string scenario)
        {
            mode = scenario;
            calls.Clear();
            using var reader = new LocalDockerInventoryReader(grant.Endpoint, Connect);
            return await reader.CheckInventoryAsync(default);
        }
        foreach (var scenario in new[] { "list-error", "info-error", "large" })
        {
            try
            {
                var result = await Probe(scenario);
                throw new Exception($"Unexpected availability result {result} for {scenario} headers with a stalled body.");
            }
            catch (DockerReadException e) when (e.ProblemCode ==
                (scenario == "large" ? "docker.connection_failed" : "docker.read_failed")) { }
        }
        mode = "partial";
        using (var cancelled = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
        using (var reader = new LocalDockerInventoryReader(grant.Endpoint, Connect))
        {
            try
            {
                await reader.CheckInventoryAsync(cancelled.Token);
                throw new Exception("Cancelled response changed availability.");
            }
            catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
        }
        Console.WriteLine("PASS Docker error headers, oversized declarations and cancellation cannot establish a timeout.");
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        TestAssert.Assert(await Probe("partial").WaitAsync(TimeSpan.FromSeconds(30)) == false &&
            elapsed.Elapsed >= TimeSpan.FromSeconds(14), "A stalled HTTP 200 body escaped the read deadline.");
        Console.WriteLine("PASS Docker HTTP 200 stalled body reached the inventory timeout.");
        before = connections;
        TestAssert.Assert(await Probe("ok") == true && connections == before + 1 &&
            calls.SequenceEqual(["GET /v1.47/info", "GET /v1.47/containers/json?all=1", "GET /v1.47/images/json?all=1",
                "GET /v1.47/networks", "GET /v1.47/volumes", "GET /v1.47/info"]), "Incomplete unattended inventory.");
        for (var cutoff = 1; cutoff <= 5; cutoff++)
        {
            calls.Clear();
            var approvals = 0;
            using var reader = new LocalDockerInventoryReader(grant.Endpoint, Connect);
            TestAssert.Assert(await reader.CheckInventoryAsync(default, _ => Task.FromResult(++approvals < cutoff)) == null
                && calls.Count == cutoff && approvals == cutoff, "A follow-up request crossed the standby handoff.");
        }
        Console.WriteLine("PASS Docker handoff stopped all five follow-up requests at their individual boundaries.");
        TestAssert.Assert(await Probe("restart") == null, "Changed identity established a healthy baseline.");
        foreach (var scenario in malformed.Concat(["warnings", "duplicates", "redirect", "disconnect", "duplicate",
                     "summary-mode", "summary-stopped", "summary-network", "summary-endpoint", "detail-empty"]))
        {
            try { await Probe(scenario); throw new Exception("Unverified inventory accepted: " + scenario); }
            catch (Exception error) when (error is DockerReadException or IOException or JsonException) { }
        }
        Console.WriteLine("PASS Docker inventory, catalog and unattended probes rejected duplicate ports, invalid addresses and missing network driver or scope.");
        Console.WriteLine("PASS Docker background read requires four complete lists and matching engine identity.");
    }
}

using RelaxKonOS.ServerModule.Docker.Contracts;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.UserExecution;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.ImageMirrors;

internal static class DockerResourceChecks
{
    private static void VerifyNetwork(string id)
    {
        var change = new DockerNetworkRemoval(id, "standalone", "bridge", "local");
        TestAssert.Assert(NetworkSnapshot.Valid(change) && !NetworkSnapshot.Valid(change with { NetworkId = id[..12] }) &&
            !NetworkSnapshot.Valid(change with { Name = "bridge" }) && !NetworkSnapshot.Valid(change with { Scope = "swarm" }),
            "Only a full standalone local network identity can be reviewed.");
        NetworkSnapshot Read(object endpoints, object labels, object[] containers) => LocalDockerInventoryReader.ReadNetwork(
            "engine", id, System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                Id = id, Name = change.Name, change.Driver, change.Scope, Containers = endpoints,
                Ingress = false, ConfigOnly = false, Labels = labels
            }), System.Text.Json.JsonSerializer.SerializeToElement(containers));
        var before = Read(new { }, new { }, []);
        TestAssert.Assert(before.Matches(change) && !before.Matches(change with { Name = "another" }) &&
            before != Read(new { }, new { purpose = "changed" }, []) &&
            before.DispatchPhase(change, System.Net.HttpStatusCode.NoContent, null) == "verified" &&
            before.DispatchPhase(change, System.Net.HttpStatusCode.NoContent, before) == "reconcile" &&
            before.DispatchPhase(change, System.Net.HttpStatusCode.NotFound, null) == "reconcile",
            "Network completion requires an acknowledgement and authoritative absence.");
        void Reject(Func<NetworkSnapshot> attempt, string code = "docker.resources.facts_changed")
        {
            try { attempt(); }
            catch (DockerReadException ex) when (ex.ProblemCode == code) { return; }
            throw new InvalidDataException("Unexpected network removal admission.");
        }
        Reject(() => Read(new { endpoint = new { } }, new { }, []));
        foreach (var label in new[] { "Com.Docker.Compose.Network", "RELAXKONOS.owner" })
            Reject(() => Read(new { }, new Dictionary<string,string> { [label] = "external" }, []),
                DockerApplicationResourcePolicy.ManagedResource);
        foreach (var mode in new[] { id, change.Name, id[..12], "default" })
            Reject(() => Read(new { }, new { }, [new
            {
                State = "exited", HostConfig = new { NetworkMode = mode },
                NetworkSettings = new { Networks = mode == "default" ? (object)new { other = new { NetworkID = id } } : new { } }
            }]));
    }

    private static void VerifyImageRemoval()
    {
        var id = "sha256:" + new string('a', 64);
        var removal = new DockerImageRemoval(id, "sample:stable");
        ImageSnapshot Inspect(string[] tags, object labels, params object[] users) =>
            LocalDockerInventoryReader.InspectImageRemoval("engine", removal, JsonSerializer.SerializeToElement(new
            {
                Id = id, RepoTags = tags, RepoDigests = System.Array.Empty<string>(), Config = new { Labels = labels }
            }), JsonSerializer.SerializeToElement(users));

        var original = Inspect([removal.Reference], new { });
        TestAssert.Assert(original.Matches(removal) && !original.Matches(removal with { Reference = "sample:other" }) &&
            !ImageSnapshot.Valid(removal with { ImageId = id[7..] }) && !ImageSnapshot.Valid(removal with { ImageId = id.ToUpperInvariant() }) &&
            original.Verified(removal, null) && !original.Verified(removal, original),
            "Image deletion binds the full digest and the reviewed display name and requires absence.");
        void Reject(Func<ImageSnapshot> attempt)
        {
            try { attempt(); }
            catch (DockerReadException) { return; }
            throw new InvalidDataException("Unexpected image reference or owner admitted.");
        }
        Reject(() => Inspect([removal.Reference, "sample:other"], new { }));
        Reject(() => Inspect(["sample:other"], new { }));
        Reject(() => Inspect([removal.Reference], new Dictionary<string, string> { ["Com.Docker.Compose.Project"] = "owner" }));
        foreach (var target in new[] { id, id[7..], "unknown" })
            Reject(() => Inspect([removal.Reference], new { }, new { ImageID = target, State = "exited" }));
    }

    private static void VerifyVolumes()
    {
        var remove = new DockerVolumeChange("ordinary", "local", "remove");
        var create = remove with { Action = "create" };
        VolumeSnapshot Read(object labels, object? options = null, params object[] users) =>
            LocalDockerInventoryReader.ReadVolume("engine", remove, JsonSerializer.SerializeToElement(new
            {
                remove.Name, remove.Driver, Scope = "local", Mountpoint = "/private", CreatedAt = "2026-01-01T00:00:00Z",
                Labels = labels, Options = options
            }), JsonSerializer.SerializeToElement(users));
        var labelled = create with { Labels = ["env=测试", "role=db=primary"] };
        TestAssert.Assert(VolumeSnapshot.Valid(labelled) && labelled.Matches(labelled with { Labels = [.. labelled.Labels!] }) &&
            !create.Matches(labelled) && !VolumeSnapshot.Valid(remove with { Labels = labelled.Labels }) &&
            !VolumeSnapshot.Valid(create with { Labels = ["env=a", "ENV=b"] }) &&
            !VolumeSnapshot.Valid(create with { Labels = ["io.RelaxKonOS.volume-instance=override"] }) &&
            !VolumeSnapshot.Valid(create with { Labels = ["com.Docker.compose.volume=foo"] }),
            "Reviewed creation binds user labels and excludes reserved and duplicate keys.");
        var policy = new Microsoft.Extensions.Configuration.ConfigurationManager
        {
            ["Docker:StandaloneVolumeDrivers:0"] = "approved:latest"
        };
        var remote = remove with { Driver = "approved:latest" };
        TestAssert.Assert(VolumeSnapshot.Permitted(create, policy) && VolumeSnapshot.Permitted(remote, policy) &&
            !VolumeSnapshot.Permitted(remote with { Driver = "external" }, policy) &&
            !VolumeSnapshot.Permitted(remote with { Driver = "Approved:latest" }, policy) &&
            !new[] { "LOCAL", "local:latest", "../remote", "a/b", "a:", ":tag", "a:b:c", " ", "driver\n" }
                .Any(DockerVolumeChange.ValidDriver), "Plugin drivers require a safe exact host grant.");
        var free = new VolumeSnapshot(create.Name, create.Name, true, "revision");
        var filled = Read(new { purpose = "original" });
        var proof = new DockerChangeRecord<DockerVolumeChange, VolumeSnapshot>(
            Guid.NewGuid(), "owner", "target", "request", free, create, DateTimeOffset.UtcNow, "acknowledged", null, filled.Id);
        TestAssert.Assert(free.Matches(create) && !free.Matches(remove) && filled.Matches(remove) &&
            VolumeSnapshot.Valid(create with { Driver = "external" }) && !VolumeSnapshot.Valid(create with { Name = "../bad" }) &&
            !VolumeSnapshot.Valid(remove with { Action = "force" }) && proof.CanVerify(filled) &&
            !proof.CanVerify(Read(new { purpose = "replacement" })) && !(proof with { CreatedId = null }).CanVerify(filled) &&
            (proof with { Before = filled, Change = remove, CreatedId = null }).CanVerify(free),
            "Volume creation requires an acknowledged matching identity, removal requires confirmed absence.");
        void Block(Func<VolumeSnapshot> attempt)
        {
            try { attempt(); }
            catch (DockerReadException) { return; }
            throw new InvalidDataException("Admitted an owned, mounted or mismatched volume.");
        }
        VolumeSnapshot Plugin(string driver, string scope, string created, int status) =>
            LocalDockerInventoryReader.ReadVolume("engine", remote, JsonSerializer.SerializeToElement(new
            {
                remote.Name, Driver = driver, Scope = scope, Mountpoint = "/driver/path", CreatedAt = created,
                Labels = new { }, Options = new { }, Status = new { slots = status }
            }), JsonSerializer.SerializeToElement(System.Array.Empty<object>()));
        const string time = "2026-01-01T00:00:00Z";
        var global = Plugin(remote.Driver, "global", time, 1);
        TestAssert.Assert(global.Matches(remote) && global == Plugin(remote.Driver, "global", time, 2) &&
            global != Plugin(remote.Driver, "local", time, 1) &&
            global != Plugin(remote.Driver, "global", "2026-01-01T00:00:01Z", 1),
            "Plugin volume identity must track scope and creation, excluding volatile status.");
        Block(() => Plugin("other", "global", time, 1));
        Block(() => Plugin(remote.Driver, "unknown", time, 1));
        Block(() => Plugin(remote.Driver, "global", "0001-01-01T00:00:00Z", 1));
        Block(() => Read(new { }, new { type = "nfs" }));
        foreach (var key in new[] { "RELAXKONOS.owner", "Com.Docker.Compose.Volume" })
            Block(() => Read(new Dictionary<string, string> { [key] = "external" }));
        foreach (var state in new[] { "running", "exited", "created" })
            Block(() => Read(new { }, null, new { State = state, Mounts = new[] { new { Type = "volume", remove.Name } } }));
    }

    private static void VerifyDeploymentBuild()
    {
        var root = Directory.CreateTempSubdirectory("rk-deployment-build-");
        try { VerifyContext(root); }
        finally { root.Delete(recursive: true); }
    }

    private static void VerifyContext(DirectoryInfo root)
    {
        var application = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var build = new DeploymentImageBuild(root.FullName, application, operation, "local:demo");
        var engine = new DockerCliEngineService(new() { DeploymentBuildRoot = root.FullName },
            new DisabledDockerProxyResolver(), Microsoft.Extensions.Logging.Abstractions.NullLogger<DockerCliEngineService>.Instance);
        TestAssert.Assert(!engine.IsDeploymentContext(build) && build.ContextDirectory ==
            Path.Combine(root.FullName, $"{application:N}-{operation:N}"), "Build directory was not scoped to the deployment.");
        Directory.CreateDirectory(build.ContextDirectory);
        TestAssert.Assert(!engine.IsDeploymentContext(build), "Accepted an incomplete context.");
        File.WriteAllText(Path.Combine(build.ContextDirectory, "Dockerfile"), "FROM scratch");
        TestAssert.Assert(engine.IsDeploymentContext(build), "Rejected the generated deployment context.");
        var nested = new DeploymentImageBuild(build.ContextDirectory, application, operation, "local:demo");
        Directory.CreateDirectory(nested.ContextDirectory);
        File.WriteAllText(Path.Combine(nested.ContextDirectory, "Dockerfile"), "FROM scratch");
        TestAssert.Assert(!engine.IsDeploymentContext(nested), "Admitted an arbitrary nested source directory.");
    }

    internal static async Task RunAsync()
    {
        if (OperatingSystem.IsWindows()) await DockerWindowsPeerChecks.RunAsync();
        VerifyDeploymentBuild();
        VerifyVolumes();
        VerifyImageRemoval();
        DockerCreationChecks.Run();
        DockerImportChecks.Run();
        await DockerPullChecks.RunAsync();
        var id = new string('a', 64);
        var beforeRename = new ContainerSnapshot(id, "first", "running", "started", "revision");
        var rename = new DockerContainerChange(id, "first", "running", "rename", "occupied");
        const System.Net.HttpStatusCode conflict = System.Net.HttpStatusCode.Conflict;
        TestAssert.Assert(beforeRename.DispatchPhase(rename, conflict, beforeRename) == "refused" &&
            beforeRename.DispatchPhase(rename, conflict, beforeRename with { Revision = "changed" }) == "reconcile" &&
            beforeRename.DispatchPhase(rename, conflict, null) == "reconcile" &&
            beforeRename.DispatchPhase(rename with { Action = "stop", NewName = null }, conflict, beforeRename) == "reconcile" &&
            beforeRename.DispatchPhase(rename, System.Net.HttpStatusCode.InternalServerError, beforeRename) == "reconcile" &&
            beforeRename.DispatchPhase(rename, System.Net.HttpStatusCode.NoContent, beforeRename) == "reconcile" &&
            beforeRename.DispatchPhase(rename, System.Net.HttpStatusCode.NoContent, beforeRename with { Name = "occupied" }) == "verified",
            "Only a confirmed rename collision can release an unchanged target after an Engine conflict.");
        var interrupted = new DockerChangeRecord<DockerContainerChange, ContainerSnapshot>(Guid.NewGuid(), "owner", "target", "request",
            beforeRename, rename, DateTimeOffset.UtcNow, "dispatching", null);
        var acknowledged = interrupted with { Phase = "acknowledged" };
        var renamed = beforeRename with { Name = "occupied" };
        var acceptedFacts = DockerResolutionEndpoints.Describe(interrupted, renamed);
        TestAssert.Assert(acceptedFacts is { Effect: "expected", Action: "rename", ObservedName: "occupied", ObservedState: "running" } &&
            acceptedFacts.Target.OperationId == interrupted.OperationId && acceptedFacts.ObservedId == id &&
            DockerResolutionEndpoints.Describe(interrupted, beforeRename) == null &&
            DockerResolutionEndpoints.Describe(interrupted, null) == null &&
            DockerResolutionEndpoints.Describe(acknowledged, renamed) == null &&
            DockerResolutionEndpoints.Describe(interrupted with { Phase = "reconcile" }, renamed) == acceptedFacts,
            "Only an unconfirmed operation with the reviewed effect can be closed manually.");
        TestAssert.Assert(DockerResolutionEndpoints.Describe(interrupted, beforeRename, true) is { Effect: "unchanged" } &&
            DockerResolutionEndpoints.Describe(interrupted, null, true) is { Effect: "diverged", ObservedState: "absent", ObservedId: null } &&
            DockerResolutionEndpoints.Describe(interrupted, beforeRename with { Name = "other", Revision = "new" }, true)
                is { Effect: "diverged", ObservedName: "other" } &&
            DockerResolutionEndpoints.Describe(acknowledged, beforeRename, true) == null &&
            DockerResolutionEndpoints.Describe(interrupted, renamed, true) == acceptedFacts,
            "Only an unconfirmed record can accept a divergent observation after daemon turnover.");
        var resolved = interrupted with { Phase = "resolved", Finished = DateTimeOffset.UtcNow, Resolution = acceptedFacts };
        TestAssert.Assert(!resolved.Pending && !resolved.CanVerify(renamed) &&
            resolved.Receipt is { Phase: "resolved", Success: false, ProblemCode: "docker.current_state_accepted" } &&
            DockerResolutionEndpoints.Describe(resolved, renamed) == null,
            "Manual acceptance must release the reservation without claiming an Engine acknowledgement.");
        TestAssert.Assert(!interrupted.CanVerify(renamed) &&
            !(interrupted with { Phase = "reconcile" }).CanVerify(renamed) &&
            acknowledged is { Pending: true, Receipt: { Phase: "reconcile", Success: false } } &&
            acknowledged.CanVerify(renamed) && !acknowledged.CanVerify(renamed with { Started = "other" }) &&
            !acknowledged.CanVerify(beforeRename) && !acknowledged.CanVerify(null),
            "Recovery requires a durable Engine acknowledgement and matching native postcondition.");
        VerifyNetwork(id);
        var creation = new DockerNetworkCreateRequest("demo", "bridge");
        var slot = new NetworkCreationSnapshot("demo", "demo", "bridge", true, "rev");
        var created = slot with { Id = id, Vacant = false };
        var proof = new DockerChangeRecord<DockerNetworkCreateRequest, NetworkCreationSnapshot>(
            Guid.NewGuid(), "owner", "target", "request", slot, creation, DateTimeOffset.UtcNow, "acknowledged", null, id);
        TestAssert.Assert(NetworkCreationSnapshot.Valid(creation) &&
            !NetworkCreationSnapshot.Valid(creation with { Name = "RELAXKONOS-CA-test" }) &&
            !NetworkCreationSnapshot.Valid(creation with { Driver = "unknown" }) &&
            !NetworkCreationSnapshot.Valid(creation with { Name = "bridge" }) &&
            !created.Matches(creation) && slot.Matches(creation) && proof.CanVerify(created) &&
            !(proof with { Phase = "dispatching" }).CanVerify(created) &&
            !(proof with { CreatedId = null }).CanVerify(created) &&
            !proof.CanVerify(created with { Id = new string('f', 64) }) &&
            !proof.CanVerify(created with { Driver = "overlay" }) && !proof.CanVerify(slot),
            "Network creation requires a vacant name and a matching Engine-assigned ID after acknowledgement.");
        var imageId = "sha256:" + new string('a', 64);
        TestAssert.Assert(DockerImageRemoval.FullId(imageId) && !DockerImageRemoval.FullId("sha256:" + new string('a', 63))
            && !DockerImageRemoval.FullId("sha256:" + new string('z', 64)) && !DockerImageRemoval.FullId("--force"), "Full image IDs must validate as current Engine identities.");
        TestAssert.Assert(DockerCliEngineService.ParseTable("", 3).Count == 0 && DockerCliEngineService.ParseTable("data\tlocal\t\n", 3)[0].Length == 3,
            "Only a successful explicit empty table or complete rows may be read as facts.");
        foreach (var row in new[] { "data", "\tlocal\t/path", "data\tlocal\t/path\textra" })
        {
            var refused = false;
            try { DockerCliEngineService.ParseTable(row, 3); } catch (DockerReadException) { refused = true; }
            TestAssert.Assert(refused, "Malformed resource table became partial facts.");
        }
        foreach (var payload in new[] { "{}", "{\"Labels\":[]}", "{\"Labels\":{\"owner\":42}}" })
        {
            using var invalid = JsonDocument.Parse(payload); var refused = false;
            try { DockerCliEngineService.ReadLabels(invalid.RootElement); } catch (DockerReadException) { refused = true; }
            TestAssert.Assert(refused, "Missing or malformed ownership labels became an unowned resource.");
        }
        using (var empty = JsonDocument.Parse("{\"Labels\":null}")) TestAssert.Assert(DockerCliEngineService.ReadLabels(empty.RootElement).Count == 0, "Actual null Docker labels represent an empty map.");
        var logs = DockerCliEngineService.ContainerLogs("2026-09-30T00:00:01.000000000Z stdout\n", "2026-09-30T00:00:02.000000000Z stderr\n", 200);
        TestAssert.Assert(logs.Lines.Count == 2 && logs.Lines[1].EndsWith("stderr") && !logs.Truncated, "Container stderr logs must not disappear from a successful read.");
        var bounded = DockerCliEngineService.ContainerLogs("2026-09-30T00:00:01.000000000Z old\n", "2026-09-30T00:00:02.000000000Z " + new string('x', 600), 1);
        TestAssert.Assert(bounded.Lines.Count == 1 && bounded.Lines[0].Length == 512 && bounded.Truncated, "Container log tails and line lengths must be bounded with an explicit truncation flag.");
        var labels = new Dictionary<string, string> { ["com.docker.compose.project"] = "stack" };
        var networkJson = JsonSerializer.Serialize(new DockerNetworkDetailsDto("abc123", "custom", "bridge", "local", [], labels), RelaxKonOsJsonOptions.Default);
        using (var json = JsonDocument.Parse(networkJson))
            TestAssert.Assert(json.RootElement.GetProperty("labels").GetProperty("com.docker.compose.project").GetString() == "stack", "Network details lost ownership labels.");
        // This guaranteed-missing executable makes every CLI operation safe on a developer host.
        var missing = Path.Combine(Path.GetTempPath(), $"missing-docker-{Guid.NewGuid():N}.exe");
        var engine = new DockerCliEngineService(new DockerCliEngineOptions { ExecutablePath = missing }, new DisabledDockerProxyResolver(), NullLogger<DockerCliEngineService>.Instance);
        var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
        var users = new InMemoryUserRepository();
        var user = users.Add(new() { Id = Guid.NewGuid(), SecurityVersion = 1 });
        var workspace = Guid.NewGuid();
        var device = Guid.NewGuid();
        var login = Guid.NewGuid();
        builder.Services.AddSingleton<IUserRepository>(users);
        ObservationAuthorizationChecks.RegisterLogin(builder.Services, user.Id, workspace, device, login);
        builder.Services.AddSingleton<SessionValidityService>();
        builder.Services.AddSingleton<IUserExecutionContextResolver>(new EditorHttpChecks.CurrentUser(user.Id));
        builder.Services.AddScoped<ObservationScopeFactory>();
        builder.Services.AddScoped(DockerEndpointReader.Local);
        builder.Services.AddSingleton<IDockerEngineService>(engine);
        builder.Services.AddSingleton<IServerModeResolver, ProgressTestMode>();
        builder.Services.AddSingleton<IDockerImageMirrorResolver>(new DockerImageMirrorResolver(new InMemoryImageMirrorRepository()));
        builder.Services.AddSingleton<IDockerEngineControlService>(_ => throw new NotSupportedException("Resource-only fixture"));
        builder.Services.AddSingleton<IDockerComposeService>(_ => throw new NotSupportedException("Resource-only fixture"));
        builder.Services.AddSingleton<DockerStackOperationCoordinator>(_ => throw new NotSupportedException("Resource-only fixture"));
        builder.Services.AddAuthentication("test").AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { }); builder.Services.AddAuthorization(options => RelaxKonOS.Server.Startup.AuthenticationServiceRegistration.AddWorkspacePolicies(options, (_, _) => true));
        await using var app = builder.Build(); app.UseRouting();
        app.Use((context, next) =>
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim("sub", user.Id.ToString()), new Claim("role", "controller"),
                new Claim("workspace_id", workspace.ToString()), new Claim("device_id", device.ToString()),
                new Claim("security_version", "1"), new Claim("sid", login.ToString()),
                new Claim("amr", "system"), new Claim("auth_time", "1")], "Fixture"));
            return next(context);
        });
        app.UseAuthorization(); app.MapDockerEndpoints(); await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            foreach (var path in new[] { "containers", "images", "networks", "volumes" })
            {
                using var retired = await client.GetAsync("/api/v1.0/docker/" + path);
                TestAssert.Assert(retired.StatusCode == HttpStatusCode.NotFound, "Retired Docker list exposed: " + path);
            }
            var statsPath = "containers/" + new string('a', 64) + "/stats";
            {
                using var response = await client.GetAsync("/api/v1.0/docker/" + statsPath);
                TestAssert.Assert(response.StatusCode == HttpStatusCode.ServiceUnavailable && (await response.Content.ReadAsStringAsync()).Contains("docker.not_installed"),
                    "Failed resource reads must return 503, never a successful empty collection.");
            }
            using var status = await client.GetAsync(DockerApiRoutes.Status);
            TestAssert.Assert(status.IsSuccessStatusCode && status.Headers.CacheControl?.NoStore == true &&
                (await status.Content.ReadFromJsonAsync<DockerStatusDto>())?.IsAvailable == false,
                "An absent daemon should still present an unavailable status.");
            user.SecurityVersion++;
            users.Update(user);
            foreach (var route in new[] { "status", statsPath, "networks/id", "volumes/name", "containers/id", "containers/id/logs" })
            {
                using var denied = await client.GetAsync("/api/v1.0/docker/" + route);
                TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden, "Revoked identity retained " + route);
            }
            Console.WriteLine("PASS Docker direct status, details, logs and stats reject revoked identity.");
            using var deletedVolume = await client.DeleteAsync("/api/v1.0/docker/volumes/data?confirmed=true");
            using var createdVolume = await client.PostAsJsonAsync("/api/v1.0/docker/volumes", new { name = "demo" });
            TestAssert.Assert(deletedVolume.StatusCode == HttpStatusCode.MethodNotAllowed &&
                createdVolume.StatusCode == HttpStatusCode.NotFound, "Legacy direct volume writes are retired.");
            using var directPull = await client.PostAsJsonAsync("/api/v1.0/docker/images/pull", new { imageReference = "demo" });
            TestAssert.Assert(directPull.StatusCode == HttpStatusCode.NotFound, "Direct image pull must be retired.");
            using var deletedImage = await client.DeleteAsync("/api/v1.0/docker/images/" + Uri.EscapeDataString(imageId));
            TestAssert.Assert(deletedImage.StatusCode == HttpStatusCode.NotFound, "The direct image delete route must be retired.");
        }
        finally { await app.StopAsync(); }
        Console.WriteLine("Docker resource HTTP, failed-read protection, full image identity and network ownership checks passed.");
    }
}

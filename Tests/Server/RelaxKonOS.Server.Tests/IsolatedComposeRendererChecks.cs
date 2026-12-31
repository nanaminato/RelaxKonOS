using System.Text;
using System.Text.Json;
using RelaxKonOS.Server.Docker;

internal static class IsolatedComposeRendererChecks
{
    internal static async Task PublishAsync(string project, string executable, string pin)
    {
        var root = Environment.GetEnvironmentVariable("MB03_ROOT");
        if (!OperatingSystem.IsLinux() || root is null || !File.Exists(Path.Combine(root, "private-engine"))
            || !System.Text.RegularExpressions.Regex.IsMatch(project, @"\Arkisolated[a-f0-9]{32}\z")
            || Environment.GetEnvironmentVariable("DOCKER_HOST") != "unix:///var/run/docker.sock")
            throw new ArgumentException();
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = budget.Token;
        var scope = new RelaxKonOS.Server.Observations.ObservationScope(Environment.MachineName, Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), "docker", RelaxKonOS.Server.Observations.ObservationPolicy.Docker, null);
        var engine = new DockerCliEngineService(new(), new DisabledDockerProxyResolver(), NullLogger<DockerCliEngineService>.Instance);
        var grant = await LocalDockerInventoryReader.AuthorizeAsync(engine, scope, null, ct)
            ?? throw new Exception("Missing local Engine");
        var renderer = new IsolatedComposeRenderer(executable, pin);
        ComposeSourceInput[] inputs = [
            new("compose.yml", false, """
                services:
                  web:
                    image: mb03-isolated:live
                    environment:
                      SOURCE: ${RK_FIXTURE}
                      LEVEL: ${SHLVL}
                """u8.ToArray()),
            new("values.env", true, "RK_FIXTURE=selected\nSHLVL=explicit"u8.ToArray())];
        var launches = 0;
        Task BeforeLaunch(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ++launches;
            return Task.CompletedTask;
        }
        VerifiedComposeCandidate candidate;
        using (RelaxKonOS.Server.Storage.LocalEngineWrites.TryBuild() ?? throw new Exception("Git slot unavailable"))
        {
            var overlays = Enumerable.Range(0, 30).Select(i => new ComposeSourceInput($"layer{i}.yaml",
                false, "services: {web: {image: 'mb03-isolated:live'}}"u8.ToArray()));
            var many = await renderer.RenderAsync(project, [inputs[0], .. overlays, inputs[1]], [], ct);
            var preview = await renderer.RenderAsync(project, inputs, [], ct);
            TestAssert.Assert(!many.HasWarnings && many.Json.Span.SequenceEqual(preview.Json.Span),
                "32 sealed inputs changed the resolved configuration");
            Console.WriteLine("PASS 32 anonymous Compose inputs match the two-file preview");
            using var parsed = JsonDocument.Parse(preview.Json);
            var services = parsed.RootElement.GetProperty("services");
            var env = services.GetProperty("web").GetProperty("environment");
            TestAssert.Assert(!preview.HasWarnings && env.GetProperty("SOURCE").GetString() == "selected"
                && env.GetProperty("LEVEL").GetString() == "explicit", "Ambient inputs entered preview");
            candidate = new(project, new(root, [], inputs, "fixture"), "fixture", DateTimeOffset.UtcNow.AddMinutes(2),
                [], "fixture", preview.Version, ComposeVolumePlan.Parse(project, parsed.RootElement, services));
            try { await renderer.PublishAsync(grant, candidate, BeforeLaunch, ct); throw new Exception("Git bypassed"); }
            catch (DockerReadException e) when (e.ProblemCode == "docker.engine_busy") { }
            TestAssert.Assert(launches == 0, "Dispatch was recorded before admission");
        }
        var ids = await renderer.PublishAsync(grant, candidate, BeforeLaunch, ct);
        TestAssert.Assert(launches == 1 && ids.Count == 1, "Unexpected Compose dispatch or member count");
        TestAssert.Assert(!Directory.EnumerateDirectories(Path.GetTempPath(), "rk-compose-*").Any(),
            "Successful publish did not remove staged inputs");
        await File.WriteAllTextAsync(Path.Combine(root, project + ".id"), ids.Single(), ct);
        Console.WriteLine("PASS pinned Compose preview during Git, blocked before dispatch, one up and full-ID ps with workspace cleanup");
    }

    internal static async Task RunAsync(string executable)
    {
        var pin = OperatingSystem.IsWindows()
            ? WindowsComposeInputChecks.Pin
            : "4c864dd7f879dd40366e087e68a8a02cbcf018be0128867b13369898e67e1532";
        executable = Path.GetFullPath(executable);
        var renderer = new IsolatedComposeRenderer(executable, pin);
        var definition = """
            services:
              api:
                image: api:1
                environment:
                  SAMPLE: ${RK_FIXTURE}
                volumes: ["data:/data:ro"]
                ports: ["18083:8080"]
              job:
                profiles: [batch]
                image: worker:1
            volumes:
              data: {}
            """;
        ComposeSourceInput[] inputs = [
            new("compose.yml", false, Encoding.UTF8.GetBytes(definition)),
            new("override.yml", false, "services: {api: {image: api:2}}"u8.ToArray()),
            new("secret.env", true, "RK_FIXTURE=selected"u8.ToArray())];
        var before = Directory.GetDirectories(Path.GetTempPath(), "rk-compose-*").ToHashSet();
        var original = Environment.GetEnvironmentVariable("RK_FIXTURE");
        try
        {
            Environment.SetEnvironmentVariable("RK_FIXTURE", "inherited");
            var response = await renderer.RenderAsync("team", inputs, ["batch"], default);
            using var config = JsonDocument.Parse(response.Json);
            var services = config.RootElement.GetProperty("services");
            var api = services.GetProperty("api");
            var plan = ComposeVolumePlan.Parse("team", config.RootElement, services);
            TestAssert.Assert(plan.Mounts.Single() == new ComposeVolumeMount("api", new("volume", "team_data", "/data", false)),
                "Rendered read-only volume did not resolve to exact Engine name and mode");
            TestAssert.Assert(!response.HasWarnings && services.TryGetProperty("job", out _) &&
                api.GetProperty("environment").GetProperty("SAMPLE").GetString() == "selected" &&
                api.GetProperty("image").GetString() == "api:2" &&
                api.GetProperty("volumes")[0].GetProperty("read_only").GetBoolean() &&
                api.GetProperty("ports")[0].GetProperty("target").GetInt32() == 8080,
                "Real config lost profile, overlay, volume, port or selected variable");
            var plain = await renderer.RenderAsync("team", inputs, [], default);
            using var filtered = JsonDocument.Parse(plain.Json);
            TestAssert.Assert(!filtered.RootElement.GetProperty("services").TryGetProperty("job", out _),
                "Inactive profile enabled");
            await Reject(new IsolatedComposeRenderer(executable, new string('0', 64)), inputs);
            await Reject(renderer, inputs[..2]);
            await Reject(new IsolatedComposeRenderer(executable, pin, TimeSpan.FromMilliseconds(1)), inputs);
            try
            {
                await renderer.RenderAsync("team", inputs, [], new CancellationToken(true));
                throw new Exception("Cancelled render accepted");
            }
            catch (OperationCanceledException) { }
            if (OperatingSystem.IsWindows()) await WindowsComposeInputChecks.RunAsync(executable, renderer, inputs);
            await DockerObservationChecks.RunAsync(renderer);
            await Reject(renderer, [new("bad", false, "services: {api: {image: app, volumes: [missing:/data]}}"u8.ToArray())]);
            TestAssert.Assert(!Directory.GetDirectories(Path.GetTempPath(), "rk-compose-*").Except(before).Any(),
                "Renderer left temporary files");
            Console.WriteLine($"PASS real Compose {pin} config, explicit env, overlays, profiles, rejected inputs and cleanup.");
        }
        finally { Environment.SetEnvironmentVariable("RK_FIXTURE", original); }

        static async Task Reject(IsolatedComposeRenderer renderer, ComposeSourceInput[] inputs)
        {
            try { await renderer.RenderAsync("team", inputs, [], default); }
            catch (DockerReadException e) when (e.ProblemCode == "docker.render_unverified") { return; }
            throw new Exception("Unverified Compose input accepted");
        }
    }
}

using System.Text;
using System.Text.Json;
using RelaxKonOS.Server.Docker;

internal static class IsolatedComposeRendererChecks
{
    internal static async Task RunAsync(string executable)
    {
        const string pin = "4c864dd7f879dd40366e087e68a8a02cbcf018be0128867b13369898e67e1532";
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
            await DockerObservationChecks.RunAsync(renderer);
            await Reject(renderer, [new("bad", false, "services: {api: {image: app, volumes: [missing:/data]}}"u8.ToArray())]);
            TestAssert.Assert(!Directory.GetDirectories(Path.GetTempPath(), "rk-compose-*").Except(before).Any(),
                "Renderer left temporary files");
            Console.WriteLine("PASS real Compose v2.40.3 config, explicit env, overlays, profiles, rejected inputs and cleanup.");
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

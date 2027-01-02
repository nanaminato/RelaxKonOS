using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.ServerModule.Docker.Contracts;

internal static class WindowsComposeUninstallChecks
{
    internal static async Task RunLocalEngineAsync()
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = budget.Token;
        var root = Directory.CreateTempSubdirectory("rk-compose-live-");
        try
        {
            var project = "probe-" + Guid.NewGuid().ToString("N");
            var folder = root.CreateSubdirectory(project).FullName;
            var source = Path.Combine(folder, "compose.source.yaml");
            var resolved = Path.Combine(folder, "compose.resolved.yaml");
            var receipt = Path.Combine(folder, "compose.receipt");
            var ledger = Path.Combine(root.FullName, DockerComposePaths.LedgerName);
            const string yaml = "services: {}";
            const string empty = """{"entries":[],"audit":[]}""";
            File.WriteAllText(source, yaml);
            File.WriteAllText(resolved, yaml);
            File.WriteAllText(receipt, DockerStackValidation.SourceReceipt(project, yaml, yaml));
            File.WriteAllText(ledger, empty);
            var review = await ComposeUninstallSelection.InspectWindowsAsync(root.FullName, project, ct);
            var selected = ComposeUninstallSelection.Capture(root.FullName, project, "uplan-" + Guid.NewGuid().ToString("N"),
                DateTimeOffset.UtcNow.AddMinutes(5), review.Revision);
            TestAssert.Assert(selected.VerifyEngine(folder, ct), "Local engine did not confirm the initial review.");
            Console.WriteLine("PASS Windows local Docker pipe reviewed temporary Compose source and confirmed engine identity.");
            var started = false;
            var extra = Path.Combine(folder, ".env");
            bool Insert()
            {
                File.WriteAllText(extra, "drift");
                return true;
            }
            TestAssert.Assert(!selected.VerifyEngine(folder, ct, new(Insert, () => true, () => started = true)) &&
                !started && File.ReadAllText(extra) == "drift" && File.ReadAllText(source) == yaml &&
                File.ReadAllText(resolved) == yaml && File.ReadAllText(receipt) == DockerStackValidation.SourceReceipt(project, yaml, yaml),
                "Late change escaped final source verification.");
            Console.WriteLine("PASS Windows local Docker pipe late extra file blocked unlink and preserved the entire set.");
            File.Delete(extra);
            TestAssert.Assert(selected.VerifyEngine(folder, ct, new(() => true, () => true, () => started = true)) &&
                started && !Directory.Exists(folder) && File.ReadAllText(ledger) == empty, "Clean source removal failed.");
            Console.WriteLine("PASS Windows local Docker pipe removed only the temporary Compose project and preserved the ledger.");
        }
        finally { root.Delete(true); }
    }

    internal static async Task RunAsync()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = budget.Token;
        var root = Directory.CreateTempSubdirectory("rk-compose-");
        const string project = "demo";
        var folder = root.CreateSubdirectory(project).FullName;
        var source = Path.Combine(folder, "compose.source.yaml");
        File.WriteAllText(source, "source");
        File.WriteAllText(Path.Combine(folder, "compose.resolved.yaml"), "resolved");
        File.WriteAllText(Path.Combine(folder, "compose.receipt"),
            DockerStackValidation.SourceReceipt(project, "source", "resolved"));
        try
        {
            async Task<DockerProjectImpact> Inspect(string fault, CancellationToken token,
                string? approval = null, ComposeRemovalGate? gate = null)
            {
                var pipe = "rk-compose-reader-" + Guid.NewGuid().ToString("N");
                await using var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                async ValueTask<Stream> Connect(CancellationToken cancellation)
                {
                    var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
                    await client.ConnectAsync(cancellation);
                    return client;
                }
                var requests = new List<string>();
                async Task Serve()
                {
                    await server.WaitForConnectionAsync(token);
                    using var input = new StreamReader(server, Encoding.ASCII, leaveOpen: true);
                    while (await input.ReadLineAsync(token) is { } line)
                    {
                        requests.Add(line);
                        while (await input.ReadLineAsync(token) is { Length: > 0 }) { }
                        var scenario = approval != null && requests.Count <= 8 ? "ok" : fault;
                        string label = "com.docker.compose.project";
                        var owned = new Dictionary<string, string> { [label] = project };
                        var other = new Dictionary<string, string> { [label] = "other" };
                        if (scenario == "config") other[label + ".config_files"] = source.ToUpperInvariant();
                        if (scenario == "working") other[label + ".working_dir"] = root.FullName;
                        var changing = (requests.Count - 1) % 8 >= 4;
                        if (scenario == "relabel" && changing) other[label] = "different";
                        object row = line.Split(' ')[1] switch
                        {
                            "/v1.47/info" => new { ID = scenario == "engine" && changing ? "new" : "before" },
                            "/v1.47/containers/json?all=1" => new[] { new {
                                Id = scenario == "id" && changing ? "new" : "old",
                                Labels = scenario == "container" ? owned : other,
                                Mounts = new[] { new { Type = scenario is "mount" or "guest" ? "bind" : "volume",
                                    Source = scenario == "guest" ? "/host_mnt/c/other" : source } }
                            } },
                            "/v1.47/networks" => new[] { new { Id = "network", Labels = scenario == "network" ? owned : other } },
                            "/v1.47/volumes" => new {
                                Warnings = scenario == "warning" ? new[] { "partial" } : null,
                                Volumes = new[] { new {
                                    CreatedAt = scenario == "recreated" && changing ? "2026-02-01T00:00:00Z" : "2026-01-01T00:00:00Z",
                                    Name = "volume", Driver = scenario == "plugin" ? "remote" : "local",
                                    Labels = scenario == "volume" && changing ? owned : other,
                                    Options = scenario == "device" ? new { device = source } : null
                                } }
                            },
                            _ => throw new Exception("Unexpected engine endpoint.")
                        };
                        var body = JsonSerializer.SerializeToUtf8Bytes(row);
                        await server.WriteAsync(Encoding.ASCII.GetBytes(
                            $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\n\r\n"), token);
                        await server.WriteAsync(body, token);
                    }
                }
                var serving = Serve();
                try
                {
                    using var reader = new LocalDockerInventoryReader(LocalDockerInventoryReader.WindowsEngine, Connect);
                    var impact = approval == null
                        ? await reader.InspectWindowsSourceAsync(folder, token)
                        : await ComposeSourceRemoval.ReviewAsync(root.FullName, project,
                            t => reader.InspectWindowsSourceAsync(folder, t), token, approval, gate);
                    TestAssert.Assert(requests.Count == (approval == null ? 8 : 16) && requests.All(x => x.StartsWith("GET ")),
                        "Missing repeat read or unexpected write.");
                    return impact;
                }
                finally { await serving; }
            }

            var proof = await ComposeSourceRemoval.ReviewAsync(root.FullName, project, t => Inspect("ok", t), ct);
            var approved = false;
            foreach (var scenario in new[] { "container", "network", "volume", "engine", "id", "mount",
                         "working", "config", "guest", "device", "plugin", "warning", "recreated", "relabel" })
            {
                try
                {
                    await ComposeSourceRemoval.ReviewAsync(root.FullName, project, t => Inspect(scenario, t),
                        ct, proof.Revision, new(() => true, () => true, () => approved = true));
                    throw new Exception("Accepted " + scenario);
                }
                catch (DockerReadException) { }
                TestAssert.Assert(!approved && Directory.GetFiles(folder).Length == 3, "Premature source deletion.");
            }
            foreach (var scenario in new[] { "mount", "network", "volume", "engine", "warning" })
            {
                var checkedBatch = false;
                try
                {
                    await Inspect(scenario, ct, proof.Revision,
                        new(() => checkedBatch = true, () => true, () => approved = true));
                    throw new Exception("Accepted late " + scenario);
                }
                catch (DockerReadException) { }
                TestAssert.Assert(checkedBatch && !approved && Directory.GetFiles(folder).Length == 3,
                    "Engine changed during batch review.");
            }
            Console.WriteLine("PASS Windows Compose second pipe inspection refused late mount, network, volume, Engine replacement and warning.");
            await Inspect("ok", ct, proof.Revision, new(() => true, () => true, () => approved = true));
            TestAssert.Assert(approved && !Directory.Exists(folder), "Approved source was not removed.");
            Console.WriteLine("PASS Windows Compose private pipe fixture, 16 GETs on one connection, 14 refusals including reused volume name and changed labels and verified unlink.");
        }
        finally { root.Delete(true); }
    }
}

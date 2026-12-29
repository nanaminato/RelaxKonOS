using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.ServerModule.Docker.Contracts;

internal static class WindowsComposeUninstallChecks
{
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
            async Task<DockerProjectImpact> Inspect(string scenario, CancellationToken token)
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
                        string label = "com.docker.compose.project";
                        var owned = new Dictionary<string, string> { [label] = project };
                        var other = new Dictionary<string, string> { [label] = "other" };
                        if (scenario == "config") other[label + ".config_files"] = source.ToUpperInvariant();
                        if (scenario == "working") other[label + ".working_dir"] = root.FullName;
                        var changing = requests.Count > 4;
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
                    var impact = await reader.InspectWindowsSourceAsync(folder, token);
                    TestAssert.Assert(requests.Count == 8 && requests.All(x => x.StartsWith("GET ")),
                        "Missing repeat read or unexpected write.");
                    return impact;
                }
                finally { await serving; }
            }

            var proof = await ComposeSourceRemoval.ReviewAsync(root.FullName, project, t => Inspect("ok", t), ct);
            var approved = false;
            foreach (var scenario in new[] { "container", "network", "volume", "engine", "id", "mount",
                         "working", "config", "guest", "device", "plugin", "warning" })
            {
                try
                {
                    await ComposeSourceRemoval.ReviewAsync(root.FullName, project, t => Inspect(scenario, t),
                        ct, proof.Revision, () => approved = true);
                    throw new Exception("Accepted " + scenario);
                }
                catch (DockerReadException) { }
                TestAssert.Assert(!approved && Directory.GetFiles(folder).Length == 3, "Premature source deletion.");
            }
            await ComposeSourceRemoval.ReviewAsync(root.FullName, project, t => Inspect("ok", t), ct,
                proof.Revision, () => approved = true);
            TestAssert.Assert(approved && !Directory.Exists(folder), "Approved source was not removed.");
            Console.WriteLine("PASS Windows Compose private pipe fixture, repeated read-only inventory, 12 refusals and verified unlink.");
        }
        finally { root.Delete(true); }
    }
}

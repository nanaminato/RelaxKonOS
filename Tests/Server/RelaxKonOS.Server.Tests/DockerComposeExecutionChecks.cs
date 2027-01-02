using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.ServerModule.Docker.Contracts;
using System.Runtime.Loader;
using System.Diagnostics;
using System.Text.Json;

internal static class DockerComposeExecutionChecks
{
    internal static async Task VerifyWriteAsync(string phase, string project, string data)
    {
        var root = Environment.GetEnvironmentVariable("MB03_ROOT");
        if (!OperatingSystem.IsLinux() || root is null || !File.Exists(Path.Combine(root, "private-engine"))
            || data != Path.Combine(root, "compose-data") || Environment.GetEnvironmentVariable("DOCKER_HOST") != "unix://" + root + "/docker.sock"
            || !System.Text.RegularExpressions.Regex.IsMatch(project, "^rkcli[a-f0-9]{32}$")) throw new ArgumentException();
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        using var compose = new DockerComposeService(data, new DockerComposeExecution(TimeSpan.FromSeconds(5)));
        var ct = budget.Token;
        if (phase == "managed")
        {
            var plan = new ManagedComposePlan(Guid.ParseExact(project[5..], "N"), "web", 18087,
                [new ManagedComposeService("web", "mb03-managed:live", 8080, [], [], ["RK_PROBE"])]);
            var inputs = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["web"] = new Dictionary<string, string> { ["RK_PROBE"] = """probe "中文" $HOME $(id) & *""" }
            };
            using (RelaxKonOS.Server.Storage.LocalEngineWrites.TryBuild() ?? throw new Exception("Build lease unavailable"))
            {
                try { await compose.DeployManagedAsync(plan, inputs, ct); throw new Exception("Managed write bypassed Git"); }
                catch (DockerStackException error) when (error.ProblemCode == DockerStackProblem.OperationConflict) { }
            }
            var temporary = Path.Combine(data, "managed");
            TestAssert.Assert(!Directory.Exists(temporary), "Rejected managed deploy created files");
            var deployment = await compose.DeployManagedAsync(plan, inputs, ct);
            TestAssert.Assert(deployment.Success && !Directory.EnumerateFileSystemEntries(temporary).Any(),
                "Managed compose up failed or retained its temporary configuration");
            Console.WriteLine("PASS managed Compose rejected during Git ownership, original inputs deployed and temporary configuration removed");
            return;
        }
        if (phase == "deploy")
        {
            if (Directory.Exists(data)) throw new ArgumentException();
            var definition = new DockerStackDefinitionDto(project, """
                services:
                  probe:
                    image: mb03-compose-probe:live
                    pull_policy: never
                    entrypoint: ["/bin/sh", "-c"]
                    command: ["trap 'echo stopping; sleep 4; exit 0' TERM; echo ready; while true; do sleep 0.1; done"]
                """);
            var preview = await compose.PreviewAsync(definition, ct);
            var request = new DockerStackDeployRequest(definition, preview.DefinitionVersion);
            using (RelaxKonOS.Server.Storage.LocalEngineWrites.TryBuild() ?? throw new Exception("Build lease unavailable"))
            {
                try { await compose.DeployAsync(request, ct); throw new Exception("Direct write bypassed Git"); }
                catch (DockerStackException error) when (error.ProblemCode == DockerStackProblem.OperationConflict) { }
            }
            TestAssert.Assert((await compose.DeployAsync(request, ct)).Success, "Compose up failed");
            Console.WriteLine("PASS direct Compose deploy rejected during Git lease, original preview applied after release");
            return;
        }
        var action = phase switch
        {
            "stop" => DockerStackOperationKind.Stop,
            "down" => DockerStackOperationKind.Delete,
            _ => throw new ArgumentException()
        };
        var impact = await compose.InspectActionAsync(project, ct);
        var result = await compose.ApplyActionAsync(project, action, impact.Revision, ct);
        TestAssert.Assert(result.Success, "Compose lifecycle action failed");
        Console.WriteLine("PASS Compose " + phase + " with refreshed project review");
    }

    internal static async Task VerifyDraftAsync(string project, string data)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(project, "^rkdraft[a-f0-9]{32}$") ||
            !Path.IsPathFullyQualified(data) || Directory.Exists(data)) throw new ArgumentException();
        Directory.CreateDirectory(data);
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(80));
        using var compose = new DockerComposeService(data, new DockerComposeExecution(TimeSpan.FromSeconds(5)));
        var ct = budget.Token;
        var definition = new DockerStackDefinitionDto(project, """
            services:
              probe:
                image: redis:8-alpine
                pull_policy: never
                command: ["sleep", "180"]
                tmpfs: ["/data"]
            """);
        async Task Reject(Func<Task> call)
        {
            try { await call(); }
            catch (DockerStackException e) when (e.ProblemCode == DockerStackProblem.DefinitionChanged) { return; }
            throw new InvalidOperationException("Unsafe project operation was not refused.");
        }
        var first = await compose.PreviewAsync(definition, ct);
        var request = new DockerStackDeployRequest(definition, first.DefinitionVersion);
        var result = await compose.DeployAsync(request, ct);
        TestAssert.Assert(result.Success, "Draft apply failed " + result.ProblemCode);
        await Reject(() => compose.DeployAsync(request, ct));
        TestAssert.Assert(await compose.GetDefinitionAsync(project, ct) == definition, "Owned definition readback failed");
        var path = Path.Combine(data, project, "compose.source.yaml");
        var impact = await compose.InspectActionAsync(project, ct);
        File.Move(path, path + ".held");
        try
        {
            await Reject(() => compose.ApplyActionAsync(project, DockerStackOperationKind.Delete, impact.Revision, ct));
            await Reject(() => compose.ApplyActionAsync(project, DockerStackOperationKind.Stop, impact.Revision, ct));
            await Reject(() => compose.GetDefinitionAsync(project, ct));
            await Reject(() => compose.PreviewAsync(definition, ct));
            TestAssert.Assert((await compose.ListServicesAsync(project, ct)).Single().State == "running", "Missing source stopped the worker.");
        }
        finally { File.Move(path + ".held", path); }
        await Reject(() => compose.InspectDiscardAsync(project, ct));
        var review = await compose.PreviewAsync(definition, ct);
        TestAssert.Assert((await compose.ApplyActionAsync(project, DockerStackOperationKind.Stop, impact.Revision, ct)).Success, "Stop failed");
        await Reject(() => compose.DeployAsync(new(definition, review.DefinitionVersion), ct));
        await Reject(() => compose.ApplyActionAsync(project, DockerStackOperationKind.Delete, impact.Revision, ct));
        await Reject(() => compose.InspectDiscardAsync(project, ct));
        impact = await compose.InspectActionAsync(project, ct);
        TestAssert.Assert((await compose.ApplyActionAsync(project, DockerStackOperationKind.Delete, impact.Revision, ct)).Success, "Owned delete failed");
        TestAssert.Assert(File.Exists(path), "Down must preserve owned source.");
        var beforeReferences = await compose.InspectDiscardAsync(project, ct);
        async Task Docker(params string[] args)
        {
            var start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var argument in args) start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException();
            await Task.WhenAll(process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync(),
                process.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(20));
            TestAssert.Assert(process.ExitCode == 0, "Docker reference fixture failed.");
        }
        var other = project + "-other";
        await Docker("create", "--pull=never", "--name", other, "--mount", $"type=bind,src={data}/{project},dst=/test,readonly",
            "redis:8-alpine", "sleep", "1");
        try
        {
            await Reject(() => compose.ApplyActionAsync(project, DockerStackOperationKind.Discard, beforeReferences.Revision, ct));
        }
        finally { await Docker("rm", "--volumes", other); }
        await Docker("volume", "create", "--label", "com.docker.compose.project=" + project, other);
        try { await Reject(() => compose.InspectDiscardAsync(project, ct)); }
        finally { await Docker("volume", "rm", other); }
        await Docker("volume", "create", "--opt", "type=none", "--opt", "o=bind", "--opt", $"device={data}/{project}", other);
        try { await Reject(() => compose.InspectDiscardAsync(project, ct)); }
        finally { await Docker("volume", "rm", other); }
        TestAssert.Assert(File.Exists(path), "Reference checks must keep source.");
        Console.WriteLine("PASS Docker discard refuses unrelated container bind, retained project volume and independent bind volume.");
        await compose.InspectDiscardAsync(project, ct);
        await Reject(() => compose.ApplyActionAsync(project, DockerStackOperationKind.Discard, impact.Revision, ct));
        await DockerChecks.VerifyDiscardHttpAsync(data, project, compose, ct);
        Console.WriteLine("PASS real Docker discard refused for running and stopped projects, down retained the source and separate review removed only its files.");
        Console.WriteLine("PASS real Docker draft apply, stale membership, missing source read-only, stopped-state conflict and confirmed cleanup.");
    }

    internal static async Task VerifyRealParserAsync()
    {
        var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        var data = Path.GetFullPath(Path.Combine(temp, $"relaxkonos-compose-config-{Guid.NewGuid():N}"));
        if (!string.Equals(Path.GetDirectoryName(data), temp, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Compose config test directory escaped its temporary root.");
        Directory.CreateDirectory(data);
        try
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var compose = new DockerComposeService(data, new DockerComposeExecution(TimeSpan.FromMilliseconds(30)));
            const string normal = """
                services:
                  web:
                    image: nginx:alpine
                    volumes:
                      - data:/data
                volumes:
                  data:
                """;
            var preview = await compose.PreviewAsync(new("ordinary", normal), budget.Token);
            TestAssert.Assert(preview.Services.Count == 1 && preview.Volumes.SequenceEqual(["ordinary_data"]),
                "The real parser must admit an ordinary named-volume document.");
            var release = RelaxKonOS.Server.ApplicationDeployments.ApplicationCatalog.Require("fixture-web-db-plan", "1.0.0");
            var plan = release.CompileTopology(Guid.NewGuid(), 18083);
            var managed = await compose.PreviewManagedAsync(plan, budget.Token);
            TestAssert.Assert(managed.Services.Count == 2
                && managed.Services.Single(service => service.Service == "web").Ports.SequenceEqual(["18083:8080"])
                && managed.Services.Single(service => service.Service == "db").Ports.Count == 0
                && managed.Volumes.SequenceEqual([plan.Project + "_db-data"]),
                "The real parser must retain both managed services and keep the database off the host port map.");
            await VerifyManagedEnvironmentAsync(plan, data, budget.Token);

            const string escaped = """
                services:
                  web:
                    image: nginx:alpine
                    volumes:
                      - data:/data
                volumes:
                  data:
                    name: "relaxkonos-\x63a-other_data"
                """;
            try
            {
                await compose.PreviewAsync(new("ordinary", escaped), budget.Token);
                throw new InvalidOperationException("An escaped name reached the Engine mutation stage.");
            }
            catch (DockerStackException error) when (error.ProblemCode == DockerStackProblem.ApplicationResourceManaged)
            {
                TestAssert.Assert(!Directory.Exists(Path.Combine(data, "ordinary")),
                    "A rejected definition must not leave a published configuration or a pending draft.");
            }
            Console.WriteLine("Real Docker Compose config parsed an ordinary project and refused an escaped application volume before up.");
            Console.WriteLine("Real Docker Compose config verified a typed two-service topology with only the web port published.");
        }
        finally { Directory.Delete(data, recursive: true); }
    }

    private static async Task VerifyManagedEnvironmentAsync(ManagedComposePlan plan, string directory, CancellationToken ct)
    {
        const string value = "literal-$dollar-\"quote\"";
        var inputs = new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["web"] = new Dictionary<string, string> { ["DB_PASSWORD"] = value },
            ["db"] = new Dictionary<string, string> { ["POSTGRES_PASSWORD"] = value },
        };
        var definition = plan.RenderDeployment(out var variables, inputs);
        TestAssert.Assert(variables.Count == 2 && !definition.ComposeYaml.Contains("literal-", StringComparison.Ordinal),
            "Only generated process variable names may appear in the Compose document.");
        var path = Path.Combine(directory, "managed.json");
        await File.WriteAllTextAsync(path, definition.ComposeYaml, ct);
        var start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var argument in new[] { "compose", "--project-name", plan.Project, "--file", path, "config", "--format", "json" })
            start.ArgumentList.Add(argument);
        foreach (var variable in variables) start.Environment[variable.Key] = variable.Value;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the Compose parser.");
        var output = process.StandardOutput.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        TestAssert.Assert(process.ExitCode == 0, "Compose failed to resolve the managed environment.");
        using var parsed = JsonDocument.Parse(await output);
        plan.RequireResolvedTopology(parsed.RootElement, inputs);
        Console.WriteLine("Real Compose config preserved service-scoped injected values, including literal dollar and quote characters.");
    }

    private static async Task VerifySourceRemovalAsync()
    {
        var root = Directory.CreateTempSubdirectory("rk-discard-").FullName;
        try
        {
            const string name = "demo";
            var folder = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
            var source = Path.Combine(folder, "compose.source.yaml");
            var resolved = Path.Combine(folder, "compose.resolved.yaml");
            var receipt = Path.Combine(folder, "compose.receipt");
            var ledger = Path.Combine(root, "stack-operations.json");
            File.WriteAllText(ledger, "preserved");
            File.WriteAllText(source, "draft");
            File.WriteAllText(resolved, "config");
            File.WriteAllText(receipt, DockerStackValidation.SourceReceipt(name, "draft", "config"));
            var impact = new DockerProjectImpact(DockerStackValidation.Reference("engine"), 0, 0, 0);
            Task<DockerProjectImpact> Run(string? revision = null, Action? change = null, string project = name) =>
                ComposeSourceRemoval.ReviewAsync(root, project, _ =>
                {
                    change?.Invoke();
                    return Task.FromResult(impact);
                }, default, revision);
            async Task Refuse(string revision, Action? change = null, string project = name)
            {
                try { await Run(revision, change, project); throw new Exception("Accepted an unsafe source discard."); }
                catch (DockerStackException e) when (e.ProblemCode == DockerStackProblem.DefinitionChanged) { }
                TestAssert.Assert(File.Exists(source) && File.Exists(resolved) && File.Exists(receipt), "Refusal changed files.");
            }
            var review = await Run();
            ComposeUninstallSelection Selection() => ComposeUninstallSelection.Capture(root, name,
                "uplan-" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddMinutes(5), review.Revision);
            try { Selection(); throw new Exception("Invalid ledger accepted for stage 6."); }
            catch (Exception e) when (e is InvalidDataException or JsonException) { }
            File.WriteAllText(ledger, """{"entries":[],"audit":[]}""");
            var handoff = Selection();
            TestAssert.Assert(handoff.Revision == Selection().Revision &&
                handoff.RecordId.ToString("N") == DockerStackValidation.Reference(name)[..32].ToLowerInvariant(),
                "Unstable source selection.");
            File.AppendAllText(ledger, " ");
            TestAssert.Assert(handoff.Revision != Selection().Revision, "Ledger drift invisible to source approval.");
            File.WriteAllText(ledger, "preserved");
            var id = $"cps-{handoff.RecordId:N}-{handoff.Revision.ToLowerInvariant()}";
            TestAssert.Assert(DockerApiRoutes.IsSourceAuthorization(id)
                && !DockerApiRoutes.IsSourceAuthorization(id.ToUpperInvariant())
                && !RelaxKonOS.Server.Stateless.OfflineBusinessRemoval.ValidSelection(id, ServerInstallMode.LinuxUser)
                && !RelaxKonOS.Server.Stateless.OfflineBusinessRemoval.ValidSelection(id + "," + id, ServerInstallMode.WindowsSystem)
                && RelaxKonOS.Server.Stateless.OfflineBusinessRemoval.ValidSelection(id, ServerInstallMode.WindowsSystem) == (OperatingSystem.IsLinux() || OperatingSystem.IsWindows()),
                "Unexpected source grant admission.");
            if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows())
            {
                var codes = Enumerable.Range(1, 17).Select(i => $"cps-{i:x32}-{new string('a', 64)}").ToArray();
                var batch = string.Join(",", codes.Take(16));
                var duplicate = codes[0][..37] + new string('b', 64);
                TestAssert.Assert(RelaxKonOS.Server.Stateless.OfflineBusinessRemoval.ValidSelection(batch, ServerInstallMode.WindowsSystem)
                    && RelaxKonOS.Server.Stateless.OfflineBusinessRemoval.ValidSelection(batch, ServerInstallMode.WindowsUser)
                    && !RelaxKonOS.Server.Stateless.OfflineBusinessRemoval.ValidSelection(batch, ServerInstallMode.LinuxUser)
                    && !RelaxKonOS.Server.Stateless.OfflineBusinessRemoval.ValidSelection(string.Join(",", codes), ServerInstallMode.WindowsSystem)
                    && !RelaxKonOS.Server.Stateless.OfflineBusinessRemoval.ValidSelection(codes[0] + "," + duplicate, ServerInstallMode.WindowsSystem)
                    && !RelaxKonOS.Server.Stateless.OfflineBusinessRemoval.ValidSelection(codes[0] + ",", ServerInstallMode.WindowsSystem),
                    "Compose source batch accepted the wrong scope, count or repeated project.");
                Console.WriteLine("PASS Compose source batch accepts sixteen distinct projects, rejects duplicates and Linux personal mode.");
            }
            Console.WriteLine("PASS Compose uninstall proof binds the settled ledger, target, host mode and authorization grammar.");
            foreach (var invalid in new[] { "../demo", "DEMO", "managed", "preview", "relaxkonos-ca-test" })
                await Refuse(review.Revision, project: invalid);
            var original = impact;
            foreach (var drift in new[] { original with { Containers = 1 }, original with { Networks = 1 },
                original with { Volumes = 1 }, original with { Revision = DockerStackValidation.Reference("other") } })
            {
                impact = drift;
                await Refuse(review.Revision);
            }
            impact = original;
            await Refuse(review.Revision, () => File.WriteAllText(Path.Combine(folder, ".env"), "secret"));
            File.Delete(Path.Combine(folder, ".env"));
            await Refuse(review.Revision, () => File.WriteAllText(resolved, "tampered"));
            File.WriteAllText(resolved, "config");
            File.Move(source, Path.Combine(root, "old"));
            File.WriteAllText(source, "draft");
            await Refuse(review.Revision);
            foreach (var scenario in new[] { "extra", "resolved", "receipt", "cancel", "expired", "unsafe", "late-cancel",
                         "engine-change", "new-container", "new-network", "new-volume", "late-file", "inspect-cancel" })
            {
                using var limit = new CancellationTokenSource();
                var started = false;
                var extra = Path.Combine(folder, ".env");
                var current = await Run();
                bool Safe()
                {
                    if (scenario == "extra") File.WriteAllText(extra, "unexpected");
                    if (scenario == "resolved") File.AppendAllText(resolved, "changed");
                    if (scenario == "receipt") File.AppendAllText(receipt, "changed");
                    if (scenario == "cancel") limit.Cancel();
                    return scenario != "unsafe";
                }
                bool Approved()
                {
                    if (scenario == "late-cancel") limit.Cancel();
                    return scenario != "expired";
                }
                var calls = 0;
                Task<DockerProjectImpact> Inspect(CancellationToken token)
                {
                    token.ThrowIfCancellationRequested();
                    if (++calls == 1) return Task.FromResult(impact);
                    if (scenario == "late-file") File.WriteAllText(extra, "unexpected");
                    if (scenario == "inspect-cancel") limit.Cancel();
                    return Task.FromResult(scenario switch
                    {
                        "engine-change" => impact with { Revision = DockerStackValidation.Reference("replacement") },
                        "new-container" => impact with { Containers = 1 },
                        "new-network" => impact with { Networks = 1 },
                        "new-volume" => impact with { Volumes = 1 },
                        _ => impact
                    });
                }
                try
                {
                    await ComposeSourceRemoval.ReviewAsync(root, name, Inspect, limit.Token,
                        current.Revision, new(Safe, Approved, () => started = true));
                    throw new Exception("Accepted unsafe final preflight: " + scenario);
                }
                catch (DockerStackException e) when (e.ProblemCode == DockerStackProblem.DefinitionChanged && !limit.IsCancellationRequested) { }
                catch (OperationCanceledException) when (limit.IsCancellationRequested) { }
                TestAssert.Assert(!started && File.ReadAllText(source) == "draft" &&
                    File.ReadAllText(resolved) == (scenario == "resolved" ? "configchanged" : "config") &&
                    File.ReadAllText(receipt) == DockerStackValidation.SourceReceipt(name, "draft", "config") +
                        (scenario == "receipt" ? "changed" : "") && File.ReadAllText(ledger) == "preserved",
                    "Preflight removed or changed source files: " + scenario);
                if (scenario is "extra" or "late-file")
                {
                    TestAssert.Assert(File.ReadAllText(extra) == "unexpected", "Extra entry was removed.");
                    File.Delete(extra);
                }
                if (scenario == "resolved") File.WriteAllText(resolved, "config");
                if (scenario == "receipt") File.WriteAllText(receipt, DockerStackValidation.SourceReceipt(name, "draft", "config"));
                Console.WriteLine("PASS Compose final preflight preserved all files before unlink: " + scenario);
            }
            review = await Run();
            await Run(review.Revision);
            TestAssert.Assert(!Directory.Exists(folder) && File.ReadAllText(ledger) == "preserved"
                && File.ReadAllText(Path.Combine(root, "old")) == "draft", "Wrong removal scope.");
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(source, "draft");
                File.WriteAllText(resolved, "config");
                File.WriteAllText(receipt, DockerStackValidation.SourceReceipt(name, "draft", "config"));
                review = await Run();
                using var held = File.OpenRead(resolved);
                try { await Run(review.Revision); throw new Exception("Unexpected successful removal."); }
                catch (DockerStackException e) when (e.ProblemCode == DockerStackProblem.PartialFailure) { }
                TestAssert.Assert(!File.Exists(source) && File.Exists(resolved) && File.Exists(receipt), "Partial removal not reported.");
                try { await Run(); throw new Exception("Incomplete source received an approval."); }
                catch (DockerStackException e) when (e.ProblemCode == DockerStackProblem.DefinitionChanged) { }
                Console.WriteLine("PASS Compose discard locked second file reports partial failure and refuses a new review.");
            }
            Console.WriteLine("PASS Compose discard ownership, engine, file identity, extra entry, content drift and ledger isolation.");
        }
        finally { Directory.Delete(root, true); }
    }

    internal static async Task RunAsync()
    {
        await VerifySourceRemovalAsync();
        await WindowsComposeUninstallChecks.RunAsync();
        var gate = new DockerComposeExecution(TimeSpan.FromMilliseconds(30));
        var data = Path.GetTempPath();
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = budget.Token;
        var retained = new List<Task>();
        for (var index = 0; index < 5; index++)
        {
            var (code, completed, failed) = await ExecuteAsync(gate, data, ct);
            retained.Add(completed);
            retained.Add(failed);
            while (gate.CurrentCode is not null) await Task.Delay(20, ct);
            while (code.IsAlive)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                await Task.Delay(20, ct);
            }
        }
        GC.KeepAlive(retained);
        TestAssert.Assert(!AssemblyLoadContext.Default.Assemblies.Any(assembly => assembly.GetName().Name == "RelaxKonOS.ServerModule.Docker"),
            "Compose execution must never load into the default context.");

        using (var lease = gate.Acquire(data)) lease.RequireRecovery();
        var quarantined = gate.CurrentCode;
        await Task.Delay(100, ct);
        TestAssert.Assert(quarantined is { IsAlive: true } && ReferenceEquals(quarantined, gate.CurrentCode),
            "Unconfirmed cleanup must pin its original execution generation.");
        try { using var refused = gate.Acquire(data); throw new Exception("Expected recovery admission refusal."); }
        catch (DockerComposeCleanupException) { }
        Console.WriteLine("PASS DOCKER COMPOSE COLLECTIBLE: five idle generations collected with retained tasks, unknown cleanup pins its generation");
    }

    private static async Task<(WeakReference Code, Task Completed, Task Failed)> ExecuteAsync(DockerComposeExecution gate,
        string data, CancellationToken ct)
    {
        using var first = new DockerComposeService(data, gate);
        using var second = new DockerComposeService(data, gate);
        var code = gate.CurrentCode ?? throw new InvalidOperationException("Compose execution did not load.");
        var completed = first.ListServicesAsync("invalid/name", ct);
        TestAssert.Assert((await completed).Count == 0, "Invalid project observation must avoid calling Docker.");
        var failed = second.PreviewAsync(new DockerStackDefinitionDto("invalid/name", "services: {}"), ct);
        try { await failed; throw new Exception("Expected invalid project rejection."); }
        catch (DockerStackException error) when (error.ProblemCode == DockerStackProblem.InvalidName && error.StatusCode == 400)
        {
            TestAssert.Assert(error.InnerException is null, "The Host must receive a copied Compose problem.");
        }
        first.Dispose();
        await Task.Delay(100, ct);
        TestAssert.Assert(ReferenceEquals(code, gate.CurrentCode), "One active scope must retain the shared execution generation.");
        return (code, completed, failed);
    }
}

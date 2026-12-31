using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Observations;

[SupportedOSPlatform("windows")]
internal static class WindowsComposeInputChecks
{
    internal const string Pin = "15e40bc3eba1de5b0c823a8d4c0cae3022da5db9ac5e74acbf6f1b63602e1a85";

    internal static async Task RunAsync(string executable, IsolatedComposeRenderer renderer, ComposeSourceInput[] inputs)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(80));
        var ct = limit.Token;
        var extra = Enumerable.Range(0, 29).Select(i => new ComposeSourceInput($"layer{i}.yaml", false,
            "services: {api: {image: api:2}}"u8.ToArray()));
        var many = await renderer.RenderAsync("team", [.. inputs, .. extra], ["batch"], ct);
        using var doc = JsonDocument.Parse(many.Json);
        TestAssert.Assert(!many.HasWarnings && doc.RootElement.GetProperty("services").GetProperty("api")
            .GetProperty("environment").GetProperty("SAMPLE").GetString() == "selected", "32-input render failed");
        Console.WriteLine("PASS Windows Compose 32 pinned inputs and explicit environment");
        await CheckReaderAsync(ct);
        await CheckCrashAsync(executable, ct);
    }

    private static byte[] Payload()
    {
        var data = new byte[1024 * 1024];
        new Random(888).NextBytes(data);
        return data;
    }

    private static async Task<byte[]> ReadAsync(string name, CancellationToken ct)
    {
        using var client = new NamedPipeClientStream(".", name, PipeDirection.In, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Anonymous);
        await client.ConnectAsync(5000, ct);
        using var memory = new MemoryStream();
        await client.CopyToAsync(memory, ct);
        return memory.ToArray();
    }

    internal static async Task ReadWorkerAsync(string name)
    {
        if (!name.StartsWith("rk-compose-", StringComparison.Ordinal) || Path.GetFileName(name) != name)
            throw new ArgumentException();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var expected = Payload();
        Console.WriteLine("ready");
        if (await Console.In.ReadLineAsync(limit.Token) != "read") throw new InvalidOperationException();
        for (var i = 0; i < 24; ++i)
            TestAssert.Assert((await ReadAsync(name, limit.Token)).SequenceEqual(expected), "Incomplete pipe input");
    }

    private static async Task CheckReaderAsync(CancellationToken ct)
    {
        await using var pipes = new WindowsComposeInputs();
        var name = Path.GetFileName(pipes.Stage(new("probe", false, Payload())));
        using var child = new Process { StartInfo = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true
        }};
        if (Path.GetFileNameWithoutExtension(child.StartInfo.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            child.StartInfo.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        child.StartInfo.ArgumentList.Add("--windows-compose-read-worker");
        child.StartInfo.ArgumentList.Add(name);
        TestAssert.Assert(pipes.Start(child), "Reader did not start");
        try
        {
            TestAssert.Assert(await child.StandardOutput.ReadLineAsync(ct) == "ready", "Reader not ready");
            TestAssert.Assert((await ReadAsync(name, ct)).Length == 0, "Another process obtained input bytes");
            await child.StandardInput.WriteLineAsync("read");
            await child.WaitForExitAsync(ct);
            TestAssert.Assert(child.ExitCode == 0, "Authorized reader failed");
        }
        finally
        {
            pipes.Detach();
            await DockerProcessRecoveryChecks.StopWorkerAsync(child);
        }
        Console.WriteLine("PASS Windows same-user non-child received no bytes, authorized child read 1 MiB exactly 24 times");
    }

    internal static async Task StageWorkerAsync(string root, string executable)
    {
        if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root) ||
            !Path.GetFileName(root).StartsWith("rk-stage-check-", StringComparison.Ordinal)) throw new ArgumentException();
        Environment.SetEnvironmentVariable("TEMP", root);
        Environment.SetEnvironmentVariable("TMP", root);
        var scope = new ObservationScope(Environment.MachineName, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), "docker", ObservationPolicy.Docker, null);
        var grant = new DockerReadGrant(scope, Guid.NewGuid(), "npipe:////./pipe/docker_engine", "fixture");
        var renderer = new IsolatedComposeRenderer(executable, Pin);
        ComposeSourceInput[] inputs = [
            new("compose.yaml", false, "services: {api: {image: demo:1}}"u8.ToArray()),
            new("fixture.env", true, "INPUT=selected"u8.ToArray())];
        var preview = await renderer.RenderAsync("team", inputs, [], default);
        var candidate = new VerifiedComposeCandidate("team", new(root, [], inputs, "fixture"), "fixture",
            DateTimeOffset.UtcNow.AddMinutes(1), [], "fixture", preview.Version, new("team", []));
        await renderer.PublishAsync(grant, candidate, async token =>
        {
            Console.WriteLine("staged");
            await Task.Delay(TimeSpan.FromSeconds(25), token);
            throw new OperationCanceledException("Test must never dispatch to an Engine");
        }, default);
    }

    private static async Task CheckCrashAsync(string executable, CancellationToken ct)
    {
        var root = Directory.CreateTempSubdirectory("rk-stage-check-");
        using var worker = DockerProcessRecoveryChecks.StartWorker("--windows-compose-stage-worker", root.FullName, executable);
        string[] Pipes() => Directory.GetFiles(@"\\.\pipe\", $"rk-compose-{worker.Id}-*");
        DirectoryInfo workspace;
        try
        {
            TestAssert.Assert(await worker.StandardOutput.ReadLineAsync(ct) == "staged", "No launch guard");
            workspace = root.GetDirectories("rk-compose-*").Single();
            var acl = workspace.GetAccessControl();
            using var identity = WindowsIdentity.GetCurrent();
            TestAssert.Assert(acl.AreAccessRulesProtected && acl.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>().All(rule => rule.IdentityReference.Equals(identity.User)),
                "Workspace not restricted to owner");
            TestAssert.Assert(Pipes().Length == 2 && !workspace.EnumerateFileSystemInfos().Any(),
                "Expected two pipe names and no staged files");
        }
        finally { await DockerProcessRecoveryChecks.StopWorkerAsync(worker); }
        TestAssert.Assert(!workspace.EnumerateFileSystemInfos().Any(), "Files remained after process exit");
        // A Windows process can signal before the last pending NPFS I/O is
        // cancelled. Record the immediate state and bound the reclamation check.
        var timer = Stopwatch.StartNew();
        var first = Pipes().Length;
        while (Pipes().Length != 0 && timer.Elapsed < TimeSpan.FromSeconds(2))
            await Task.Delay(10, ct);
        TestAssert.Assert(Pipes().Length == 0, "Pipe names still present two seconds after exit");
        Console.WriteLine($"PASS pipe names at process exit={first}, none after {timer.ElapsedMilliseconds} ms");
        workspace.Delete();
        root.Delete();
        Console.WriteLine("PASS forced Windows exit at pre-launch guard, two pipe names reclaimed and no YAML or env files, no Engine dispatch");
    }
}

using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Runtimes;

internal static class FrpcWindowsChecks
{
    internal static async Task CheckProtectionAsync()
    {
        foreach (var code in new[] { 225, 226, 2, 5, 32 })
        {
            bool blocked = code is 225 or 226;
            if (WindowsFileProtection.Blocked(new System.ComponentModel.Win32Exception(code)) != blocked ||
                WindowsFileProtection.Blocked(new IOException("fixture", unchecked((int)0x80070000) | code)) != blocked ||
                WindowsFileProtection.Blocked(new IOException("ERROR_VIRUS_INFECTED", code)))
                throw new Exception("Incorrect Windows protection classification.");
        }
        var root = Directory.CreateTempSubdirectory("rk-frp-block-");
        try { await CheckRefusalAsync(root.FullName); }
        finally { root.Delete(recursive: true); }
    }

    private static async Task CheckRefusalAsync(string root)
    {
        var reply = new PrivilegedOperationResult(false, 1, ProblemCode: PrivilegedProblemCode.FileBlockedByProtection);
        var transport = new SystemAuthenticationTransport(JsonSerializer.Deserialize<PrivilegedOperationResult>(
            JsonSerializer.Serialize(reply))!);
        var manager = new FrpRuntimeManager(new TestHostEnvironment(root), new FixtureHttpClientFactory([]),
            Microsoft.Extensions.Options.Options.Create(new FrpRuntimeOptions()), new ManagedRuntimeOperations(transport),
            new TestRuntimeDownloadProxyProvider());
        using var archive = new MemoryStream([1, 2, 3]);
        var result = await manager.InstallManagedFrpcFromArchiveAsync("v0.73.0", archive, archive.Length,
            new SilentInstallationProgress(), CancellationToken.None);
        if (result.Succeeded || result.ProblemCode != "tunnel.runtime_security_blocked" ||
            transport.LastRequest?.ManagedRuntime?.Action != ManagedRuntimeAction.Install ||
            Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any())
            throw new Exception("Blocked FRP installation was activated, misreported or left staging files.");
        var copyTransport = new CapturingPrivilegedTransport();
        var copyManager = new FrpRuntimeManager(new TestHostEnvironment(root), new FixtureHttpClientFactory([]),
            Microsoft.Extensions.Options.Options.Create(new FrpRuntimeOptions()), new ManagedRuntimeOperations(copyTransport),
            new TestRuntimeDownloadProxyProvider());
        using var denied = new BlockedArchive();
        var copy = await copyManager.InstallManagedFrpcFromArchiveAsync("v0.73.0", denied, 1,
            new SilentInstallationProgress(), CancellationToken.None);
        if (copy.Succeeded || copy.ProblemCode != result.ProblemCode || copyTransport.LastRequest != null ||
            Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any())
            throw new Exception("Blocked local archive reached the Helper or left staging files.");
        Console.WriteLine("PASS Windows protection codes, blocked archive copy and Helper reply, unchanged FRP activation and no staging files.");
    }

    private sealed class BlockedArchive : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("fixture", unchecked((int)0x800700E2)));
    }

    internal static void Run()
    {
        const string binary = @"C:\Program Files\frp\frpc.exe";
        const string path = @"C:\Managed Configuration\active.toml";
        var applied = new string('A', 64);
        var registration = new ComponentServiceConfiguration(ComponentKind.Frpc, "test", @"C:\", binary,
            path, null, new string('B', 64), applied);
        var state = new ComponentProcessState(53, new DateTime(200, DateTimeKind.Utc), FrpcLoginState.Connected, [], applied);
        string[] args = [binary, "-c", path];
        if (OperatingSystem.IsWindows())
        {
            var parsed = FrpcWindowsRun.Arguments($"\"{binary}\" -c \"{path}\"");
            if (!parsed.SequenceEqual(args)) throw new Exception("Unexpected Windows arguments");
            args = parsed;
        }
        FrpcWindowsRun Read(int parent = 42, long host = 100, long child = 200, ComponentProcessState? evidence = null,
            string[]? command = null, ComponentServiceConfiguration? config = null) =>
            FrpcWindowsRun.Correlate(42, host, parent, 53, child, evidence ?? state, config ?? registration, command ?? args);
        var result = Read();
        if (result != new FrpcWindowsRun(42, 100, 53, 200) ||
            Read(evidence: state with { Login = FrpcLoginState.AuthenticationFailed }) != result)
            throw new Exception("Log flags affected frpc identity");
        static void Reject(Action check)
        {
            try { check(); }
            catch (InvalidDataException) { return; }
            throw new Exception("Unverified Windows frpc child accepted");
        }
        Reject(() => Read(parent: 41));
        Reject(() => Read(host: 201));
        Reject(() => Read(child: 201));
        Reject(() => Read(evidence: state with { ProcessId = 54 }));
        Reject(() => Read(evidence: state with { StartedAt = new DateTime(200, DateTimeKind.Unspecified) }));
        Reject(() => Read(evidence: state with { AppliedIdentity = null }));
        Reject(() => Read(config: registration with { Kind = ComponentKind.Frps }));
        Reject(() => Read(config: registration with { AppliedIdentity = new string('C', 64) }));
        Reject(() => Read(command: [binary, "-c", path, "extra"]));
        Reject(() => Read(command: [binary, "verify", path]));
        Reject(() => Read(command: [binary + ".other", "-c", path]));
        Reject(() => Read(command: [binary, "-c", path + ".other"]));
        Console.WriteLine("PASS frpc Windows host lineage, generation, registration, argument and stale state fixtures.");
    }
}

using RelaxKonOS.PrivilegedHelper;

internal static class FrpcWindowsChecks
{
    internal static void Run()
    {
        const string binary = @"C:\Program Files\frp\frpc.exe";
        const string path = @"C:\Managed Configuration\active.toml";
        var applied = new string('A', 64);
        var registration = new ComponentServiceConfiguration(ComponentKind.Frpc, "test", @"C:\", binary,
            path, null, new string('B', 64), applied);
        var state = new ComponentProcessState(53, new DateTime(200, DateTimeKind.Utc), true, false, [], applied);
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
            Read(evidence: state with { Connected = false, AuthenticationFailed = true }) != result)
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

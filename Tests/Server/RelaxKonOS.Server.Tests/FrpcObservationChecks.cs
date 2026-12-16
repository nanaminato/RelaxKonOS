using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Tunnels;

internal sealed class FrpcObservationChecks : IFrpcObservationSource
{
    private int samples, projections, checks;
    private bool drift, mismatch, gap;
    private Guid generation = Guid.NewGuid();
    private int revokeAt;
    private ReadOnlyMemory<byte> borrowed;

    public Task<FrpcSample?> SampleAsync(FrpcTarget target, CancellationToken ct)
    {
        samples++;
        return Task.FromResult<FrpcSample?>(new(target.Owner, mismatch ? "other" : target.Service, "invocation",
            100, drift && samples % 2 == 0 ? 2 : 1, "binary", "file", new('A', 64), "/private",
            ["-c", "/private"], true, true));
    }

    public Task<FrpcConfiguration?> ProjectAsync(FrpcSample expected, ReadOnlyMemory<byte> key, CancellationToken ct)
    {
        projections++;
        borrowed = key;
        return Task.FromResult(FrpcConfigurationReader.Read(
            gap ? "includes = []"u8 : "serverAddr = \"frp.example.test\"\nserverPort = 7000"u8, key.Span));
    }

    private Task<FrpcReadGrant?> Authorize(ObservationScope scope, FrpcTarget target, CancellationToken ct)
    {
        if (++checks == revokeAt) generation = Guid.NewGuid();
        return Task.FromResult<FrpcReadGrant?>(new(scope, target, generation));
    }

    private static async Task CheckChildAsync(ObservationScope scope)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var id = Guid.NewGuid();
            var target = new FrpcTarget(FrpcOwner.ServerChild, id.ToString("N"));
            var folder = directory.CreateSubdirectory(target.Service);
            var path = Path.Combine(folder.FullName, "frpc.toml");
            const string text = "serverAddr = \"edge.example.test\"\nserverPort = 7000\n";
            await File.WriteAllTextAsync(path, text);
            var launch = new FrpcChildLaunch(Guid.NewGuid(), 42, 1, "attested", path);
            var source = new FrpcChildSource(directory.FullName, (requested, _) =>
                Task.FromResult(requested == id ? launch : null));
            var observer = new FrpcObserver(source);
            var authority = new FrpcObservationChecks();
            Task<FrpcObservation?> Read(string? reference = null) =>
                observer.ReadAsync(scope, target, authority.Authorize, reference, default);
            var initial = await Read();
            if (initial?.Configuration?.ServerPort != 7000 || !initial.Instance.StopsWithServer)
                throw new Exception("Missing child configuration");
            var reference = initial.Instance.InstanceRef;
            await File.WriteAllTextAsync(path, text.Replace("7000", "7001"));
            var updated = await Read(reference);
            if (updated?.Configuration?.ServerPort != 7001 || initial.Instance.Revision == updated.Instance.Revision)
                throw new Exception("Child configuration drift ignored");
            File.Move(path, path + ".old");
            await File.WriteAllTextAsync(path, text);
            if (await Read(reference) != null) throw new Exception("Replaced child file matched old reference");
            launch = launch with { ConfigPath = path + ".old" };
            if (await Read() != null) throw new Exception("Unexpected child argument accepted");
            launch = launch with { ConfigPath = path };
            await File.WriteAllBytesAsync(path, new byte[1048577]);
            if (await Read() != null) throw new Exception("Oversized configuration accepted");
            Console.WriteLine("PASS frpc pinned child configuration, content revision, replacement and size limits.");
        }
        finally { directory.Delete(true); }
    }

    internal static async Task RunAsync()
    {
        var scope = new ObservationScope("host", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), "tunnels", ObservationPolicy.Tunnels, null);
        var target = new FrpcTarget(FrpcOwner.ServerChild, "child");
        var source = new FrpcObservationChecks();
        var observer = new FrpcObserver(source);
        Task<FrpcObservation?> Read(ObservationScope actor, string? reference = null) =>
            observer.ReadAsync(actor, target, source.Authorize, reference, default);

        if (await Read(scope with { Policy = ObservationPolicy.Squid }) != null ||
            await Read(scope with { SessionId = null }) != null ||
            await observer.ReadAsync(scope, target, (_, _, _) => Task.FromResult<FrpcReadGrant?>(null), null, default) != null ||
            source.samples != 0) throw new Exception("Unauthorized FRP discovery");
        var result = await Read(scope);
        if (result?.Configuration?.ServerPort != 7000 || source.samples != 2 ||
            source.borrowed.Span.ContainsAnyExcept((byte)0)) throw new Exception("Unstable FRP projection");
        var reference = result.Instance.InstanceRef;
        foreach (var actor in new[] { scope with { SubjectId = Guid.NewGuid() }, scope with { DeviceId = Guid.NewGuid() },
            scope with { WorkspaceId = Guid.NewGuid() }, scope with { SessionId = Guid.NewGuid() },
            scope with { HostId = "other" }, scope with { AppId = "other" } })
            if (await Read(actor, reference) != null || source.projections != 1) throw new Exception("FRP scope crossed");
        source.mismatch = true;
        if (await Read(scope) != null || source.projections != 1) throw new Exception("FRP target mismatch");
        source.mismatch = false;
        source.drift = true;
        source.samples = 0;
        if (await Read(scope) != null) throw new Exception("FRP process replacement ignored");
        source.drift = false;
        source.gap = true;
        if (await Read(scope, reference) is not { ConfigurationGap: true }) throw new Exception("FRP coverage lost");
        source.gap = false;
        foreach (var stage in new[] { 2, 3, 4 })
        {
            source.revokeAt = stage;
            source.checks = source.projections = 0;
            if (await Read(scope) != null || source.projections != (stage == 2 ? 0 : 1) ||
                source.borrowed.Span.ContainsAnyExcept((byte)0)) throw new Exception("FRP late revocation ignored");
        }
        if (await Read(scope, reference) != null) throw new Exception("FRP expired reference accepted");
        await FrpcIpcChecks.RunAsync(scope);
        await FrpcExecutableChecks.RunAsync();
        await CheckChildAsync(scope);
        Console.WriteLine("PASS frpc target grants, scope isolation, revocation, configuration gaps and drift.");
    }
}

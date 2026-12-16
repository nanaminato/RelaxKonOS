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
        Console.WriteLine("PASS frpc target grants, scope isolation, revocation, configuration gaps and drift.");
    }
}

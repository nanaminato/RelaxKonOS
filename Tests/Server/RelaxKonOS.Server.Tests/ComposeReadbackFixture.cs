using RelaxKonOS.Server.Docker;

internal sealed class ComposeReadbackFixture : IDockerInventoryReader
{
    private EngineFact[] rows = [];
    internal string Drift = "";

    internal ComposeCompletion Complete(DockerReadGrant grant, ComposeEntry entry)
    {
        rows = entry.Impacts.Select((impact, i) => new EngineFact(EngineResourceKind.Container,
            impact.Service, new string("abcdef"[i], 64), "running",
            Mounts: impact.NamedMounts == 0 ? [] : [new("volume", "data", "/data", false)],
            Compose: new(entry.Project, "/root", "compose.yaml", impact.Service),
            ImageId: "sha256:" + new string('c', 64),
            Ports: impact.PublishedPorts == 0 ? [] : [new("tcp", 80, "127.0.0.1", 8080)])).ToArray();
        var proof = new ComposeCompletion(entry.Id, grant.EngineId, entry.Fingerprint, rows.Select(ComposeMemberProof.From).ToArray());
        return Drift switch
        {
            "operation" => proof with { Operation = Guid.NewGuid() },
            "fingerprint" => proof with { Fingerprint = "other" },
            _ => proof
        };
    }

    public Task<string> EngineIdAsync(DockerReadGrant grant, CancellationToken ct) =>
        Task.FromResult(Drift == "engine" ? "wrong" : grant.EngineId);

    public Task<IReadOnlyList<EngineFact>> ReadAsync(DockerReadGrant grant, EngineResourceKind kind, CancellationToken ct)
    {
        var data = rows.ToArray();
        var first = data[0];
        data[0] = Drift switch
        {
            "replacement" => first with { Id = new string('f', 64) },
            "image" => first with { ImageId = "sha256:" + new string('a', 64) },
            "mount" => first with { Mounts = [new("volume", "other", "/data", true)] },
            "port" => first with { Ports = [new("tcp", 80, "0.0.0.0", 8080)] },
            "stopped" => first with { State = "exited" },
            _ => first
        };
        if (Drift == "missing") data = data[..^1];
        if (Drift == "extra") data = [.. data, first with { Id = new string('f', 64) }];
        return Task.FromResult<IReadOnlyList<EngineFact>>(data);
    }
}

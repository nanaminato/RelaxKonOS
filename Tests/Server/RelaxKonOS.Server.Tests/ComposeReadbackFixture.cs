using RelaxKonOS.Server.Docker;

internal sealed class ComposeReadbackFixture : IDockerInventoryReader
{
    internal EngineFact[] Rows = [];
    internal string Drift = "";
    internal Action? OnRead;
    private EngineFact[] volumes = [];

    internal ComposeCompletion Complete(DockerReadGrant grant, Guid id, VerifiedComposeCandidate entry)
    {
        Rows = entry.Impacts.Select((impact, i) => new EngineFact(EngineResourceKind.Container,
            impact.Service, new string("abcdef"[i], 64), "running",
            Mounts: entry.Volumes.Mounts.Where(m => m.Service == impact.Service).Select(m => m.Mount).ToArray(),
            Compose: new(entry.Project, "/root", "compose.yaml", impact.Service),
            ImageId: "sha256:" + new string('c', 64),
            Ports: impact.PublishedPorts == 0 ? [] : [new("tcp", 80, "127.0.0.1", 8080)])).ToArray();
        volumes = entry.Volumes.Mounts.Select(m => m.Mount.Source).Distinct()
            .Select(name => new EngineFact(EngineResourceKind.Volume, name, "", "", "local", "local",
                "2025-01-01T00:00:00Z", VolumeIdentity: new(entry.Project, name[(entry.Project.Length + 1)..]))).ToArray();
        return new(id, grant.EngineId, entry.Fingerprint, Rows.Select(ComposeMemberProof.From).ToArray(),
            ComposeVolumePlan.Evidence(entry.Project, entry.Impacts, Rows, volumes)!);
    }

    public Task<string> EngineIdAsync(DockerReadGrant grant, CancellationToken ct)
    {
        OnRead?.Invoke();
        return Task.FromResult(Drift == "engine" ? "wrong" : grant.EngineId);
    }

    public Task<IReadOnlyList<EngineFact>> ReadAsync(DockerReadGrant grant, EngineResourceKind kind,
        Func<Task> requireCurrent, CancellationToken ct)
    {
        OnRead?.Invoke();
        if (kind == EngineResourceKind.Volume)
            return Task.FromResult<IReadOnlyList<EngineFact>>(Drift switch
            {
                "recreated-volume" => volumes.Select(v => v with { Created = "2026-01-01T00:00:00Z" }).ToArray(),
                "missing-volume" => [],
                _ => volumes
            });
        var data = Rows.ToArray();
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
        if (Drift == "shared") data = [.. data, first with { Id = new string('7', 64), State = "exited", Compose = null }];
        if (Drift == "extra") data = [.. data, first with { Id = new string('f', 64) }];
        return Task.FromResult<IReadOnlyList<EngineFact>>(data);
    }
}

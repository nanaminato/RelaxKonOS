using System.Text.Json;

internal static class DockerCreationChecks
{
    internal static void Run()
    {
        var image = "sha256:" + new string('a', 64);
        var network = new string('b', 64);
        var request = new DockerContainerCreateRequest("demo", "example:v1", ["--network", "test"],
            ["127.0.0.1:8080:80", "5353:53/udp"], ["TEST=a=b"], ["example:/data:ro", "/anonymous"],
            "example-net", "unless-stopped", ["example.label=ok"], new(1.5, 67108864, 64, "local", ["max-size=10m"]));
        var spec = ContainerSpecification.Parse(request) ?? throw new Exception("Valid standalone spec rejected.");
        var body = JsonSerializer.SerializeToElement(spec.Body(request, image, network));
        var host = body.GetProperty("HostConfig");
        TestAssert.Assert(spec.Volumes.SetEquals(["example"]) &&
            body.GetProperty("Image").GetString() == image && body.GetProperty("Cmd")[0].GetString() == "--network" &&
            body.GetProperty("Env")[0].GetString() == "TEST=a=b" &&
            host.GetProperty("NetworkMode").GetString() == network &&
            host.GetProperty("PortBindings").GetProperty("80/tcp")[0].GetProperty("HostIp").GetString() == "127.0.0.1" &&
            body.GetProperty("ExposedPorts").TryGetProperty("53/udp", out _) &&
            host.GetProperty("Mounts")[0].GetProperty("ReadOnly").GetBoolean() &&
            host.GetProperty("Mounts")[1].GetProperty("Source").GetString() == "" &&
            host.GetProperty("NanoCpus").GetInt64() == 1500000000 &&
            host.GetProperty("LogConfig").GetProperty("Config").GetProperty("max-size").GetString() == "10m",
            "Standalone Engine request lost reviewed structured arguments.");
        foreach (var invalid in new[]
        {
            request with { Name = "RELAXKONOS-CA-other" }, request with { Name = network },
            request with { Image = "../images" }, request with { Arguments = null! },
            request with { Arguments = ["a\0b"] }, request with { Environment = ["HOME"] },
            request with { Environment = ["X=v", "X=other"] }, request with { Network = "host" },
            request with { Network = "none" }, request with { Network = "container:victim" },
            request with { Labels = ["RelaxKonOS.owner=value"] }, request with { Labels = ["com.docker.compose.project=p"] },
            request with { Ports = ["0:1"] }, request with { Ports = ["1000:65536"] }, request with { Ports = [null!] },
            request with { Mounts = ["/var/run/docker.sock:/data"] }, request with { Mounts = ["example:/a:/b"] },
            request with { Mounts = ["example:/a", "/a"] }, request with { Mounts = ["example:/a/../b"] },
            request with { Mounts = ["relaxkonos-ca-instance-data:/data"] }, request with { Mounts = [@"C:\host:/b"] },
            request with { Resources = new(double.NaN) }, request with { Resources = new(LogDriver: "plugin") },
            request with { Resources = new(LogDriver: "local", LogOptions: ["env=TEST"]) }
        })
            TestAssert.Assert(ContainerSpecification.Parse(invalid) == null, "Unsafe standalone create accepted.");
        var proof = new ContainerCreationSnapshot("demo", "demo", image, network, "volume", true, "revision");
        var id = new string('c', 64);
        var created = proof with { Id = id, Vacant = false };
        var record = new DockerChangeRecord<DockerContainerCreateRequest, ContainerCreationSnapshot>(
            Guid.NewGuid(), "owner", "target", "review", proof, ContainerCreationSnapshot.Evidence(request),
            DateTimeOffset.UtcNow, "acknowledged", null, id);
        TestAssert.Assert(record.CanVerify(created) && !record.CanVerify(created with { Id = network }) &&
            !record.CanVerify(created with { ImageId = "different" }) && !record.CanVerify(created with { NetworkId = id }) &&
            !record.CanVerify(created with { VolumeRevision = "different" }) && !record.CanVerify(null) &&
            !(record with { Phase = "dispatching" }).CanVerify(created) &&
            record.Change is { Arguments.Count: 0, Environment: null, Labels: null, Resources: null },
            "Unverified creation accepted or sensitive fields retained.");
        Console.WriteLine("PASS Docker standalone structured arguments and rejected host inputs.");
    }
}

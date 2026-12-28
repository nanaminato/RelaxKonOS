using System.Text.Json;
using System.Text.Json.Nodes;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.BackupRecovery;
using RelaxKonOS.Server.Docker;

internal static class DeploymentVolumeRecoveryChecks
{
    public static void Run()
    {
        var id = Guid.NewGuid();
        var cid = new string('a', 64);
        var labels = ApplicationDeploymentValidation.Labels(id, "app", Guid.NewGuid(), 1, Guid.NewGuid(),
            ApplicationDeploymentValidation.RoleVolume).Select(pair => pair.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
        var data = new ApplicationVolumeRecord("data", "/data", false);
        var cache = new ApplicationVolumeRecord("cache", "/cache", true);
        var name = ApplicationDeploymentValidation.VolumeName(id, data.Name);
        var mount = new JsonObject { ["Type"] = "volume", ["Name"] = name, ["Driver"] = "local",
            ["Source"] = "/local/data", ["Destination"] = "/data", ["RW"] = true };
        var volume = new JsonObject { ["Name"] = name, ["Driver"] = "local", ["Scope"] = "local",
            ["Mountpoint"] = "/local/data", ["CreatedAt"] = "2026-12-28T00:00:00Z", ["Options"] = null,
            ["Labels"] = JsonSerializer.SerializeToNode(labels) };

        DockerDeploymentMount Read(JsonObject binding, JsonObject facts) => DockerCliEngineService.DeploymentMount(
            JsonSerializer.SerializeToElement(binding), JsonSerializer.SerializeToElement(facts), [cid]);
        var first = Read(mount, volume);
        var second = first with { Name = ApplicationDeploymentValidation.VolumeName(id, cache.Name), Destination = "/cache", ReadOnly = true };
        string Stamp(params DockerDeploymentMount[] observed) =>
            DeploymentCatalogRecovery.VolumeReference(id, cid, [data, cache], [[cache], [data, cache]], observed);
        var stamp = Stamp(first, second);
        if (stamp != Stamp(second, first) || stamp == Stamp(first with { CreatedAt = "2026-12-28T00:01:00Z" }, second))
            throw new InvalidOperationException("Creation time must bind the descriptor independently of engine order.");

        Reject<ApplicationDeploymentException>(() => Stamp(first));
        Reject<ApplicationDeploymentException>(() => Stamp(first, second, second));
        Reject<ApplicationDeploymentException>(() => Stamp(first, first));
        foreach (var changed in new[] { first with { ContainerIds = [] }, first with { ContainerIds = [cid[..12]] },
            first with { ContainerIds = [cid, new string('b', 64)] }, first with { Destination = "/other" },
            first with { Name = "unowned" }, first with { ReadOnly = true }, first with { Labels = new Dictionary<string, string>() },
            first with { Labels = new Dictionary<string, string>(labels) { [ApplicationDeploymentValidation.RoleLabel] = "candidate" } },
            first with { Labels = new Dictionary<string, string>(labels) { [ApplicationDeploymentValidation.ApplicationIdLabel] = Guid.NewGuid().ToString() } } })
            Reject<ApplicationDeploymentException>(() => Stamp(changed, second));
        Reject<BackupRecoveryException>(() => DeploymentCatalogRecovery.VolumeReference(id, cid, [data], [[cache]], [first]));
        foreach (var property in new[] { "Type", "Name", "Driver", "Source", "RW" })
        {
            var other = mount.DeepClone().AsObject();
            other.Remove(property);
            Reject<DockerReadException>(() => Read(other, volume));
        }
        foreach (var property in new[] { "Driver", "Name", "Scope", "Mountpoint", "Options", "CreatedAt", "Labels" })
        {
            var other = volume.DeepClone().AsObject();
            other.Remove(property);
            Reject<DockerReadException>(() => Read(mount, other));
        }
        volume["Options"] = new JsonObject { ["type"] = "nfs" };
        Reject<DockerReadException>(() => Read(mount, volume));
        Console.WriteLine("Deployment descriptor volume identity, mount permissions, ownership, sharing and driver checks passed.");
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name} for inadmissible volume evidence.");
    }
}

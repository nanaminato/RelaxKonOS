using System.Text.Json;
using System.Text.Json.Nodes;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Docker;

internal static class RetainedVolumeChecks
{
    internal static void Capture(ApplicationDeploymentCatalogStore catalog, ApplicationDeploymentSecretStore secrets,
        ApplicationRecord sample, RevisionRecord published)
    {
        var id = sample.Id;
        var app = catalog.BindRuntime(id, ApplicationDeploymentValidation.ContainerName(id), new string('a', 64), null);
        var key = published.Volumes.Single().Name;
        var labels = ApplicationDeploymentValidation.Labels(id, app.Name, published.Id, published.Number,
            Guid.NewGuid(), ApplicationDeploymentValidation.RoleVolume)
            .Select(pair => pair.Split('=', 2)).ToDictionary(pair => pair[0], pair => pair[1]);
        var row = new JsonObject
        {
            ["Name"] = ApplicationDeploymentValidation.VolumeName(id, key),
            ["Driver"] = "local", ["Scope"] = "local", ["Mountpoint"] = "/local/data",
            ["Options"] = null, ["CreatedAt"] = "2026-12-20T00:00:00Z", ["Labels"] = JsonSerializer.SerializeToNode(labels)
        };
        DeploymentVolumeBinding Read(JsonObject value, string engine = "first") =>
            LocalDockerInventoryReader.DeploymentVolume(engine, id, key, JsonSerializer.SerializeToElement(value));
        var original = Read(row);
        var proof = secrets.ProtectVolume(original);
        Check(secrets.AuthenticVolume(original, proof) && !secrets.AuthenticVolume(Read(row, "other"), proof));
        catalog.RememberVolumes(app, [original], secrets);
        foreach (var field in new[] { "CreatedAt", "Mountpoint", "Labels" })
        {
            var copy = row.DeepClone().AsObject();
            if (field == "Labels") copy[field]![ApplicationDeploymentValidation.OperationLabel] = Guid.NewGuid().ToString();
            else copy[field] = field == "CreatedAt" ? "2026-12-20T00:00:01Z" : "/other";
            var changed = Read(copy);
            Check(changed != original && !secrets.AuthenticVolume(changed, proof));
            try { catalog.RememberVolumes(app, [changed], secrets); }
            catch (ApplicationDeploymentException) { continue; }
            throw new InvalidOperationException("Rebound a retained volume.");
        }
        foreach (var field in new[] { "Scope", "Driver", "Labels", "Options", "Name", "CreatedAt" })
        {
            var copy = row.DeepClone().AsObject();
            if (field == "Options") copy[field] = new JsonObject { ["type"] = "bind" };
            else if (field == "Labels") copy[field]!.AsObject().Remove(ApplicationDeploymentValidation.RoleLabel);
            else copy[field] = "different";
            try { Read(copy); }
            catch (DockerReadException) { continue; }
            throw new InvalidOperationException("Unverified volume accepted.");
        }
        Console.WriteLine("Deployment volumes checked original binding, changed daemon, same-name replacement, label drift and driver options.");
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Retained deployment volume check failed.");
    }
}

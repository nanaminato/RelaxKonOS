using System.Text.Json;
using System.Text.Json.Nodes;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Server.Stateless;

internal static class RetainedVolumeChecks
{
    internal static void CheckDetachedMounts()
    {
        const string source = "/volumes/cache/_data";
        static JsonElement Container(string path, string name = "cache", string type = "volume", string destination = "/cache") =>
            JsonSerializer.SerializeToElement(new { Id = "builder", Mounts = new[] {
                new { Type = type, Source = path, Name = name, Destination = destination } } });
        static LocalDockerInventoryReader.DetachedMounts Inventory() =>
            new(new Dictionary<string, string> { ["retained"] = "/volumes/retained/_data" });
        static void Refuse(Action action)
        {
            try { action(); }
            catch (DockerReadException) { return; }
            throw new InvalidOperationException("Unverified volume inventory was accepted.");
        }

        var paths = new Dictionary<string, string> { ["retained"] = "/var/lib/docker/volumes/retained/_data" };
        foreach (var sourcePath in new[] { @"D:\workspace\site", "D:/workspace/site" })
        {
            var bind = Container(sourcePath, type: "bind");
            Refuse(() => Inventory().Check(bind, true));
            var desktop = new LocalDockerInventoryReader.DetachedMounts(paths, desktopDrives: true);
            var guest = Container("/run/desktop/mnt/host/d/workspace/site", type: "bind");
            desktop.Check(guest, true);
            desktop.Check(bind, false);
            desktop.Check(guest, true);
            Check(desktop.Complete);
            var drift = new LocalDockerInventoryReader.DetachedMounts(paths, desktopDrives: true);
            drift.Check(bind, true);
            Refuse(() => drift.Check(Container("D:/other", type: "bind"), false));
        }
        foreach (var path in new[] { @"C:\..\data", "C:relative", "C:/a/./data", @"\\host\share", "C:/a:ads", "C:/a//b" })
            Refuse(() => new LocalDockerInventoryReader.DetachedMounts(paths, true).Check(Container(path, type: "bind"), true));
        Refuse(() => new LocalDockerInventoryReader.DetachedMounts(paths, true).Check(Container("C:/data"), true));
        Console.WriteLine("PASS Desktop drive binds require the Linux VM boundary and stable sources, malformed or remote paths refused.");

        var summary = Container("");
        var detail = Container(source);
        var mounts = Inventory();
        mounts.Check(summary, true);
        Check(!mounts.Complete);
        mounts.Check(detail, false);
        mounts.Check(summary, true);
        Check(!mounts.Complete);
        mounts.CheckVolume("cache", source);
        Check(mounts.Complete);
        Refuse(() => mounts.CheckVolume("cache", source));
        Refuse(() => Inventory().Check(Container("", "retained"), true));
        Refuse(() => Inventory().Check(Container("", type: "bind"), true));
        Refuse(() => Inventory().Check(Container("/volumes/retained/_data/sub", type: "bind"), true));
        foreach (var invalid in new[] { summary, Container("/volumes/retained"), Container(source, "other"),
                     Container(source, destination: "/drift"), Container(source, type: "bind") })
        {
            var mismatched = Inventory();
            mismatched.Check(summary, true);
            Refuse(() => mismatched.Check(invalid, false));
        }
        var changed = Inventory();
        changed.Check(summary, true);
        changed.Check(detail, false);
        Refuse(() => changed.Check(Container("", "other"), true));
        Refuse(() => changed.Check(Container("/elsewhere"), true));
        Refuse(() => changed.CheckVolume("cache", "/elsewhere"));
        Console.WriteLine("PASS unnamed source in volume summary requires consistent inspect and volume path, occupied or drifting mounts refused");
    }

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

    internal static void Retire(ApplicationDeploymentCatalogStore catalog, ApplicationDeploymentSecretStore secrets,
        CatalogRemovalReceipt receipt, BusinessRemovalScope scope, Func<ApplicationDeploymentCatalogStore> reopen)
    {
        static void Refuse(Action action)
        {
            try { action(); }
            catch (ApplicationDeploymentException) { return; }
            throw new InvalidOperationException("Unexpected volume removal authority.");
        }
        static string Plan() => $"uplan-{Guid.NewGuid():N}";
        var volume = catalog.RetainedVolumes(scope).Single();
        var id = receipt.ApplicationId;
        var key = volume.Key;
        var other = scope with { WorkspaceId = Guid.NewGuid() };
        Check(volume.ApplicationId == id && volume.InstanceRemovalPlanId == receipt.PlanId && volume.LastAttempt == null
            && catalog.RetainedVolumes(other).Length == 0 && catalog.RetainedVolumes(scope with { UserId = Guid.NewGuid() }).Length == 0);
        Refuse(() => catalog.SelectVolume(id, key, other, secrets));
        var selection = catalog.SelectVolume(id, key, scope, secrets);
        Refuse(() => catalog.BeginVolumeRemoval(selection with { InstancePlan = Plan() }, Plan(), scope, secrets));
        var pending = catalog.BeginVolumeRemoval(selection, Plan(), scope, secrets);
        catalog = reopen();
        Check(pending.Outcome == RetainedVolumeOutcome.Unverified && catalog.VolumeReceipt(id, key, pending.PlanId, scope) == pending
            && catalog.VolumeReceipt(id, key, pending.PlanId, other) == null);
        Refuse(() => catalog.SelectVolume(id, key, scope, secrets));
        Refuse(() => catalog.BeginVolumeRemoval(selection, Plan(), scope, secrets));
        var refused = catalog.FinishVolumeRemoval(selection.Binding, pending, RetainedVolumeOutcome.Rejected);
        Refuse(() => catalog.BeginVolumeRemoval(selection, Plan(), scope, secrets));
        selection = catalog.SelectVolume(id, key, scope, secrets);
        Check(selection.PreviousPlan == refused.PlanId);
        Refuse(() => catalog.BeginVolumeRemoval(selection, refused.PlanId, scope, secrets));
        var next = catalog.BeginVolumeRemoval(selection, Plan(), scope, secrets);
        Refuse(() => catalog.FinishVolumeRemoval(selection.Binding, pending, RetainedVolumeOutcome.Removed));
        var done = catalog.FinishVolumeRemoval(selection.Binding, next, RetainedVolumeOutcome.Removed);
        catalog = reopen();
        Check(catalog.RetainedVolumes(scope).Single().LastAttempt == done &&
            catalog.VolumeReceipt(id, key, refused.PlanId, scope) == refused &&
            catalog.VolumeReceipt(id, key, done.PlanId, scope with { SessionId = Guid.NewGuid() }) == done);
        Refuse(() => catalog.SelectVolume(id, key, scope, secrets));
        Refuse(() => catalog.BeginVolumeRemoval(selection, Plan(), scope, secrets));
        Console.WriteLine("Deployment volume receipts checked workspace, interrupted dispatch, refusal, stale approvals and terminal replay.");
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Retained deployment volume check failed.");
    }
}

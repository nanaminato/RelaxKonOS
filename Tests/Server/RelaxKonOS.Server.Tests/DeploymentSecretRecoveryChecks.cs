using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Docker;

internal static class DeploymentSecretRecoveryChecks
{
    public static void Run(string root)
    {
        var host = new TestHostEnvironment(root);
        var external = Directory.CreateDirectory(Path.Combine(root, "retained-secrets")).FullName;
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(external, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var options = new ApplicationDeploymentOptions { SecretDirectory = external, RootDirectory = "private-catalog" };
        var catalog = new ApplicationDeploymentCatalogStore(host, options);
        var keys = new EphemeralDataProtectionProvider();
        var secrets = new ApplicationDeploymentSecretStore(host, options, keys, catalog);
        var id = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var name = "APP_VALUE";
        var older = new ApplicationConfigRecord(name, true, secrets.Set(id, name, Guid.NewGuid().ToString()), null);
        var original = Guid.NewGuid().ToString();
        var entry = new ApplicationConfigRecord(name, true, secrets.Set(id, name, original), null);
        var directory = secrets.Materialize(id, revision, [entry]);
        var file = Path.Combine(directory, name);
        ApplicationDeploymentSecretStore.RecoveryEvidence Read(ApplicationDeploymentSecretStore store) =>
            store.CheckRecovery(id, revision, [entry], [entry, older]) ?? throw new InvalidOperationException();
        var proof = Read(secrets);
        if (proof.Source != directory || Read(new(host, options, keys, catalog)) != proof)
            throw new InvalidOperationException("Retained secret evidence was not stable.");
        Reject<ApplicationDeploymentException>(() => Read(new(host, options, new EphemeralDataProtectionProvider(), catalog)));
        Reject<ApplicationDeploymentException>(() => secrets.CheckRecovery(id, revision, [entry], [entry, older with { SecretVersion = 99 }]));
        File.WriteAllText(file, "changed");
        Reject<ApplicationDeploymentException>(() => Read(secrets));
        File.WriteAllText(file, original);
        File.WriteAllText(Path.Combine(directory, "extra"), "extra");
        Reject<ApplicationDeploymentException>(() => Read(secrets));
        File.Delete(Path.Combine(directory, "extra"));
        secrets.Set(id, name, Guid.NewGuid().ToString());
        if (Read(secrets).Reference == proof.Reference) throw new InvalidOperationException("Rotation retained old evidence.");
        File.Move(Path.Combine(external, "secrets.json"), Path.Combine(external, "offline"));
        Reject<ApplicationDeploymentException>(() => Read(secrets));

        const string destination = ApplicationDeploymentService.SecretsMountPath;
        var expected = new DockerDeploymentSecretMount(directory, destination, [name]);
        var mount = new JsonObject { ["Source"] = directory, ["Type"] = "bind", ["Destination"] = destination, ["RW"] = false };
        string pointer = name + "_FILE=" + destination + "/" + name;
        void Check(JsonObject source, params string[] env) => DockerCliEngineService.VerifySecretMount(
            JsonSerializer.SerializeToElement(source), JsonSerializer.SerializeToElement(new { Env = env }), expected);
        Check(mount, pointer);
        Reject<DockerReadException>(() => Check(mount));
        Reject<DockerReadException>(() => Check(mount, pointer, pointer));
        Reject<DockerReadException>(() => Check(mount, pointer + "-other"));
        foreach (var field in new[] { "Source", "Destination", "Type", "RW" })
        {
            var bad = mount.DeepClone().AsObject();
            bad.Remove(field);
            Reject<DockerReadException>(() => Check(bad, pointer));
        }
        mount["RW"] = true;
        Reject<DockerReadException>(() => Check(mount, pointer));
        Console.WriteLine("Deployment secret recovery checked retained versions, rotation, key loss, file drift and read-only bind evidence.");
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name} for inconsistent secret evidence.");
    }
}

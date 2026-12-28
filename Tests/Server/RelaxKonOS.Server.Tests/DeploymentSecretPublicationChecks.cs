using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Server.ApplicationDeployments;

internal static class DeploymentSecretPublicationChecks
{
    public static void Run(string root)
    {
        const string settled = """{"applications":[],"revisions":[],"receipts":[]}""";
        var stamp = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(settled)));
        var host = new TestHostEnvironment(Directory.CreateDirectory(root).FullName);
        var options = new ApplicationDeploymentOptions { RootDirectory = "catalog" };
        var directory = Directory.CreateDirectory(Path.Combine(root, options.RootDirectory)).FullName;
        var path = Path.Combine(directory, "catalog.json");
        var active = Path.Combine(directory, "secrets.json");
        var keys = new EphemeralDataProtectionProvider();
        var id = Guid.NewGuid();
        var original = Guid.NewGuid().ToString();
        var changed = Guid.NewGuid().ToString();
        var initial = new ApplicationDeploymentSecretStore(host, options, keys, new(host, options));
        initial.Set(id, "FIRST", original);
        var before = File.ReadAllBytes(active);

        ApplicationDeploymentSecretStore Open(string ticket, bool reject = false, bool wrongKeys = false)
        {
            var pending = JsonNode.Parse(settled)!.AsObject();
            pending["secretPublication"] = ticket;
            File.WriteAllText(path, pending.ToJsonString());
            var catalog = new ApplicationDeploymentCatalogStore(host, options);
            Reject(() => catalog.ReadApplications());
            var store = new ApplicationDeploymentSecretStore(host, options,
                wrongKeys ? new EphemeralDataProtectionProvider() : keys, catalog);
            if (reject)
            {
                Reject(() => catalog.ReadApplications());
                Reject(() => store.Set(id, "FIRST", original));
                Check(File.ReadAllText(path) == pending.ToJsonString());
            }
            else
            {
                Check(catalog.ReadApplications().Length == 0 && File.ReadAllText(path) == settled);
                Check(store.Reveal(id, "FIRST", 1) == original);
            }
            return store;
        }

        (string Prepared, string Published, string Stage) Interrupt(ApplicationDeploymentSecretStore store, string hash)
        {
            string prepared = "", published = "";
            Reject(() => store.WithDefinition(() =>
            {
                Check(store.Set(id, "FIRST", changed) == 2 && store.Set(id, "SECOND", changed) == 1);
                store.Publish(stamp, hash, value => prepared = value, value =>
                {
                    published = value;
                    throw new IOException();
                });
                throw new InvalidOperationException();
            }));
            var stage = Directory.GetFiles(directory, "*.stage").Single();
            Check(prepared.Length > 0 && published.Length > 0 && !File.ReadAllText(stage).Contains(changed));
            Check(File.ReadAllBytes(active).SequenceEqual(before));
            return (prepared, published, stage);
        }

        var first = Interrupt(initial, new string('0', 64));
        Open(first.Published, reject: true); // Valid ticket for a different catalog.
        Open(first.Prepared, reject: true, wrongKeys: true);
        var stageBytes = File.ReadAllBytes(first.Stage);
        File.WriteAllBytes(first.Stage, [1]);
        Open(first.Prepared, reject: true);
        Check(File.ReadAllBytes(first.Stage).SequenceEqual(new byte[] { 1 }));
        File.WriteAllBytes(first.Stage, stageBytes);
        var retry = Open(first.Prepared);
        Check(!File.Exists(first.Stage) && File.ReadAllBytes(active).SequenceEqual(before));
        Check(!retry.Has(id, "FIRST", 2) && !retry.Has(id, "SECOND", 1));
        retry = Open(first.Prepared); // Already rolled back.
        var second = Interrupt(retry, stamp);
        File.WriteAllBytes(active, [2]);
        Open(second.Published, reject: true);
        Check(File.Exists(second.Stage) && File.ReadAllBytes(active).SequenceEqual(new byte[] { 2 }));
        File.WriteAllBytes(active, before);
        var expected = File.ReadAllBytes(second.Stage);
        var reopened = Open(second.Published);
        Check(!File.Exists(second.Stage) && File.ReadAllBytes(active).SequenceEqual(expected));
        Check(reopened.Reveal(id, "FIRST", 2) == changed && reopened.Reveal(id, "SECOND", 1) == changed);
        Check(Open(second.Published).Version(id, "FIRST") == 2); // Already promoted.
        Open(second.Prepared, reject: true);
        Check(File.ReadAllBytes(active).SequenceEqual(expected));
        Console.WriteLine("Deployment credential batches checked both commit decisions, replay, drift and key loss.");
    }

    private static void Check(bool result)
    {
        if (!result) throw new InvalidOperationException("Invalid deployment publication state.");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (ApplicationDeploymentException) { return; }
        throw new InvalidOperationException("Unsettled deployment publication was accepted.");
    }
}

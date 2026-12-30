using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.ServerModule.Certificates.Contracts;
using static TestAssert;

internal static class CertificateRemovalChecks
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string link, string existing, nint security);
    [DllImport("libc", EntryPoint = "link")]
    private static extern int Link(string existing, string link);

    internal static async Task VerifyRefusalAsync(CertificateManager manager, CertificateOperationStore ledger,
        KestrelCertificateRegistry registry, StoredCertificate record, string storage)
    {
        var id = record.Id;
        var root = Path.Combine(storage, id.ToString("D"));
        var version = Path.Combine(root, "versions", record.Version);
        var key = Path.Combine(version, "private.key");
        var original = registry.Select(record.PrimaryDomain);
        var revision = (await manager.GetAsync(id, default))!.DeletionReview!.Revision;
        var savedKey = File.ReadAllBytes(key);
        async Task Refuse()
        {
            var request = await manager.DeleteAsync(id, Guid.NewGuid().ToString("N"), new(true, revision), "alice", default);
            var result = await TestOperations.WaitForCertificateOperationAsync(ledger, request.OperationId);
            Assert(result is { State: CertificateOperationState.Failed, ProblemCode: "certificate.material_unavailable" }
                && original != null && registry.Select(record.PrimaryDomain) == original
                && registry.Select(null) == original && original.TargetCertificate.HasPrivateKey
                && File.ReadAllBytes(key).SequenceEqual(savedKey) && File.Exists(Path.Combine(root, "current.json")),
                "Refused removal lost a binding or changed the material.");
        }

        foreach (var folder in new[] { root, Path.Combine(root, "versions"), version })
        {
            var extra = Path.Combine(folder, ".unrelated");
            File.WriteAllText(extra, "outside the certificate");
            await Refuse();
            Assert(File.ReadAllText(extra) == "outside the certificate", "Unexpected material was removed.");
            File.Delete(extra);
        }

        var alias = Path.Combine(storage, "alias");
        Assert(OperatingSystem.IsWindows() ? CreateHardLinkW(alias, key, 0) : Link(key, alias) == 0,
            "Could not construct the material alias fixture.");
        try { await Refuse(); }
        finally { File.Delete(alias); }

        var stable = Path.Combine(root, "nginx-private.key");
        File.WriteAllText(stable, CertificateChecks.CreateMaterial(Guid.NewGuid(), "elsewhere.test").PrivateKeyPem);
        try { await Refuse(); }
        finally { File.WriteAllBytes(stable, savedKey); }
        var duplicate = Path.Combine(version, "certificate.pem");
        File.AppendAllText(duplicate, "unrecognized");
        try { await Refuse(); }
        finally { File.Copy(Path.Combine(version, "fullchain.pem"), duplicate, true); }
        Console.WriteLine("PASS certificate unknown entries, hard link, Nginx key and chain drift retained Kestrel and material");
    }

    internal static async Task VerifyRegistrationAsync(string root)
    {
        Directory.CreateDirectory(root);
        var db = Path.Combine(root, "host.db");
        var env = new TestHostEnvironment(root);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Storage:Provider"] = "sqlite", ["Storage:DatabasePath"] = db }).Build();
        var options = new CertificateOptions { StorageRoot = Path.Combine(root, "material") };
        FileCertificateStore Open() => new(env, options, new CertificateMetadataRepository(env, config));
        using var connection = new SqliteConnection("Data Source=" + db);
        await HostGlobalMigrationRunner.MigrateAsync(connection.ConnectionString, default);
        try
        {
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            const string name = "register.example.test";
            var store = Open();
            await store.SaveAsync(CertificateChecks.CreateMaterial(first, name), default);
            var original = (await store.GetAsync(first, default))!;
            var conflict = CertificateChecks.CreateMaterial(second, name);
            try { await Open().SaveAsync(conflict, default); throw new Exception("Duplicate primary name was admitted."); }
            catch (CertificateOperationException e) when (e.ProblemCode == "certificate.primary_domain_conflict") { }
            Assert(!Directory.Exists(Path.Combine(options.StorageRoot, second.ToString("D"))) &&
                (await Open().GetAsync(first, default))?.Version == original.Version &&
                await Open().GetNginxPathsAsync(first, default) != null, "Conflict wrote files or changed the registered leaf.");

            // A separate reader must see the committed version until file publication succeeds.
            var writer = new CertificateMetadataRepository(env, config);
            var interrupted = new IOException("Simulate interrupted publication.");
            try
            {
                await writer.SaveAsync(original with { Version = Guid.NewGuid().ToString("N") }, async () =>
                {
                    Assert((await Open().GetAsync(first, default))?.Version == original.Version,
                        "A reader observed the candidate before file publication.");
                    throw interrupted;
                }, default);
                throw new Exception("Interrupted update was committed.");
            }
            catch (IOException e) when (e == interrupted) { }
            Assert((await Open().GetAsync(first, default))?.Version == original.Version,
                "Failed publication replaced the previously committed version.");
            Console.WriteLine("PASS independent SQLite reader observed original version before and after failed publication");

            // A file-only store provides a valid complete index and key without a committed SQLite row.
            var files = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Storage:Provider"] = "memory" }).Build();
            var disk = new FileCertificateStore(env, options, new CertificateMetadataRepository(env, files));
            await disk.SaveAsync(conflict, default);
            var reopened = Open();
            Assert(await disk.GetAsync(second, default) != null && await reopened.GetAsync(second, default) == null &&
                await reopened.LoadCurrentAsync(second, default) == null && await reopened.GetNginxPathsAsync(second, default) == null,
                "An unregistered material index reappeared by ID.");
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM certificate_records";
            await command.ExecuteNonQueryAsync();
            Assert((await Open().ListAsync(default)).Count == 0 && (await disk.ListAsync(default)).Count == 2,
                "An empty SQLite store discovered unregistered files or destroyed them.");

            var blocked = Guid.NewGuid();
            var path = Path.Combine(options.StorageRoot, blocked.ToString("D"));
            File.WriteAllText(path, "retain");
            try { await reopened.SaveAsync(CertificateChecks.CreateMaterial(blocked, name), default); throw new Exception("Expected blocked output."); }
            catch (IOException) { }
            Assert((await Open().ListAsync(default)).Count == 0 && File.ReadAllText(path) == "retain",
                "A failed material write committed a phantom row or changed the blocking file.");
            Console.WriteLine("PASS SQLite certificate duplicate refused before disk, unregistered indexes ignored after reopen and empty ledger, failed write rolled back");
        }
        finally { SqliteConnection.ClearPool(connection); }
    }

    internal static async Task VerifyPersistentAsync(string root, string provider)
    {
        Directory.CreateDirectory(root);
        var db = Path.Combine(root, "host.db");
        var environment = new TestHostEnvironment(root);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Storage:Provider"] = provider, ["Storage:DatabasePath"] = db }).Build();
        var options = new CertificateOptions { StorageRoot = Path.Combine(root, "material"), VersionRetentionCount = 2 };
        var repository = new CertificateMetadataRepository(environment, config);
        var store = new FileCertificateStore(environment, options, repository);
        var sites = new WebServerMetadataRepository(environment, config);
        var deployments = new CertificateDeploymentRepository(environment, config);
        var text = "Data Source=" + db;
        await HostGlobalMigrationRunner.MigrateAsync(text, default);
        using var connection = new SqliteConnection(text);
        try
        {
            var id = Guid.NewGuid();
            var directory = Path.Combine(options.StorageRoot, id.ToString("D"));
            var versions = Path.Combine(directory, "versions");
            var created = DateTimeOffset.UtcNow;
            async Task<StoredCertificate> Issue()
            {
                await store.SaveAsync(CertificateChecks.CreateMaterial(id, "removal.example.test") with { CreatedAt = created }, default);
                return await repository.GetAsync(id, default) ?? throw new InvalidOperationException("Certificate missing from SQLite after registration.");
            }

            var first = await Issue();
            var marker = Path.Combine(versions, first.Version, "unmanaged.conf");
            File.WriteAllText(marker, "retain");
            var second = await Issue();
            var unexpected = Path.Combine(versions, "operator");
            Directory.CreateDirectory(unexpected);
            var record = await Issue();
            Assert(File.ReadAllText(marker) == "retain" && Directory.GetDirectories(versions).Length == 4 &&
                File.Exists(Path.Combine(versions, second.Version, "private.key")) && Directory.Exists(unexpected),
                "Version retention swept an unknown file or dropped the last good rollback.");
            Directory.Delete(unexpected);
            File.Delete(marker);
            await deployments.RecordKestrelAsync(record, true, null, default, makeDefault: true);
            using var registry = new KestrelCertificateRegistry();
            KestrelCertificateSelectorSnapshot Selector() => registry.Snapshot(id);
            async Task<CertificateDeletionReviewDto?> Review() => await store.ReviewDeletionAsync(record, Selector(), default);
            var review = (await Review())!;
            Assert(review.VersionCount == 3 && review.Revision.Length == 64 && review == await Review(),
                "Repeated reads did not bind the same versions.");
            async Task Refuse(StoredCertificate expected, string problem = "certificate.material_unavailable")
            {
                try
                {
                    await store.DeleteAsync(expected, review.Revision, Selector, default);
                    throw new InvalidOperationException("Unverified deletion succeeded.");
                }
                catch (CertificateOperationException ex) when (ex.ProblemCode == problem) { }
                Assert((await deployments.ListKestrelAsync(default)).Single().IsDefault &&
                    (await repository.GetAsync(id, default))?.Version == record.Version &&
                    Directory.GetDirectories(versions).Length == 3 && File.Exists(Path.Combine(directory, "current.json")),
                    "A rejected deletion changed material or deployment state.");
            }

            await Refuse(first);
            await deployments.RecordKestrelAsync(record, true, null, default, makeDefault: true);
            await Refuse(record, "certificate.removal_changed");
            Assert(await Review() != review, "Kestrel deployment revision did not invalidate the review.");
            review = (await Review())!;
            var rebound = await store.LoadKestrelVersionAsync(id, record.Version, default);
            Assert(registry.Activate(id, rebound!, record.Domains), "Could not activate test selector.");
            await Refuse(record, "certificate.removal_changed");
            registry.Deactivate(id);
            var oldKey = Path.Combine(versions, first.Version, "private.key");
            File.Copy(oldKey, oldKey + ".temp");
            File.Move(oldKey + ".temp", oldKey, true);
            await Refuse(record, "certificate.removal_changed");
            review = (await Review())!;
            await sites.SetBindingAsync("instance", "site", new("instance", "site", id, new string('a', 64)), default);
            await Refuse(record);
            Assert(await Review() == null, "A referenced certificate was offered for deletion.");
            Assert((await sites.BindingsAsync(id, default)).Count == 1, "Lost a live Nginx reference.");
            await sites.SetBindingAsync("instance", "site", null, default);
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE certificate_records SET primary_domain='edited.example.test'";
            command.ExecuteNonQuery();
            await Refuse(record);
            await repository.SaveAsync(record, () => Task.CompletedTask, default);

            var other = Guid.NewGuid();
            await store.SaveAsync(CertificateChecks.CreateMaterial(other, "other.example.test"), default);
            var otherMaterial = CertificateChecks.CreateMaterial(other, "other.example.test");
            var firstOther = (await repository.GetAsync(other, default))!;
            for (var i = 0; i < 2; ++i)
                await store.SaveAsync(otherMaterial with { CreatedAt = firstOther.CreatedAt }, default);
            Assert(Directory.GetDirectories(Path.Combine(options.StorageRoot, other.ToString("D"), "versions")).Length == 2,
                "Recognized old versions were not pruned.");
            var sibling = Path.Combine(options.StorageRoot, "account.key");
            File.WriteAllText(sibling, "keep");
            await Refuse(record, "certificate.removal_changed");
            await store.DeleteAsync(record, (await Review())!.Revision, Selector, default);
            Assert(!Directory.Exists(directory) && await repository.GetAsync(id, default) == null &&
                (await deployments.ListKestrelAsync(default)).Count == 0 && File.ReadAllText(sibling) == "keep" &&
                await repository.GetAsync(other, default) != null && Directory.Exists(Path.Combine(options.StorageRoot, other.ToString("D"))),
                "Removal left selected versions or crossed the certificate boundary.");
            Console.WriteLine("PASS SQLite certificate version, metadata, Nginx binding, retention and exact multi-version removal");
        }
        finally { SqliteConnection.ClearPool(connection); }
    }
}

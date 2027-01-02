using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Storage.Sqlite;

internal static class ReviewedComposeDeploymentChecks
{
    internal static async Task RunAsync(DockerReadGrant grant, DockerComposeSources sources,
        ComposeDeployIntent intent, IComposePreviewRenderer renderer, TimeProvider clock)
    {
        var directory = Directory.CreateTempSubdirectory("docker-journal-");
        try
        {
            var path = Path.Combine(directory.FullName, "host;test.db");
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Storage:Provider"] = "sqlite", ["Storage:DatabasePath"] = path }).Build();
            var keys = directory.CreateSubdirectory("keys");
            var host = new Host();
            bool allowed = true;
            Task<bool> Can(DockerReadGrant g, CancellationToken token) => Task.FromResult(allowed);
            ComposeDeploymentJournal Journal() => new(config, new TestHostEnvironment(directory.FullName),
                DataProtectionProvider.Create(keys), clock);
            ReviewedComposeDeployment Open() => new(Journal(), sources, renderer, host, clock, Can, token => Can(grant, token));
            var service = Open();
            var id = Guid.NewGuid();
            try { await service.ApplyAsync(grant, id, intent, default); throw new Exception("Missing journal accepted"); }
            catch (SqliteException) { }
            TestAssert.Assert(!File.Exists(path) && host.Writes == 0, "Missing storage initialized during submission");

            var connection = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
            await HostGlobalMigrationRunner.MigrateAsync(connection, default);
            await HostGlobalMigrationRunner.MigrateAsync(connection, default);
            var revoked = Guid.NewGuid();
            var rejected = await sources.PreviewAsync(grant, intent.Target, intent.SourceRef, Can, renderer, default);
            var rejectedIntent = intent with { ReviewId = rejected.ReviewId! };
            host.BeforeLaunch = () => allowed = false;
            try { await service.ApplyAsync(grant, revoked, rejectedIntent, default); throw new Exception("Revoked launch executed"); }
            catch (UnauthorizedAccessException) { }
            host.BeforeLaunch = null;
            allowed = true;
            TestAssert.Assert((await service.GetAsync(grant, revoked, default))?.Phase == ComposePhase.NotDispatched &&
                host.Writes == 0, "Failed launch retained Engine reservation or dispatched");
            await Reject(() => service.ApplyAsync(grant, Guid.NewGuid(), rejectedIntent, default), "docker.operation_conflict");
            using var request = new CancellationTokenSource();
            var first = service.ApplyAsync(grant, id, intent, request.Token);
            if (await Task.WhenAny(host.Started.Task, first).WaitAsync(TimeSpan.FromSeconds(10)) == first)
                throw new Exception("Submission returned before dispatch: " + (await first).Phase);
            try
            {
                LocalEngineWriteChecks.DenyBuild();
                var replay = await Open().ApplyAsync(grant, id, intent, default);
                TestAssert.Assert(replay.Phase == ComposePhase.Dispatching && host.Writes == 1, "Live retry dispatched twice");
                TestAssert.Assert(await Open().ReconcileAsync(grant, id, default) == replay && host.Reads == 0,
                    "Reconciliation raced a live dispatch");
                await Reject(() => service.ApplyAsync(grant, id, intent with { ReviewId = "another" }, default),
                    "docker.operation_conflict");
                var other = await sources.PreviewAsync(grant, intent.Target, intent.SourceRef, Can, renderer, default);
                await Reject(() => Open().ApplyAsync(grant, Guid.NewGuid(), intent with { ReviewId = other.ReviewId! }, default),
                    "docker.engine_busy");
            }
            finally
            {
                request.Cancel();
                allowed = false;
                host.Release.SetResult();
            }
            var lost = await first;
            allowed = true;
            TestAssert.Assert(host.Reads == 1, "Request cancellation stopped independent readback.");
            Console.WriteLine("PASS Compose dispatched worker recorded completion and attempted readback after request cancellation and revocation.");
            TestAssert.Assert(lost.Phase == ComposePhase.Unconfirmed && host.Writes == 1, "Lost acknowledgement reported success");
            var fresh = Open();
            var reconnect = grant with { Generation = Guid.NewGuid() };
            TestAssert.Assert(await fresh.GetAsync(reconnect, id, default) == lost &&
                await fresh.ApplyAsync(reconnect, id, intent, default) == lost, "Replay required a live source or resubmitted");
            try
            {
                await fresh.GetAsync(grant with { Scope = grant.Scope with { SubjectId = Guid.NewGuid() } }, id, default);
                throw new Exception("Foreign receipt disclosed");
            }
            catch (UnauthorizedAccessException) { }
            allowed = false;
            try { await fresh.GetAsync(grant, id, default); throw new Exception("Revoked lookup accepted"); }
            catch (UnauthorizedAccessException) { }
            allowed = true;
            TestAssert.Assert(await fresh.ReconcileAsync(grant, id, default) == lost, "Unknown readback promoted to success");
            var entry = await Journal().FindAsync(grant, id, intent, default) ?? throw new Exception("Missing journal");
            var proof = entry.Completion ?? throw new Exception("Missing completion");
            TestAssert.Assert(!((proof with { Operation = Guid.NewGuid() }).Matches(grant, entry)) &&
                !((proof with { Fingerprint = "other" }).Matches(grant, entry)) &&
                !((proof with { Members = [proof.Members[0], proof.Members[0]] }).Matches(grant, entry)) &&
                !((proof with { Members = proof.Members.Skip(1).ToArray() }).Matches(grant, entry)),
                "Foreign or incomplete receipt accepted");
            foreach (var drift in new[] { "engine", "replacement", "image", "mount",
                "port", "stopped", "missing", "extra", "recreated-volume", "missing-volume", "shared" })
            {
                host.Inventory.Drift = drift;
                TestAssert.Assert(await fresh.ReconcileAsync(grant, id, default) == lost && host.Writes == 1,
                    "Unproven readback accepted: " + drift);
            }
            host.Inventory.Drift = "";
            for (var boundary = 1; boundary <= 4; boundary++)
            {
                int reads = 0;
                host.Inventory.OnRead = () => { if (++reads == boundary) allowed = false; };
                try
                {
                    await fresh.ReconcileAsync(grant, id, default);
                    throw new Exception("Revoked volume readback accepted.");
                }
                catch (UnauthorizedAccessException) { }
                allowed = true;
                TestAssert.Assert(reads == boundary && host.Writes == 1 && await fresh.GetAsync(grant, id, default) == lost,
                    "Revoked volume readback advanced or continued.");
            }
            host.Inventory.OnRead = null;
            Console.WriteLine("PASS Compose volume receipt stopped at each of four reads and preserved unconfirmed state.");
            var verified = await fresh.ReconcileAsync(grant, id, default);
            TestAssert.Assert(verified?.Phase == ComposePhase.Verified &&
                await Open().ApplyAsync(grant, id, intent, default) == verified && host.Writes == 1,
                "Reconciliation dispatched again or lost the receipt");
            await Reject(() => fresh.ApplyAsync(grant, Guid.NewGuid(), intent, default), "docker.operation_conflict");
            var bytes = System.Text.Encoding.UTF8.GetString(await File.ReadAllBytesAsync(path));
            TestAssert.Assert(!bytes.Contains("private-one") && !bytes.Contains(intent.ReviewId) &&
                !bytes.Contains(intent.SourceRef) && !bytes.Contains("worker"), "Journal disclosed source or members");
            using (var db = new SqliteConnection(connection))
            {
                await db.OpenAsync();
                using var command = db.CreateCommand();
                command.CommandText = "UPDATE docker_compose_operations SET generation=generation+1";
                await command.ExecuteNonQueryAsync();
            }
            try { await fresh.ApplyAsync(grant, id, intent, default); throw new Exception("Damaged journal accepted"); }
            catch (InvalidDataException) { }
            using (var db = new SqliteConnection(connection))
            {
                await db.OpenAsync();
                using var command = db.CreateCommand();
                command.CommandText = """
                    UPDATE docker_compose_operations SET generation=generation-1,
                        protected_record=zeroblob(length(protected_record))
                    """;
                await command.ExecuteNonQueryAsync();
            }
            try { await fresh.ReconcileAsync(grant, id, default); throw new Exception("Tampered completion accepted"); }
            catch (System.Security.Cryptography.CryptographicException) { }
            TestAssert.Assert(host.Writes == 1, "Damaged journal caused replay");
            Console.WriteLine("PASS Compose durable reservation, concurrent replay, lost reply, scoped lookup and read-only recovery.");
        }
        finally { directory.Delete(true); }
    }

    private static async Task Reject(Func<Task> action, string reason)
    {
        try { await action(); }
        catch (DockerReadException error) when (error.ProblemCode == reason) { return; }
        throw new Exception("Expected " + reason);
    }

    private sealed class Host : IReviewedComposeHost
    {
        internal int Writes;
        internal Action? BeforeLaunch;
        internal int Reads;
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<ComposeCompletion> DispatchAsync(DockerReadGrant grant, Guid operation, VerifiedComposeCandidate candidate,
            Func<CancellationToken, Task<bool>> canObserve, Func<CancellationToken, Task> beginDispatch, CancellationToken ct)
        {
            BeforeLaunch?.Invoke();
            if (!await canObserve(ct)) throw new UnauthorizedAccessException();
            await beginDispatch(ct);
            Interlocked.Increment(ref Writes);
            Started.TrySetResult();
            await Release.Task.WaitAsync(ct);
            Inventory.Drift = "missing";
            return Inventory.Complete(grant, operation, candidate);
        }
        internal readonly ComposeReadbackFixture Inventory = new();
        public IDockerInventoryReader OpenInventory(DockerReadGrant grant)
        {
            if (++Reads == 1) throw new IOException("Lost readback");
            return Inventory;
        }
    }
}

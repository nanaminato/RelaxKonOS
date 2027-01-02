using RelaxKonOS.ServerModule.Certificates.Contracts;

internal static class CertificateOperationReplayChecks
{
    internal static async Task RunAsync(string root)
    {
        Directory.CreateDirectory(root);
        await VerifyAttemptRecoveryAsync(Path.Combine(root, "failed"), true, "sqlite");
        await VerifyAttemptRecoveryAsync(Path.Combine(root, "success"), false, "sqlite");
        await VerifyAttemptRecoveryAsync(Path.Combine(root, "blank-provider"), true, " ");
        Console.WriteLine("PASS blank storage provider retains SQLite renewal and journal replay");
        var environment = new TestHostEnvironment(root);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Provider"] = "files" }).Build();
        var options = new CertificateOptions { StorageRoot = Path.Combine(root, "material"), ChallengeRoot = Path.Combine(root, "challenges") };
        var challengeFiles = new FileHttp01ChallengeStore(options);
        var metadata = new CertificateMetadataRepository(environment, configuration);
        var certificates = new FileCertificateStore(environment, options, metadata);
        var journal = new HostOperationJournal(environment, configuration);
        var attempts = new CertificateRenewalAttemptRepository(environment, configuration, options);
        async Task<CertificateOperationStore> CreateAsync()
        {
            var ledger = new CertificateOperationStore(environment, journal, certificates, attempts, NullLogger<CertificateOperationStore>.Instance,
                new TestResidentBackgroundLeases(), challengeFiles);
            await ledger.StartAsync(CancellationToken.None); return ledger;
        }
        var directory = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
        var sentinels = new[] { "certificate-operations.json.tmp", "certificate-renewal-runs.json.tmp" }
            .Select(name => Path.Combine(directory, name)).ToArray();
        foreach (var path in sentinels) await File.WriteAllTextAsync(path, "untouched");
        var store = await CreateAsync();
        var executions = 0;
        Task<string> Action(CancellationToken _) { Interlocked.Increment(ref executions); return Task.FromResult(""); }
        var firstId = Guid.NewGuid();
        var first = await store.StartAsync("same-key", firstId, "issue", "alice", Action, CancellationToken.None, CancellationToken.None);
        var second = await store.StartAsync("same-key", Guid.NewGuid(), "issue", "alice", Action, CancellationToken.None, CancellationToken.None);
        TestAssert.Assert(first.OperationId == second.OperationId && second.CertificateId == firstId, "Creation replay must preserve original operation and certificate IDs.");
        await TestOperations.WaitForCertificateOperationAsync(store, first.OperationId);
        TestAssert.Assert(executions == 1, "Creation replay ran a second action.");
        var selfSigned = await store.StartAsync("same-key", Guid.NewGuid(), "create-self-signed", "alice", Action, CancellationToken.None, CancellationToken.None);
        var selfSignedReplay = await store.StartAsync("same-key", Guid.NewGuid(), "create-self-signed", "alice", Action, CancellationToken.None, CancellationToken.None);
        TestAssert.Assert(selfSigned.OperationId == selfSignedReplay.OperationId && selfSignedReplay.CertificateId == selfSigned.CertificateId, "Self-signed replay duplicated creation.");
        var otherActor = await store.StartAsync("same-key", Guid.NewGuid(), "issue", "bob", Action, CancellationToken.None, CancellationToken.None);
        TestAssert.Assert(otherActor.OperationId != first.OperationId, "Request identity crossed actors.");
        var targetA = await store.StartAsync("same-key", firstId, "delete", "alice", Action, CancellationToken.None, CancellationToken.None);
        var targetB = await store.StartAsync("same-key", Guid.NewGuid(), "delete", "alice", Action, CancellationToken.None, CancellationToken.None);
        TestAssert.Assert(targetA.OperationId != targetB.OperationId, "Target-specific actions must retain target identity.");
        foreach (var operation in new[] { selfSigned, otherActor, targetA, targetB }) await TestOperations.WaitForCertificateOperationAsync(store, operation.OperationId);
        var afterRestart = await CreateAsync();
        var recovered = await afterRestart.StartAsync("same-key", Guid.NewGuid(), "issue", "alice", Action, CancellationToken.None, CancellationToken.None);
        TestAssert.Assert(recovered.OperationId == first.OperationId && recovered.CertificateId == firstId && executions == 5, "Durable creation replay lost request identity after reopening the ledger.");

        var db = Path.Combine(root, "journal.db");
        try { await VerifyHistoryAsync(root, environment, first, firstId); }
        finally
        {
            using var pool = new Microsoft.Data.Sqlite.SqliteConnection(
                new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = db }.ToString());
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(pool);
        }
        var runs = new CertificateRenewalRunRepository(environment);
        var now = DateTimeOffset.UtcNow;
        var slot = (await runs.BeginDueAsync(now, store, default))!;
        var runId = slot.Id;
        var resumed = await new CertificateRenewalRunRepository(environment).BeginDueAsync(now.AddDays(2), store, default);
        TestAssert.Assert(resumed is not null && resumed.Id == runId && resumed.RequestKey == slot.RequestKey,
            "A scan interrupted across a date change must reopen the same persisted slot and admission key.");
        var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var renewalId = Guid.NewGuid();
        var pending = await store.StartAsync(slot.RequestKey, renewalId, "renew", "renewal-worker", _ => release.Task, CancellationToken.None, CancellationToken.None);
        TestAssert.Assert((await store.GetRenewalsForScanAsync(slot.RequestKey, [], default)).Single().OperationId == pending.OperationId,
            "The original operation must be discoverable before the scan links it.");
        var offline = new CertificateRenewalRunRepository(environment, offline: true);
        var schedulePath = Path.Combine(directory, "certificate-renewal-runs.json");
        async Task RejectTransferAsync(DateTimeOffset due)
        {
            var original = await File.ReadAllBytesAsync(schedulePath);
            try { await offline.BeginDueAsync(due, store, default); throw new Exception("Unverified handoff accepted."); }
            catch (InvalidDataException) { }
            var actual = await File.ReadAllBytesAsync(schedulePath);
            TestAssert.Assert(original.SequenceEqual(actual),
                "Failed transfer changed the prior owner or scan.");
        }
        await RejectTransferAsync(now); // Queued before the operation was attached.
        var rejectedId = Guid.NewGuid();
        await runs.AddAsync(runId, renewalId, pending.OperationId, CancellationToken.None);
        await runs.AddAsync(runId, renewalId, pending.OperationId, CancellationToken.None);
        await runs.AddAsync(runId, rejectedId, Guid.Empty, CancellationToken.None);
        await runs.AddAsync(runId, rejectedId, Guid.Empty, CancellationToken.None);
        await runs.EndAsync(runId, now, CancellationToken.None);
        var running = (await runs.ListAsync(store, CancellationToken.None)).Single(r => r.RunId == runId);
        TestAssert.Assert(running.Pending == 1 && running.Succeeded == 0 && running.Failed == 1 && running.CompletedAt is null,
            "Renewal scans must deduplicate operations and keep pending tasks separate from outcomes.");
        await RejectTransferAsync(now.AddDays(1)); // Scan ended while renewal still running.
        release.SetResult("");
        await TestOperations.WaitForCertificateOperationAsync(store, pending.OperationId);
        var reopenedRuns = new CertificateRenewalRunRepository(environment);
        var completed = (await reopenedRuns.ListAsync(await CreateAsync(), CancellationToken.None)).Single(r => r.RunId == runId);
        TestAssert.Assert(completed.Succeeded == 1 && completed.Failed == 1 && completed.Pending == 0 && completed.CompletedAt is not null,
            "Renewal run boundaries and final counts must survive reopening both ledgers.");
        var day = now.AddDays(1);
        var completedScan = await File.ReadAllTextAsync(schedulePath);
        foreach (var substitution in new[] { Guid.NewGuid(), first.OperationId })
        {
            var damaged = completedScan.Replace(pending.OperationId.ToString(), substitution.ToString());
            TestAssert.Assert(damaged != completedScan, "No attached receipt to replace.");
            await File.WriteAllTextAsync(schedulePath, damaged);
            try
            {
                await RejectTransferAsync(day);
                try { await runs.ListAsync(store, default); throw new Exception("Missing renewal counted as complete."); }
                catch (InvalidDataException) { }
            }
            finally { await File.WriteAllTextAsync(schedulePath, completedScan); }
        }
        for (var index = 0; index < 6; index++)
        {
            var renewal = await store.StartAsync("history-" + index, renewalId, "renew", "alice", Action, CancellationToken.None, CancellationToken.None);
            await TestOperations.WaitForCertificateOperationAsync(store, renewal.OperationId);
        }
        TestAssert.Assert((await store.GetRenewalHistoryAsync(renewalId, CancellationToken.None)).Count == 7,
            "The certificate history window must read all attempts rather than the recent-five summary.");
        TestAssert.Assert((await runs.ListAsync(store, CancellationToken.None)).Count(r => !r.Automatic) == 6,
            "Manual renewals must appear as individual execution records.");
        TestAssert.Assert(await reopenedRuns.NextScanAsync(default) == now.AddDays(1)
            && await reopenedRuns.BeginDueAsync(now.AddHours(23), store, default) is null
            && (await reopenedRuns.BeginDueAsync(now.AddDays(1), store, default)) is { } next && next.Id != runId,
            "A completed scan must retain its next due boundary across reopening.");

        var current = (await reopenedRuns.BeginDueAsync(day, store, default))!;
        var transferred = await offline.BeginDueAsync(day, store, default);
        TestAssert.Assert(transferred?.RequestKey == current.RequestKey && transferred.Id == current.Id,
            "Offline handoff replaced the in-flight scan.");
        var before = await File.ReadAllTextAsync(schedulePath);
        try { await reopenedRuns.EndAsync(current.Id, day, default); throw new Exception("Former executor closed the scan."); }
        catch (InvalidDataException) { }
        TestAssert.Assert(before == await File.ReadAllTextAsync(schedulePath), "Stale completion changed the scan.");
        await offline.EndAsync(current.Id, day, default);
        TestAssert.Assert(await reopenedRuns.BeginDueAsync(day.AddHours(23), store, default) == null &&
            await reopenedRuns.BeginDueAsync(day.AddDays(1), store, default) is { } later && later.Id != current.Id,
            "Core did not retain the daily boundary on handback.");
        Console.WriteLine("PASS certificate scan bidirectional handoff, missing evidence, queued work and stale owner rejection");

        foreach (var path in sentinels)
            TestAssert.Assert(await File.ReadAllTextAsync(path) == "untouched", "Publication replaced an unrelated temp file.");
        var saved = await File.ReadAllBytesAsync(schedulePath);
        try
        {
            await File.WriteAllTextAsync(schedulePath, "[{}]");
            try { await runs.BeginDueAsync(now, store, default); throw new Exception("Invalid slot was replaced."); }
            catch (InvalidDataException) { }
            TestAssert.Assert(await File.ReadAllTextAsync(schedulePath) == "[{}]", "Invalid slot was rewritten.");
        }
        finally { await File.WriteAllBytesAsync(schedulePath, saved); }

        var websiteId = Guid.NewGuid();
        var challenge = WebRootChallengeFile.Describe("original-token", "original-authorization");
        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var issue = await store.StartOrderAsync("website", Guid.NewGuid(), "issue", "alice", async (_, recordChallenge, _, ct) =>
        {
            await recordChallenge(challenge);
            await challengeFiles.PutAsync(challenge.Token, "original-authorization", ct);
            written.SetResult();
            return await finish.Task;
        }, default, default, websitePublicationId: websiteId);
        try
        {
            await written.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await challengeFiles.PutAsync("foreign-token", "foreign-authorization", default);
            try
            {
                await challengeFiles.RemoveOwnedAsync(WebRootChallengeFile.Describe("foreign-token", "different-authorization"), default);
                throw new InvalidOperationException("A WebRoot token with different content must not be removed.");
            }
            catch (CertificateOperationException error) when (error.ProblemCode == "certificate.challenge_ownership_unconfirmed") { }
            var challengePath = Path.Combine(challengeFiles.RootPath, challenge.Token);
            await File.WriteAllTextAsync(challengePath, "replacement-authorization");
            using (var blocked = await CreateAsync())
            {
                var blockedReceipt = await blocked.GetWebsiteIssueAsync(websiteId, default);
                var replayBlocked = await blocked.StartOrderAsync("website", Guid.NewGuid(), "issue", "alice",
                    (_, _, _, _) => throw new InvalidOperationException("The original CA operation must not be replayed."),
                    default, default, websitePublicationId: websiteId);
                var rejected = await blocked.StartAsync("new-while-blocked", Guid.NewGuid(), "issue", "alice",
                    _ => throw new InvalidOperationException("Unknown challenge ownership admitted a new operation."), default, default);
                TestAssert.Assert(blockedReceipt is { State: CertificateOperationState.Running, Stage: "challenge-cleanup-required", CompletedAt: null }
                    && blockedReceipt.OperationId == issue.OperationId && replayBlocked == blockedReceipt
                    && await blocked.CancelAsync(issue.OperationId, () => Task.FromResult(true), default) == blockedReceipt
                    && rejected.OperationId == Guid.Empty && rejected.ProblemCode == "certificate.challenge_ownership_unconfirmed"
                    && CertificateOperationStore.ReadPending(environment).SequenceEqual([issue.OperationId])
                    && await File.ReadAllTextAsync(challengePath) == "replacement-authorization",
                    "Startup retains the original receipt and cleanup responsibility, refuses new work, and leaves foreign bytes intact.");
                try
                {
                    await blocked.GetRenewalsForScanAsync("due-while-blocked", [], default);
                    throw new InvalidOperationException("The renewal worker must leave its current scan pending.");
                }
                catch (RelaxKonOS.Server.Residency.ModuleUnavailableException error) when (error.Code == "module-recovery-blocked") { }
                await blocked.StopAsync(default);
            }
            await File.WriteAllTextAsync(challengePath, "original-authorization");
            var restarted = await CreateAsync();
            var original = await restarted.GetWebsiteIssueAsync(websiteId, default);
            TestAssert.Assert(original?.OperationId == issue.OperationId && original.CertificateId == issue.CertificateId
                && original.ProblemCode == "certificate.operation_interrupted", "Startup must restore the original child receipt from the certificate ledger.");
            TestAssert.Assert(Directory.EnumerateFiles(challengeFiles.RootPath).Select(Path.GetFileName).SequenceEqual(["foreign-token"]),
                "Startup must remove the recorded challenge and preserve unrelated tokens.");
        }
        finally { finish.TrySetResult(""); }
        await TestOperations.WaitForCertificateOperationAsync(store, issue.OperationId);

        var recorded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deliver = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var renewed = Guid.NewGuid();
        var cancellation = await store.StartOrderAsync("cancelled-ca-order", renewed, "renew", CertificateOperationStore.AutomaticRenewalActor,
            async (recordOrder, _, _, _) =>
            {
                await recordOrder(new(new("https://ca.example.test/directory"), new("https://ca.example.test/account/1"), "test-thumbprint",
                    new("https://ca.example.test/order/1")));
                recorded.SetResult();
                return await deliver.Task;
            }, default, default, automaticRenewal: true);
        try
        {
            await recorded.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var beforeDenied = await store.GetAsync(cancellation.OperationId, default);
            try
            {
                await store.CancelAsync(cancellation.OperationId, () => Task.FromResult(false), default);
                throw new InvalidOperationException("A revoked cancellation was admitted.");
            }
            catch (UnauthorizedAccessException) { }
            TestAssert.Assert(await store.GetAsync(cancellation.OperationId, default) == beforeDenied,
                "Revoked cancellation changed an active order.");
            Console.WriteLine("PASS certificate cancellation denied under ledger lock, original running order unchanged.");
            TestAssert.Assert(await store.CancelAsync(cancellation.OperationId, () => Task.FromResult(true), default) is
                { State: CertificateOperationState.Running, Stage: "cancel-requested" }, "The order remains running before its response completes.");
        }
        finally { deliver.TrySetResult(""); }
        var cancelled = await TestOperations.WaitForCertificateOperationAsync(store, cancellation.OperationId);
        var reopened = await CreateAsync();
        var nextScan = await reopened.StartAsync("next-scan", renewed, "renew", CertificateOperationStore.AutomaticRenewalActor,
            _ => throw new InvalidOperationException("A later scan must not create another CA order."), default, default, automaticRenewal: true);
        TestAssert.Assert(cancelled.State == CertificateOperationState.Cancelled && nextScan == cancelled,
            "A later scan must retain the cancelled receipt with the original ACME order after restarting.");
    }

    private static async Task VerifyAttemptRecoveryAsync(string root, bool failure, string provider)
    {
        var data = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
        var env = new TestHostEnvironment(root);
        var path = Path.Combine(data, "certificate-operations.json");
        var db = Path.Combine(root, "attempt.db");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Storage:Provider"] = provider, ["Storage:DatabasePath"] = db }).Build();
        var options = new CertificateOptions { StorageRoot = Path.Combine(root, "material"), RenewalRetryMaxAttempts = 1 };
        var certificates = new FileCertificateStore(env, options, new CertificateMetadataRepository(env, configuration));
        var leases = new TestResidentBackgroundLeases();
        CertificateOperationStore Open() => new(env, new HostOperationJournal(env, configuration), certificates,
            new CertificateRenewalAttemptRepository(env, configuration, options), NullLogger<CertificateOperationStore>.Instance, leases);
        var text = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = db }.ToString();
        await RelaxKonOS.Server.Storage.Sqlite.HostGlobalMigrationRunner.MigrateAsync(text, default);
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(text);
        try
        {
            connection.Open();
            using var sql = connection.CreateCommand();
            sql.CommandText = """
                CREATE TRIGGER interrupt BEFORE INSERT ON certificate_renewal_attempts
                BEGIN SELECT RAISE(ABORT, 'interrupted attempt'); END;
                """;
            sql.ExecuteNonQuery();
            var id = Guid.NewGuid();
            var calls = 0;
            Task<string> Action(CancellationToken _) { calls++; return Task.FromResult(failure ? "certificate.operation_failed" : ""); }
            using var owner = Open();
            await owner.StartAsync(default);
            var started = await owner.StartAsync("test-attempt", id, "renew", "controller", Action, default, default);
            for (var i = 0; i < 500 && Volatile.Read(ref leases.RecoveryRequired) == 0; i++) await Task.Delay(10);
            TestAssert.Assert(leases.RecoveryRequired > 0 && CertificateOperationStore.ReadPending(env).Single() == started.OperationId &&
                CertificateOperationStore.SettledRenewalsForPurge(path, out _) == null &&
                !await CertificateOperationStore.CanRunOfflineAsync(env, configuration),
                "Missing renewal attempt was not retained for startup recovery.");
            try
            {
                await owner.StopAsync(default);
                throw new InvalidOperationException("Missing attempt did not fault the operation owner.");
            }
            catch (Microsoft.Data.Sqlite.SqliteException error) when (error.SqliteExtendedErrorCode == 1811) { }
            var pending = await File.ReadAllBytesAsync(path);
            sql.CommandText = "DROP TRIGGER interrupt;";
            sql.ExecuteNonQuery();
            options.RenewalRetryMaxAttempts = 3;
            for (var replay = 0; replay < 2; replay++)
            {
                // A second interruption can leave both the checkpoint and a committed attempt.
                if (replay == 1) await File.WriteAllBytesAsync(path, pending);
                using var reopened = Open();
                await reopened.StartAsync(default);
                var receipt = await reopened.StartAsync("test-attempt", id, "renew", "controller", Action, default, default);
                var results = await new CertificateRenewalAttemptRepository(env, configuration, options).ReadOutcomesAsync(0, default);
                var outcome = results.Single();
                TestAssert.Assert(outcome.OperationId == started.OperationId && outcome.Failed == failure &&
                    outcome.ReachedLimit == failure && receipt.OperationId == started.OperationId && calls == 1 &&
                    CertificateOperationStore.ReadPending(env).Count == 0 &&
                    CertificateOperationStore.SettledRenewalsForPurge(path, out _)?.Single() == started.OperationId &&
                    await CertificateOperationStore.CanRunOfflineAsync(env, configuration),
                    "Retry policy changed, operation repeated or attempt not settled.");
                await reopened.StopAsync(default);
            }

            // A matching primary key is not enough to accept an unrelated receipt.
            await File.WriteAllBytesAsync(path, pending);
            sql.CommandText = "UPDATE certificate_renewal_attempts SET certificate_id=$foreign;";
            sql.Parameters.AddWithValue("$foreign", Guid.NewGuid().ToString("D"));
            TestAssert.Assert(sql.ExecuteNonQuery() == 1, "Missing committed attempt.");
            var prior = leases.RecoveryRequired;
            using var conflict = Open();
            await conflict.StartAsync(default);
            TestAssert.Assert(leases.RecoveryRequired > prior && CertificateOperationStore.ReadPending(env).Single() == started.OperationId &&
                CertificateOperationStore.SettledRenewalsForPurge(path, out _) == null && calls == 1,
                "Conflicting attempt evidence was overwritten or released.");
            try
            {
                await conflict.StopAsync(default);
                throw new InvalidOperationException("Conflicting receipt was accepted.");
            }
            catch (InvalidDataException error) when (error.Message == "Renewal attempt identity mismatch.") { }
        }
        finally
        {
            connection.Close();
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
            using var reader = new Microsoft.Data.Sqlite.SqliteConnection(
                new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(text) { Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly }.ToString());
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(reader);
        }
    }

    private static async Task VerifyHistoryAsync(string root, IHostEnvironment env, CertificateOperationDto queued, Guid certificate)
    {
        var db = Path.Combine(root, "journal.db");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Storage:Provider"] = "sqlite", ["Storage:DatabasePath"] = db }).Build();
        await RelaxKonOS.Server.Storage.Sqlite.HostGlobalMigrationRunner.MigrateAsync(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString(), default);
        var journal = new HostOperationJournal(env, configuration);
        var path = Path.Combine(root, "data", "certificate-operations.json");
        var original = await File.ReadAllBytesAsync(path);
        var key = CertificateOperationStore.RequestScope("same-key", certificate, "issue", "alice");
        var row = new CertificateOperationJournalEntry(queued, key, "alice");
        await journal.UpsertAsync([row], default);
        TestAssert.Assert(await CertificateOperationStore.CanRunOfflineAsync(env, configuration),
            "A completed ledger may lead the SQLite admission after a crash.");
        var records = System.Text.Json.Nodes.JsonNode.Parse(original)!.AsArray();
        var first = records.Single(n => n!["operationId"]!.GetValue<Guid>() == queued.OperationId)!;
        var terminal = row with { Operation = System.Text.Json.JsonSerializer.Deserialize<CertificateOperationDto>(
            first.ToJsonString(), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
            { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } })! };
        await journal.UpsertAsync([terminal], default);
        TestAssert.Assert(await CertificateOperationStore.CanRunOfflineAsync(env, configuration), "Matching history rejected.");
        try
        {
            File.Delete(path);
            TestAssert.Assert(!await CertificateOperationStore.CanRunOfflineAsync(env, configuration), "Missing operation file accepted.");
            foreach (var invalid in new[] { "[]", "[" + first + "," + first + "]", "[{}]", "not-json" })
            {
                await File.WriteAllTextAsync(path, invalid);
                TestAssert.Assert(!await CertificateOperationStore.CanRunOfflineAsync(env, configuration), "Lost or ambiguous receipt accepted.");
            }
            foreach (var field in new[] { "operationId", "certificateId", "kind", "idempotencyKey", "stage", "problemCode", "completedAt" })
            {
                var altered = first.DeepClone();
                altered[field] = field == "completedAt" ? DateTimeOffset.UnixEpoch.ToString("O") : Guid.NewGuid().ToString("D");
                await File.WriteAllTextAsync(path, "[" + altered + "]");
                TestAssert.Assert(!await CertificateOperationStore.CanRunOfflineAsync(env, configuration), "Changed " + field + " accepted.");
            }
        }
        finally { await File.WriteAllBytesAsync(path, original); }
    }
}

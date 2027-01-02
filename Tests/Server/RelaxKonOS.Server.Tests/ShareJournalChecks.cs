using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Server.FileServices;
using RelaxKonOS.Server.Observations;

internal static class ShareJournalChecks
{
    internal static async Task RecordCreationAsync(ShareOperationJournal journal, Guid operation, string name,
        string pathHash, string fingerprint)
    {
        var owner = new ObservationScope("fixture", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), null, ObservationPolicy.Smb, null);
        var entry = (await journal.ReserveReviewedAsync(owner, operation, "fixture",
            new ShareRecovery("windows.netshare", name, null, null, "before", fingerprint,
                Creating: true, CreationPathHash: pathHash), default)).Entry!;
        var sent = await journal.AdvanceAsync(entry, entry.Result with
            { Stage = ShareOperationStage.Dispatching, NativeCommitted = null }, default);
        var committed = await journal.AdvanceAsync(sent, sent.Result with
            { Stage = ShareOperationStage.NativeCommitted, NativeCommitted = true }, default);
        var done = await journal.AdvanceAsync(committed, committed.Result with
        {
            Stage = ShareOperationStage.ConfigurationOnly, VerificationState = ShareVerificationState.ConfigurationOnly,
            LedgerState = ShareRecordState.Recorded, AuditState = ShareRecordState.Recorded
        }, default);
        TestAssert.Assert(done.Recovery == null && done.CreationProof != null &&
            await journal.FindAsync(owner, operation, default) == done, "Missing authenticated creation link.");
    }

    internal static async Task WriteSettledAsync(string path)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Storage:DatabasePath"] = path, ["Storage:Provider"] = "sqlite" }).Build();
        var journal = new ShareOperationJournal(config, new TestHostEnvironment(Path.GetDirectoryName(path)!),
            new EphemeralDataProtectionProvider());
        var scope = new ObservationScope("fixture", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), null, ObservationPolicy.Smb, null);
        var entry = (await journal.ReserveReviewedAsync(scope, Guid.NewGuid(), "fixture",
            new ShareRecovery("samba.disk", "test", null, false, "before", "after"), default)).Entry!;
        var sent = await journal.AdvanceAsync(entry, entry.Result with
            { Stage = ShareOperationStage.Dispatching, NativeCommitted = null }, default);
        var done = await journal.AdvanceAsync(sent, sent.Result with
            { Stage = ShareOperationStage.Rejected, NativeCommitted = false,
                LedgerState = ShareRecordState.NotRequired, AuditState = ShareRecordState.Recorded }, default);
        TestAssert.Assert(await journal.FindAsync(scope, done.Result.OperationId, default) == done,
            "Terminal SMB receipt could not be authenticated.");
    }

    internal static async Task RunAsync(string root, IConfiguration configuration)
    {
        var keys = Directory.CreateDirectory(Path.Combine(root, "smb-keys"));
        ShareOperationJournal Open() => new(configuration, new TestHostEnvironment(root),
            DataProtectionProvider.Create(keys));
        var journal = Open();
        var owner = new ObservationScope("fixture", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), null, ObservationPolicy.Smb, null);
        var other = owner with { SubjectId = Guid.NewGuid() };
        var operation = Guid.NewGuid();
        var intent = new ShareChangeIntent(ShareChangeKind.Patch, "fixture-reference", "rev", new("new"));
        var recovery = new ShareRecovery("windows.netshare", "private-name", "private-comment", null, "rev", "after");
        // Use a separate, disposable HostGlobal file. Keep the first installation intact.
        var path = Path.Combine(root, "smb;reinstall.db");
        var connectionString = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            { DataSource = path, Pooling = false }.ToString();
        var isolated = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Storage:DatabasePath"] = path, ["Storage:Provider"] = "sqlite" }).Build();
        var host = new TestHostEnvironment(root);
        var audit = new FileServiceAudit(isolated, host);
        var grant = new FileServicesLiveChecks.ManagementGrant(true);
        var actor = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, "manager")], "test"));
        grant.Grant(actor, HostElevationCapability.SmbManage, "smb:managed", false, "system");
        int writes = 0;
        Task<IResult> Run() => RelaxKonOS.Server.Endpoints.FileServiceEndpoints.RunAsync(
            new DefaultHttpContext { User = actor }, grant, audit, "fixture", "private-path", _ => Task.FromResult<ObservationScope?>(owner), _ =>
            {
                writes++;
                return Task.FromResult(new FileServiceOperationResultDto(operation, true));
            });
        TestAssert.Assert(await Run() is IStatusCodeHttpResult { StatusCode: 503 } && writes == 0 && !File.Exists(path),
            "Audit preflight created storage or allowed dispatch without a durable sink.");
        var ledger = new WindowsSmbOwnershipLedger(isolated, host, DataProtectionProvider.Create(keys));
        var operations = new ShareOperationJournal(isolated, host, DataProtectionProvider.Create(keys));
        await HostGlobalMigrationRunner.MigrateAsync(connectionString, default);
        TestAssert.Assert(await ledger.TryReserveCreationAsync("old", new string('A', 64), operation, default) &&
            await ledger.TryCompleteAsync(new("old", "old", new string('A', 64), "", true, operation, null, operation),
                new string('B', 64), default), "Missing creation receipt.");
        TestAssert.Assert(await Run() is IStatusCodeHttpResult { StatusCode: 200 } && writes == 1,
            "Existing audit storage did not accept an operation.");
        await using (var dbAudit = new Microsoft.Data.Sqlite.SqliteConnection(connectionString))
        {
            await dbAudit.OpenAsync();
            await using var sql = dbAudit.CreateCommand();
            sql.CommandText = """
                UPDATE smb_audit_entries SET created_at='2000-01-01';
                CREATE TRIGGER reject_fixture BEFORE INSERT ON smb_audit_entries
                BEGIN SELECT RAISE(ABORT, 'fixture'); END;
                """;
            await sql.ExecuteNonQueryAsync();
            var failure = await Run();
            TestAssert.Assert(failure is Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult problem &&
                problem.StatusCode == 503 && Equals(problem.ProblemDetails.Extensions["operationId"], operation) &&
                Equals(problem.ProblemDetails.Extensions["operationSucceeded"], true) &&
                Equals(problem.ProblemDetails.Extensions["problemCode"], FileServiceProblemCodes.AuditIncomplete) &&
                writes == 2, "Audit failure lost the operation identity or repeated a completed action.");
            sql.CommandText = "SELECT COUNT(*) FROM smb_audit_entries WHERE resource_hash <> 'private-path'";
            TestAssert.Assert(Convert.ToInt32(await sql.ExecuteScalarAsync()) == 1,
                "Failed audit insert committed retention cleanup or exposed the raw path.");
        }
        async Task DeniedAsync(Func<Task> read)
        {
            try { await read(); throw new Exception("Unverified Windows SMB ownership accepted."); }
            catch (InvalidDataException) { }
        }
        await DeniedAsync(() => ledger.ListAsync(default));
        await RecordCreationAsync(operations, operation, "old", new string('A', 64), new string('B', 64));
        var originalOwner = (await ledger.GetAsync("old", default))!;
        TestAssert.Assert((await ledger.ListAsync(default)).Count == 1, "Missing first installation evidence.");
        var foreignKeys = new WindowsSmbOwnershipLedger(isolated, host, new EphemeralDataProtectionProvider());
        await DeniedAsync(() => foreignKeys.GetAsync("old", default));
        TestAssert.Assert(!await foreignKeys.TryBeginChangeAsync(originalOwner, Guid.NewGuid(), default), "Foreign keys reserved a change.");
        await using (var proofDb = new Microsoft.Data.Sqlite.SqliteConnection(connectionString))
        {
            await proofDb.OpenAsync();
            await using var proofCommand = proofDb.CreateCommand();
            proofCommand.CommandText = "UPDATE smb_windows_ownership_ledger SET creation_snapshot=$changed";
            proofCommand.Parameters.AddWithValue("$changed", new string('F', 64));
            await proofCommand.ExecuteNonQueryAsync();
            await DeniedAsync(() => ledger.GetAsync("old", default));
            await DeniedAsync(() => ledger.ListAsync(default));
            TestAssert.Assert(!await ledger.TryBeginChangeAsync(originalOwner with { CreationSnapshot = new string('F', 64) },
                Guid.NewGuid(), default), "Changed fingerprint reserved a share.");
            proofCommand.Parameters["$changed"].Value = originalOwner.CreationSnapshot!;
            await proofCommand.ExecuteNonQueryAsync();
        }
        TestAssert.Assert(await ledger.GetAsync("old", default) == originalOwner, "Rejected change left a reservation.");
        var pendingProofId = Guid.NewGuid();
        var editing = originalOwner with { PendingOperation = pendingProofId, ReconciliationRequired = true };
        TestAssert.Assert(await ledger.TryBeginChangeAsync(originalOwner, pendingProofId, default) &&
            !await foreignKeys.TryReleaseUnsentAsync(editing, default) &&
            !await foreignKeys.TryCompleteAsync(editing, new string('A', 64), default) &&
            await ledger.GetAsync("old", default) == editing &&
            await ledger.TryReleaseUnsentAsync(editing, default), "Settlement bypassed the protected creation receipt.");
        Console.WriteLine("PASS SMB settlement rechecked creation proof on completion and unsent release.");
        Console.WriteLine("PASS SMB creation proof survived reopen. Missing receipt, foreign keys and substituted creation fingerprint blocked reads and reservation.");
        // Keep the authenticated creation journal intact across a real 46 -> 47 migration.
        await using (var oldDb = new Microsoft.Data.Sqlite.SqliteConnection(connectionString))
        {
            await oldDb.OpenAsync();
            await using var downgrade = oldDb.CreateCommand();
            downgrade.CommandText = """
                ALTER TABLE smb_windows_ownership_ledger DROP COLUMN protected_state;
                DELETE FROM relaxkonos_host_schema_migrations WHERE version=47;
                """;
            await downgrade.ExecuteNonQueryAsync();
        }
        await HostGlobalMigrationRunner.MigrateAsync(connectionString, default);
        await DeniedAsync(() => ledger.GetAsync("old", default));
        TestAssert.Assert(!await ledger.TryBeginChangeAsync(originalOwner, Guid.NewGuid(), default) &&
            !PurgeSafety.SmbOwnershipEmpty(path), "Migration discarded or trusted an unsealed share.");
        Console.WriteLine("PASS SMB 46 to 47 preserved unsealed ownership without granting management or empty-ledger cleanup.");
        File.Move(path, path + ".first");
        try
        {
            await ledger.GetAsync("old", default);
            throw new Exception("Missing HostGlobal file was opened or recreated.");
        }
        catch (FileServiceReadException) { }
        TestAssert.Assert(!File.Exists(path), "Ownership lookup initialized a replacement database.");
        await HostGlobalMigrationRunner.MigrateAsync(connectionString, default);
        TestAssert.Assert((await ledger.ListAsync(default)).Count == 0 &&
            (await operations.PendingAsync(owner, null, default)).Count == 0 &&
            await operations.FindAsync(owner, operation, default) == null && File.Exists(path + ".first"),
            "Reinstalled HostGlobal inherited ownership or pending operations from stale handles.");

        var accepted = await journal.ReserveAsync(owner, operation, intent, "review", recovery, default);
        TestAssert.Assert(accepted.Status == ShareReservation.Accepted && accepted.Entry?.Recovery == recovery,
            "Could not durably reserve an SMB operation.");
        var reopened = Open();
        TestAssert.Assert(await reopened.FindAsync(owner with { SessionId = Guid.NewGuid() }, operation, default) == accepted.Entry &&
            await reopened.FindAsync(other, operation, default) == null &&
            await reopened.FindAsync(owner with { DeviceId = Guid.NewGuid() }, operation, default) == null,
            "SMB recovery did not survive reopen or leaked to another actor.");
        TestAssert.Assert((await reopened.ReserveAsync(owner, operation, intent, "review", recovery, default)).Status == ShareReservation.Replay &&
            (await reopened.ReserveAsync(owner, operation, intent with { Patch = new("changed") }, "review", recovery, default)).Status == ShareReservation.Conflict &&
            (await reopened.ReserveAsync(other, operation, intent, "review", recovery, default)).Status == ShareReservation.Conflict &&
            (await reopened.ReserveAsync(other, Guid.NewGuid(), intent, "review", recovery with { Name = "PRIVATE-NAME" }, default)).Status == ShareReservation.Busy,
            "Duplicate operation, changed intent or overlapping target was accepted.");
        var prepared = accepted.Entry!;
        Observation<FileShareItem> Observe(string? revision) => new(
            ObservationSummary.Create(DateTimeOffset.UtcNow, [new(recovery.Provider, ObservationSourceStatus.Succeeded, [])]),
            revision == null ? [] : [ShareObservations.Item(recovery.Provider,
                new(recovery.Name, recovery.Name, "/fixture", null, true, true, false, [], false),
                ShareOwnershipEvidence.Unknown, revision, false, false)]);
        foreach (var (revision, expected) in new (string?, ShareRecoveryObservation)[]
        {
            ("rev", ShareRecoveryObservation.Before), ("after", ShareRecoveryObservation.ExpectedAfter),
            ("another", ShareRecoveryObservation.Different), (null, ShareRecoveryObservation.Missing)
        })
        {
            var report = await reopened.DescribeAsync(prepared, _ => Task.FromResult(Observe(revision)), default);
            TestAssert.Assert(report.Stage == ShareOperationStage.ReconciliationRequired && report.RecoveryObservation == expected
                && report.NativeCommitted == false, "Restart inferred completion or lost current native evidence.");
        }
        TestAssert.Assert(ShareOperationJournal.Compare(recovery, ShareObservations.Missing(recovery.Provider)) ==
            ShareRecoveryObservation.Unavailable, "An unavailable inventory became a missing target.");
        var dispatch = prepared.Result with { Stage = ShareOperationStage.Dispatching, NativeCommitted = null };
        var sent = await journal.AdvanceAsync(prepared, dispatch, default);
        try
        {
            await journal.AdvanceAsync(prepared, dispatch, default);
            throw new Exception("A stale writer advanced the same operation twice.");
        }
        catch (InvalidOperationException) { }
        var interrupted = await reopened.DescribeAsync(sent, _ => Task.FromResult(Observe("after")), default);
        TestAssert.Assert(interrupted is { Stage: ShareOperationStage.Unknown, NativeCommitted: null,
            RecoveryObservation: ShareRecoveryObservation.ExpectedAfter }, "Matching state proved a lost operation committed.");
        try
        {
            await reopened.AdvanceAsync(sent, dispatch with { Stage = ShareOperationStage.NativeCommitted, NativeCommitted = true }, default);
            throw new Exception("A new process advanced an abandoned operation.");
        }
        catch (InvalidOperationException) { }
        var written = await journal.AdvanceAsync(sent, dispatch with
            { Stage = ShareOperationStage.NativeCommitted, NativeCommitted = true }, default);
        var verified = written.Result with { Stage = ShareOperationStage.Verified,
            LedgerState = ShareRecordState.Recorded, AuditState = ShareRecordState.Recorded,
            VerificationState = ShareVerificationState.Verified };
        try
        {
            await journal.AdvanceAsync(written, verified with { AuditState = ShareRecordState.Failed }, default);
            throw new Exception("Failed audit reported as success.");
        }
        catch (InvalidOperationException) { }
        var pendingAudit = await reopened.DescribeAsync(written, _ => Task.FromResult(Observe("after")), default);
        TestAssert.Assert(pendingAudit is { Stage: ShareOperationStage.ReconciliationRequired, NativeCommitted: true },
            "Restart lost acknowledged native commit while audit was incomplete.");
        var done = await journal.AdvanceAsync(written, verified, default);
        TestAssert.Assert(!done.Pending && done.Recovery == null &&
            (await reopened.ReserveAsync(owner, operation, intent, "review", recovery, default)).Entry == done,
            "Completed operation lost its receipt or retained its before-image.");
        var next = await reopened.ReserveAsync(owner, Guid.NewGuid(), intent, "next", recovery, default);
        var second = next.Entry!;
        var secondSent = await reopened.AdvanceAsync(second, dispatch with { OperationId = second.Result.OperationId }, default);
        var unknown = await reopened.AdvanceAsync(secondSent, secondSent.Result with { Stage = ShareOperationStage.Unknown }, default);
        TestAssert.Assert(unknown.Pending && unknown.Result.NativeCommitted == null &&
            (await Open().ReserveAsync(owner, Guid.NewGuid(), intent, "third", recovery, default)).Status == ShareReservation.Busy,
            "An uncertain operation released its target.");
        var expectedIds = new List<Guid> { second.Result.OperationId };
        for (var i = 0; i < 33; i++)
        {
            var id = Guid.NewGuid();
            var row = await journal.ReserveAsync(owner, id, intent, "page", recovery with { Name = "page-" + i }, default);
            TestAssert.Assert(row.Status == ShareReservation.Accepted, "Failed to prepare pending page.");
            expectedIds.Add(id);
        }
        var page = await reopened.PendingAsync(owner, null, default);
        var nextPage = await reopened.PendingAsync(owner, page.Last(), default);
        TestAssert.Assert(page.Count == 32 && nextPage.Count == 2 &&
            page.Concat(nextPage).SequenceEqual(expectedIds.OrderBy(id => id.ToString("N"), StringComparer.Ordinal)) &&
            (await reopened.PendingAsync(owner, nextPage.Last(), default)).Count == 0 &&
            (await reopened.PendingAsync(other, null, default)).Count == 0 &&
            (await reopened.PendingAsync(owner with { DeviceId = Guid.NewGuid() }, null, default)).Count == 0 &&
            (await reopened.PendingAsync(owner with { WorkspaceId = Guid.NewGuid() }, null, default)).Count == 0,
            "Pending recovery page leaked completed or foreign operations, skipped IDs or duplicated a cursor.");
        await using var db = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + configuration["Storage:DatabasePath"]);
        await db.OpenAsync();
        await using var command = db.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM smb_share_operations WHERE instr(protected_record,'private-comment') > 0 OR instr(protected_record,'private-name') > 0";
        TestAssert.Assert(Convert.ToInt32(await command.ExecuteScalarAsync()) == 0,
            "Cleartext SMB recovery data was persisted.");
        Console.WriteLine("PASS SMB protected operations, durable replay, target exclusion and conditional transitions.");

        var reserved = (await journal.ReserveAsync(owner, Guid.NewGuid(), intent, "replace",
            recovery with { Name = "replace" }, default)).Entry!;
        var active = await journal.AdvanceAsync(reserved, reserved.Result with
            { Stage = ShareOperationStage.Dispatching, NativeCommitted = null }, default);
        command.Parameters.AddWithValue("$id", active.Result.OperationId.ToString("N"));
        command.CommandText = "SELECT protected_record FROM smb_share_operations WHERE operation_id=$id";
        var original = (byte[])(await command.ExecuteScalarAsync())!;
        command.CommandText = "UPDATE smb_share_operations SET pending=0 WHERE operation_id=$id";
        TestAssert.Assert(await command.ExecuteNonQueryAsync() == 1, "Missing pending SMB fixture.");
        var attempt = Guid.NewGuid();
        try
        {
            await reopened.ReserveAsync(other, attempt, intent, "retry", recovery with { Name = "REPLACE" }, default);
            throw new Exception("False terminal flag released a pending SMB operation for another actor.");
        }
        catch (InvalidDataException) { }
        TestAssert.Assert(await reopened.FindAsync(other, attempt, default) == null,
            "Failed SMB reservation committed a second row.");
        try
        {
            Guid? after = null;
            while (true)
            {
                var batch = await reopened.PendingAsync(owner, after, default);
                if (batch.Count == 0) break;
                after = batch.Last();
            }
            throw new Exception("A cleared flag hid a pending SMB operation.");
        }
        catch (InvalidDataException) { }
        command.CommandText = "UPDATE smb_share_operations SET pending=1 WHERE operation_id=$id";
        TestAssert.Assert(await command.ExecuteNonQueryAsync() == 1 &&
            await reopened.FindAsync(owner, active.Result.OperationId, default) == active,
            "Rollback did not preserve the original dispatch.");
        Console.WriteLine("PASS SMB false terminal flag rejected across owners and recovery pages, reservation rolled back.");
        var replacement = original.ToArray();
        replacement[^1] ^= 1;
        command.CommandText = "UPDATE smb_share_operations SET protected_record=$bytes WHERE operation_id=$id";
        var parameter = command.Parameters.AddWithValue("$bytes", replacement);
        TestAssert.Assert(await command.ExecuteNonQueryAsync() == 1, "Missing SMB replacement fixture.");
        var rejected = active.Result with { Stage = ShareOperationStage.Rejected, NativeCommitted = false,
            LedgerState = ShareRecordState.NotRequired, AuditState = ShareRecordState.Recorded };
        try
        {
            await journal.AdvanceAsync(active, rejected, default);
            throw new Exception("A same-generation replaced SMB recovery record was overwritten.");
        }
        catch (InvalidOperationException) { }
        command.CommandText = "SELECT protected_record FROM smb_share_operations WHERE operation_id=$id AND pending=1";
        TestAssert.Assert((await command.ExecuteScalarAsync()) is byte[] retained && retained.SequenceEqual(replacement) &&
            (await reopened.ReserveAsync(owner, Guid.NewGuid(), intent, "blocked", recovery with { Name = "replace" },
                default)).Status == ShareReservation.Busy, "Changed SMB recovery evidence was lost or unlocked.");
        parameter.Value = original;
        command.CommandText = "UPDATE smb_share_operations SET protected_record=$bytes WHERE operation_id=$id";
        TestAssert.Assert(await command.ExecuteNonQueryAsync() == 1 &&
            !(await journal.AdvanceAsync((await journal.FindAsync(owner, active.Result.OperationId, default))!, rejected, default)).Pending,
            "Exact SMB receipt could not settle after restoring fixture data.");
        Console.WriteLine("PASS SMB same-generation ciphertext replacement retained evidence and target lock.");
    }
}

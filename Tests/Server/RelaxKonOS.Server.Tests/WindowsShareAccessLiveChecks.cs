using System.Runtime.Versioning;
using System.Security.Principal;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.FileServices;

[SupportedOSPlatform("windows")]
internal static class WindowsShareAccessLiveChecks
{
    internal static async Task RunAsync(string executable, string name, string path)
    {
        if (!name.StartsWith("RKAccess", StringComparison.Ordinal) || !Guid.TryParseExact(name[8..], "N", out _) ||
            path != @"C:\" + name) throw new ArgumentException("Expected the isolated access fixture.");
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User!.Value;
        var folder = Directory.CreateTempSubdirectory("rk-access-ledger-");
        try { await ExerciseAsync(executable, name, path, sid, folder.FullName); }
        finally { folder.Delete(recursive: true); }
    }

    private static async Task ExerciseAsync(string executable, string name, string path, string sid, string root)
    {
        var db = Path.Combine(root, "access.db");
        var connection = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = db, Pooling = false };
        await HostGlobalMigrationRunner.MigrateAsync(connection.ToString(), default);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Storage:DatabasePath"] = db, ["Storage:Provider"] = "sqlite" }).Build();
        var creationKeys = new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider();
        WindowsSmbOwnershipLedger Open() => new(configuration, new TestHostEnvironment(root), creationKeys);
        var transport = new FileServicesLiveChecks.OneShotHelper(executable);
        var helper = new PrivilegedSmbOperations(transport);
        var remarks = new WindowsRemarkPublisher(transport);
        var adapter = new WindowsSmbPlatformAdapter(helper);
        var publisher = new WindowsSharePermissionPublisher(helper);
        var directory = ShareDirectorySecurity.Read(path);
        var creation = Guid.NewGuid();
        var request = new FileShareDto(name, name, path, "RK original", true, true, false,
            [new(sid, FileShareAccess.Read)], true);
        var preview = await adapter.PreviewCreationAsync(request, default)
            ?? throw new InvalidOperationException("Creation preview rejected.");
        var pathHash = WindowsSmbOwnershipLedger.PathHash(path);
        TestAssert.Assert(await Open().TryReserveCreationAsync(name, pathHash, creation, default),
            "Cannot reserve the shared directory.");
        var receipt = await adapter.CreateShareAsync(request, preview, creation, default);
        TestAssert.Assert(receipt.Operation.Succeeded && receipt.Fingerprint == preview.Fingerprint,
            "The actual creation fingerprint did not match the preview.");
        var revision = preview.Fingerprint;
        var description = request.Description;
        async Task<WindowsSmbOwnershipRecord> Owner()
        {
            var row = await Open().GetAsync(name, default);
            if (row is not { HasCreationReceipt: true, ReconciliationRequired: false, PendingOperation: null } ||
                row.PathHash != pathHash || row.SnapshotHash != revision ||
                row.CreationOperation != creation || row.CreationSnapshot != preview.Fingerprint)
                throw new InvalidOperationException("Unexpected persisted share receipt.");
            return row;
        }
        async Task Commit(WindowsSmbOwnershipRecord pending, FileShareAccess access)
        {
            await Snapshot(access);
            TestAssert.Assert(!await Open().TryCompleteAsync(pending with { PendingOperation = Guid.NewGuid() }, revision, default) &&
                !await Open().TryCompleteAsync(pending with { PathHash = new string('0', 64) }, revision, default) &&
                await Open().TryCompleteAsync(pending, revision, default), "Lost pending operation identity.");
            if (pending.CreationOperation == pending.PendingOperation)
                await ShareJournalChecks.RecordCreationAsync(new(configuration, new TestHostEnvironment(root), creationKeys),
                    creation, name, pathHash, revision);
            await Owner();
        }
        async Task<FileShareItem> Snapshot(FileShareAccess access)
        {
            var inventory = await adapter.ObserveSharesAsync(default);
            if (!inventory.Complete || inventory.Items is not [var item] ||
                !item.PermissionProjectionLossless || item.Fingerprint() != revision ||
                item.Share.Name != name || item.Share.Path != path || item.Share.Description != description ||
                !item.Share.Permissions.SequenceEqual([new FileSharePermissionDto(sid, access)]) ||
                ShareDirectorySecurity.Read(path) != directory)
                throw new InvalidOperationException("Unexpected Windows share or directory evidence.");
            return ShareObservations.Item("windows.netshare", item.Share with { Managed = true },
                ShareOwnershipEvidence.Recorded, revision, true, true, true) with
                { ShareAcl = new(ShareAclKind.Present, false, false) };
        }
        async Task Remark(string desired, FileShareAccess access)
        {
            var target = await Snapshot(access);
            var owner = await Owner();
            var reply = await helper.PreviewWindowsRemarkAsync(new(name, revision, desired), Guid.NewGuid(), default);
            var evidence = LinuxSambaPlatformAdapter.Decode<SmbWindowsRemarkEvidence>(reply)
                ?? throw new InvalidOperationException("Managed remark preview rejected.");
            var intent = new ShareChangeIntent(ShareChangeKind.Patch, target.Resource.ResourceKey, revision, new(desired));
            var plan = await remarks.PrepareAsync(intent, target, directory, null, evidence, default)
                ?? throw new InvalidOperationException("Managed remark plan rejected.");
            TestAssert.Assert((await remarks.PublishAsync(plan, Guid.NewGuid())).Outcome == ShareWriteOutcome.Rejected,
                "Missing creation receipt accepted.");
            var operation = Guid.NewGuid();
            TestAssert.Assert(await Open().TryBeginChangeAsync(owner, operation, default) &&
                !await Open().TryBeginChangeAsync(owner, Guid.NewGuid(), default), "Concurrent reservation accepted.");
            var result = await remarks.PublishAsync(plan with { Ownership = owner }, operation);
            TestAssert.Assert(result.Outcome == ShareWriteOutcome.Committed, $"Remark publication returned {result.Outcome}.");
            revision = evidence.ExpectedAfterRevision;
            description = desired;
            await Commit(owner with { PendingOperation = operation, ReconciliationRequired = true }, access);
            TestAssert.Assert(!await Open().TryBeginChangeAsync(owner, Guid.NewGuid(), default),
                "Superseded ownership fingerprint accepted.");
            Console.WriteLine($"PASS managed remark with {access}, durable creation receipt and stale owner refusal.");
        }
        async Task Change(FileShareAccess before, FileShareAccess after)
        {
            var target = await Snapshot(before);
            var owner = await Owner();
            var summary = ObservationSummary.Create(DateTimeOffset.UtcNow,
                [new("windows.netshare", ObservationSourceStatus.Succeeded, [])]);
            var reference = target.Resource.ResourceKey;
            var permission = ShareReadSession.Details(target, reference, summary, directory).PermissionRevision;
            var intent = new SharePermissionIntent(revision, permission, [new(sid, before, after)]);
            var reply = await helper.PreviewWindowsPermissionsAsync(new(name, revision, intent.Changes), Guid.NewGuid(), default);
            var evidence = LinuxSambaPlatformAdapter.Decode<SmbWindowsPermissionsEvidence>(reply)
                ?? throw new InvalidOperationException("Permission preview rejected.");
            var plan = new SharePermissionPlan(reference, intent, target, directory, owner, evidence,
                SharePermissionPlan.Expected(target.Resource.Value, intent)!);
            var stale = plan with { Evidence = evidence with { Proof = new string('0', 64) } };
            TestAssert.Assert(await publisher.PublishAsync(stale, Guid.NewGuid()) == ShareWriteOutcome.Conflict,
                "Stale permission proof accepted.");
            var operation = Guid.NewGuid();
            TestAssert.Assert(await Open().TryBeginChangeAsync(owner, operation, default), "Permission reservation failed.");
            var result = await publisher.PublishAsync(plan, operation);
            TestAssert.Assert(result == ShareWriteOutcome.Committed, $"Permission publication returned {result}.");
            revision = evidence.After;
            TestAssert.Assert(plan.MatchesReadback(await Snapshot(after)), "Permission readback did not match.");
            await Commit(owner with { PendingOperation = operation, ReconciliationRequired = true }, after);
            Console.WriteLine($"PASS native permissions {before} to {after}, stale proof refused.");
        }
        void Access(string host, bool writable)
        {
            var root = $@"\\{host}\{name}";
            var bytes = File.ReadAllBytes(Path.Combine(path, "probe.bin"));
            TestAssert.Assert(bytes.SequenceEqual(File.ReadAllBytes(Path.Combine(root, "probe.bin"))), "Read mismatch.");
            var remote = Path.Combine(root, "write.bin");
            try
            {
                using (var file = new FileStream(remote, FileMode.CreateNew, FileAccess.Write)) file.Write(bytes);
                TestAssert.Assert(writable && File.ReadAllBytes(Path.Combine(path, "write.bin")).SequenceEqual(bytes),
                    "Unexpected write or mismatched content.");
                File.Delete(remote);
            }
            catch (UnauthorizedAccessException) when (!writable && !File.Exists(Path.Combine(path, "write.bin"))) { }
            Console.WriteLine($"PASS SMB read, writable={writable}.");
        }
        await Commit(new(name, name, pathHash, "", true, creation, null, creation), FileShareAccess.Read);
        Console.WriteLine("PASS Windows share creation, native readback and durable reservation.");
        await Remark("RK changed", FileShareAccess.Read);
        Access("localhost", false);
        await Change(FileShareAccess.Read, FileShareAccess.ReadWrite);
        await Remark("RK original", FileShareAccess.ReadWrite);
        Access("127.0.0.1", true);
        await Change(FileShareAccess.ReadWrite, FileShareAccess.Read);
        TestAssert.Assert(revision == preview.Fingerprint, "Did not restore the original descriptor.");
        Access(Environment.MachineName, false);
    }
}

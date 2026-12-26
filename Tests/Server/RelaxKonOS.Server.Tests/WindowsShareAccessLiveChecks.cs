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
        var helper = new PrivilegedSmbOperations(new FileServicesLiveChecks.OneShotHelper(executable));
        var adapter = new WindowsSmbPlatformAdapter(helper);
        var publisher = new WindowsSharePermissionPublisher(helper);
        var directory = ShareDirectorySecurity.Read(path);
        var creation = Guid.NewGuid();
        var request = new FileShareDto(name, name, path, "RK original", true, true, false,
            [new(sid, FileShareAccess.Read)], true);
        var preview = await adapter.PreviewCreationAsync(request, default)
            ?? throw new InvalidOperationException("Creation preview rejected.");
        var receipt = await adapter.CreateShareAsync(request, preview, creation, default);
        TestAssert.Assert(receipt.Operation.Succeeded && receipt.Fingerprint == preview.Fingerprint,
            "The actual creation fingerprint did not match the preview.");
        Console.WriteLine("PASS Windows share creation and native readback.");
        var revision = preview.Fingerprint;
        async Task<FileShareItem> Snapshot(FileShareAccess access)
        {
            var inventory = await adapter.ObserveSharesAsync(default);
            if (!inventory.Complete || inventory.Items is not [var item] ||
                !item.PermissionProjectionLossless || item.Fingerprint() != revision ||
                item.Share.Name != name || item.Share.Path != path || item.Share.Description != request.Description ||
                !item.Share.Permissions.SequenceEqual([new FileSharePermissionDto(sid, access)]) ||
                ShareDirectorySecurity.Read(path) != directory)
                throw new InvalidOperationException("Unexpected Windows share or directory evidence.");
            return ShareObservations.Item("windows.netshare", item.Share with { Managed = true },
                ShareOwnershipEvidence.Recorded, revision, true, true, true) with
                { ShareAcl = new(ShareAclKind.Present, false, false) };
        }
        async Task Change(FileShareAccess before, FileShareAccess after)
        {
            var target = await Snapshot(before);
            var owner = new WindowsSmbOwnershipRecord(name, name, WindowsSmbOwnershipLedger.PathHash(path),
                revision, false, creation, receipt.Fingerprint, null);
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
            var result = await publisher.PublishAsync(plan, Guid.NewGuid());
            TestAssert.Assert(result == ShareWriteOutcome.Committed, $"Permission publication returned {result}.");
            revision = evidence.After;
            TestAssert.Assert(plan.MatchesReadback(await Snapshot(after)), "Permission readback did not match.");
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
        Access("localhost", false);
        await Change(FileShareAccess.Read, FileShareAccess.ReadWrite);
        Access("127.0.0.1", true);
        await Change(FileShareAccess.ReadWrite, FileShareAccess.Read);
        TestAssert.Assert(revision == preview.Fingerprint, "Did not restore the original descriptor.");
        Access(Environment.MachineName, false);
    }
}

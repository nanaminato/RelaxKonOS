using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.FileServices;

internal static class WindowsRemarkLiveChecks
{
    public static async Task RunAsync(string executable, string name, string path)
    {
        if (!OperatingSystem.IsWindows() || !name.StartsWith("RKRemark", StringComparison.Ordinal) ||
            !Guid.TryParseExact(name[8..], "N", out _) || path != @"C:\" + name)
            throw new ArgumentException("Expected the isolated Windows remark fixture.");
        var transport = new FileServicesLiveChecks.OneShotHelper(executable);
        var helper = new PrivilegedSmbOperations(transport);
        var adapter = new WindowsSmbPlatformAdapter(helper);
        var publisher = new WindowsRemarkPublisher(transport);
        var directory = ShareDirectorySecurity.Read(path);
        async Task<SmbWindowsItem> Snapshot(string expected)
        {
            var inventory = await adapter.ObserveSharesAsync(default);
            if (!inventory.Complete || inventory.Items is not [var item] || item.Share.Name != name ||
                item.Share.Path != path || item.Share.Description != expected || item.Fingerprint() == null ||
                ShareDirectorySecurity.Read(path) != directory)
                throw new InvalidOperationException("Unexpected inventory or directory evidence.");
            return item;
        }
        async Task<SharePatchPlan> Review(SmbWindowsItem item, string desired)
        {
            var revision = item.Fingerprint()!;
            var reply = await helper.PreviewWindowsRemarkAsync(new(name, revision, desired), Guid.NewGuid(), default);
            if (!reply.Success || LinuxSambaPlatformAdapter.Decode<SmbWindowsRemarkEvidence>(reply) is not { } evidence)
                throw new InvalidOperationException("Native remark preview failed: " + reply.ProblemCode);
            var target = ShareObservations.Item(publisher.ProviderId, item.Share, ShareOwnershipEvidence.NoRecord,
                revision, true, true);
            return await publisher.PrepareAsync(new(ShareChangeKind.Patch, "fixture", revision, new(desired)),
                target, directory, null, evidence, default) ?? throw new InvalidOperationException("Review rejected.");
        }
        var original = await Snapshot("RK original");
        var plan = await Review(original, "RK changed");
        var stale = plan with { PlatformProof = new string('0', 64) };
        TestAssert.Assert((await publisher.PublishAsync(stale, Guid.NewGuid())).Outcome == ShareWriteOutcome.Conflict,
            "Unreviewed proof accepted.");
        await Snapshot("RK original");
        TestAssert.Assert((await publisher.PublishAsync(plan, Guid.NewGuid())).Outcome == ShareWriteOutcome.Committed,
            "Native remark was not verified.");
        var changed = await Snapshot("RK changed");
        TestAssert.Assert(changed.Fingerprint() == plan.ExpectedAfterRevision &&
            changed.DescriptorHash == original.DescriptorHash &&
            (await publisher.PublishAsync(plan, Guid.NewGuid())).Outcome == ShareWriteOutcome.Conflict,
            "Descriptor changed or stale write accepted.");
        var restore = await Review(changed, "RK original");
        TestAssert.Assert((await publisher.PublishAsync(restore, Guid.NewGuid())).Outcome == ShareWriteOutcome.Committed &&
            (await Snapshot("RK original")).Fingerprint() == original.Fingerprint(), "Original evidence not restored.");
        Console.WriteLine("PASS Windows native 1004 remark, stale proof and revision, 502 and directory preservation.");
    }
}

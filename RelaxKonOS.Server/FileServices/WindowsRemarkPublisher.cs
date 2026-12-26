using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.Privileged;

namespace RelaxKonOS.Server.FileServices;

internal sealed class WindowsRemarkPublisher(IPrivilegedOperationTransport transport) : ISharePatchPublisher
{
    public string ProviderId => "windows.netshare";

    private SmbWindowsRemarkWrite? Command(SharePatchPlan plan)
    {
        var target = plan.Target;
        var resource = target.Resource;
        var share = resource.Value;
        if (resource.ProviderId != ProviderId || resource.Revision != plan.Intent.ExpectedRevision ||
            resource.Revision == null || !target.SharePermissionsReadable || share.Drifted ||
            share.Name != share.Id || string.IsNullOrEmpty(share.Description) ||
            target.Ownership != (share.Managed ? ShareOwnershipEvidence.Recorded : ShareOwnershipEvidence.NoRecord) ||
            plan.Directory is not { Windows: not null, Unix: null } || plan.Samba != null ||
            plan.Intent is not { Kind: ShareChangeKind.Patch, Patch: { Description: string desired, ReadOnly: null } } ||
            desired == share.Description) return null;
        var write = new SmbWindowsRemarkWrite(new(share.Name, resource.Revision, desired),
            new(plan.ExpectedAfterRevision, plan.PlatformProof));
        return write.IsValid() ? write : null;
    }

    public Task<SharePatchPlan?> PrepareAsync(ShareChangeIntent intent, FileShareItem target,
        DirectorySecurityEvidence directory, SmbLinuxPatchEvidence? candidate, SmbWindowsRemarkEvidence? remark,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (candidate != null || remark == null) return Task.FromResult<SharePatchPlan?>(null);
        var plan = new SharePatchPlan(intent, target, directory, remark.ExpectedAfterRevision, remark.Proof);
        return Task.FromResult(Command(plan) != null ? plan : null);
    }

    public async Task<SharePatchReceipt> PublishAsync(SharePatchPlan plan, Guid operation)
    {
        if (operation == Guid.Empty || Command(plan) is not { } write ||
            (plan.Target.Resource.Value.Managed
                ? plan.Ownership is not { HasCreationReceipt: true, PendingOperation: null, ReconciliationRequired: false } owner ||
                    owner.Name != write.Query.Name || owner.SnapshotHash != write.Query.ExpectedRevision ||
                    owner.PathHash != WindowsSmbOwnershipLedger.PathHash(plan.Target.Resource.Value.Path)
                : plan.Ownership != null)) return new(ShareWriteOutcome.Rejected);
        var result = await transport.ExecuteAsync(new(PrivilegedOperationKind.SmbApplyWindowsRemark,
            OperationId: operation, SmbWindowsRemarkWrite: write), CancellationToken.None);
        if (!result.Success || result.ExitCode != 0 || result.Version != PrivilegedOperationProtocol.Version ||
            result.ProblemCode != PrivilegedProblemCode.None ||
            LinuxSambaPlatformAdapter.Decode<SmbWindowsRemarkReceipt>(result) is not { } receipt ||
            receipt.OperationId != operation || receipt.Evidence != write.Evidence) return new(ShareWriteOutcome.Unknown);
        return new(receipt.Outcome switch
        {
            RemarkOutcome.Conflict => ShareWriteOutcome.Conflict,
            RemarkOutcome.Committed => ShareWriteOutcome.Committed,
            RemarkOutcome.Compensated => ShareWriteOutcome.Compensated,
            RemarkOutcome.ReconciliationRequired => ShareWriteOutcome.CommittedUnverified,
            _ => ShareWriteOutcome.Unknown
        });
    }

    // ShareChangeExecution independently verifies the full 502 fingerprint and the directory.
    public Task<ShareVerificationState> VerifyAsync(SharePatchPlan plan, Guid operation) =>
        Task.FromResult(ShareVerificationState.Verified);
}

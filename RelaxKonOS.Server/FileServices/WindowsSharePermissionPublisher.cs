using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Server.FileServices;

// Register only after the isolated Windows preservation and access checks pass.
internal sealed class WindowsSharePermissionPublisher(IPrivilegedSmbOperations helper) : ISharePermissionPublisher
{
    public async Task<ShareWriteOutcome> PublishAsync(SharePermissionPlan plan, Guid operation)
    {
        var target = plan.Target.Resource;
        var query = new SmbWindowsPermissionsQuery(target.Value.Name, plan.Evidence.Before, plan.Intent.Changes);
        var write = new SmbWindowsPermissionWrite(query, plan.Evidence);
        if (operation == Guid.Empty || target.ProviderId != "windows.netshare" ||
            plan.Intent.ExpectedRevision != target.Revision || target.Revision != plan.Evidence.Before ||
            !plan.Ownership.HasCreationReceipt || plan.Ownership.SnapshotHash != target.Revision ||
            plan.Ownership.Name != target.Value.Name || !write.IsValid()) return ShareWriteOutcome.Rejected;

        var result = await helper.ApplyWindowsPermissionsAsync(write, operation, CancellationToken.None);
        if (!result.Success) return ShareWriteOutcome.Unknown;
        SmbWindowsPermissionReceipt? receipt;
        try { receipt = LinuxSambaPlatformAdapter.Decode<SmbWindowsPermissionReceipt>(result); }
        catch (FormatException) { return ShareWriteOutcome.Unknown; }
        if (receipt == null || receipt.OperationId != operation || receipt.Proof != plan.Evidence.Proof)
            return ShareWriteOutcome.Unknown;
        return receipt.Outcome switch
        {
            PermissionOutcome.Conflict => ShareWriteOutcome.Conflict,
            PermissionOutcome.Committed => ShareWriteOutcome.Committed,
            PermissionOutcome.Compensated => ShareWriteOutcome.Compensated,
            PermissionOutcome.ReconciliationRequired => ShareWriteOutcome.CommittedUnverified,
            _ => ShareWriteOutcome.Unknown
        };
    }

    // The independently observed configuration cannot prove a network user's effective access.
    public Task<ShareVerificationState> VerifyAsync(SharePermissionPlan plan, Guid operation) =>
        Task.FromResult(ShareVerificationState.ConfigurationOnly);
}

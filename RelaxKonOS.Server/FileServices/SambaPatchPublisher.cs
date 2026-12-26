using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.Privileged;

namespace RelaxKonOS.Server.FileServices;

// The Helper binds access changes to the administrator's exact pair of approved configurations.
internal sealed class SambaPatchPublisher(IPrivilegedOperationTransport transport) : ISharePatchPublisher
{
    public string ProviderId => "samba.disk";

    public Task<SharePatchPlan?> PrepareAsync(ShareChangeIntent intent, FileShareItem target,
        DirectorySecurityEvidence directory, SmbLinuxPatchEvidence? candidate, SmbWindowsRemarkEvidence? remark, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (candidate == null || remark != null || directory.Unix == null || directory.Windows != null ||
            intent.Kind != ShareChangeKind.Patch || intent.Patch is not { } patch ||
            target.Resource.ProviderId != ProviderId || target.Ownership != ShareOwnershipEvidence.NoRecord ||
            target.Resource.Value.Managed || target.Resource.Value.Drifted || target.Resource.Revision != intent.ExpectedRevision ||
            intent.ExpectedRevision == null || patch.Description != null && target.Resource.Value.Description == null ||
            patch.ReadOnly != null && (target.Resource.Value.DiskFlags is not
                { ReadOnly: not null, Available: true, GuestAllowed: false } flags || flags.ReadOnly == patch.ReadOnly))
            return Task.FromResult<SharePatchPlan?>(null);
        var command = new SmbLinuxPatchCommand(
            new(target.Resource.Value.Id, intent.ExpectedRevision, patch.Description, patch.ReadOnly), candidate);
        return Task.FromResult(command.IsValid() ? new SharePatchPlan(intent, target, directory,
            candidate.AfterHash!, candidate.BeforeHash!, Samba: command) : null);
    }

    public async Task<SharePatchReceipt> PublishAsync(SharePatchPlan plan, Guid operation)
    {
        if (plan.Samba is not { } command || !command.IsValid() || operation == Guid.Empty)
            return new(ShareWriteOutcome.Rejected);
        var result = await transport.ExecuteAsync(new(PrivilegedOperationKind.SmbPublishLinuxPatch,
            OperationId: operation, SmbPublication: command), CancellationToken.None);
        if (!result.Success || result.ExitCode != 0 || result.Version != PrivilegedOperationProtocol.Version ||
            result.ProblemCode != PrivilegedProblemCode.None ||
            LinuxSambaPlatformAdapter.Decode<SmbLinuxPatchReceipt>(result) is not { } receipt ||
            receipt.OperationId != operation) return new(ShareWriteOutcome.Unknown);
        if (receipt.Outcome == SambaPatchOutcome.Conflict) return new(ShareWriteOutcome.Conflict);
        if (receipt.Outcome == SambaPatchOutcome.Rejected) return new(ShareWriteOutcome.Rejected);
        if (receipt.PublishedRevision is not { Length: 64 } revision || !revision.All(Uri.IsHexDigit)
            || revision == command.Query.ExpectedRevision) return new(ShareWriteOutcome.Unknown);
        return receipt.Outcome switch
        {
            SambaPatchOutcome.ConfigurationOnly when command.Evidence.ReloadRequired == false =>
                new(ShareWriteOutcome.Committed, revision),
            SambaPatchOutcome.Reloaded when command.Evidence.ReloadRequired == true =>
                new(ShareWriteOutcome.Committed, revision),
            SambaPatchOutcome.Compensated => new(ShareWriteOutcome.Compensated, revision),
            _ => new(ShareWriteOutcome.Unknown)
        };
    }

    public Task<ShareVerificationState> VerifyAsync(SharePatchPlan plan, Guid operation) =>
        Task.FromResult(plan.Samba?.Evidence.ReloadRequired switch
        {
            true => ShareVerificationState.Verified,
            false => ShareVerificationState.ConfigurationOnly,
            _ => ShareVerificationState.Unknown
        });
}

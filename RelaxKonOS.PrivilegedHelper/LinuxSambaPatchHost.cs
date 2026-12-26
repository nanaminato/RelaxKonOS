using System.Runtime.Versioning;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.FileServices;

namespace RelaxKonOS.PrivilegedHelper;

public static partial class PrivilegedOperationExecutor
{
    [SupportedOSPlatform("linux")]
    private static async Task<PrivilegedOperationResult> ReviewSambaAsync(SmbLinuxPatchQuery query)
    {
        var ct = CancellationToken.None;
        var snapshot = await SambaNativeObservation.CaptureAsync(ct);
        if (snapshot is not { } live) return SmbOutput(new SmbLinuxPatchEvidence(null, null, null, "source_unavailable"));
        var evidence = SambaNativeObservation.Prepare(live.Graph, live.Entry, query, ct, out var plan);
        if (plan != null && IsSupportedDebianFamily())
        {
            var grant = query is { Description: null, ReadOnly: bool requested }
                ? SambaAccessPolicy.Revision(plan, requested, ct) : null;
            if ((query is { Description.Length: > 0, ReadOnly: null } || grant != null)
                && await SambaTestparm.CandidateAsync(plan.Candidate, ct))
                evidence = evidence with { CandidateValidated = true, AccessPolicyRevision = grant };
        }
        return SmbOutput(evidence);
    }

    [SupportedOSPlatform("linux")]
    private static async Task<PrivilegedOperationResult> PublishSambaPatchAsync(PrivilegedOperationRequest request)
    {
        if (request.OperationId is not { } id || id == Guid.Empty || !IsSupportedDebianFamily() ||
            request.SmbPublication is not { } command || !command.IsValid() ||
            request != new PrivilegedOperationRequest(PrivilegedOperationKind.SmbPublishLinuxPatch,
                OperationId: id, Correlation: request.Correlation, Version: request.Version, SmbPublication: command))
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "invalid Samba publication request");
        var ct = CancellationToken.None;
        await SambaManagedFile.Gate.WaitAsync(ct);
        try
        {
            var snapshot = await SambaNativeObservation.CaptureAsync(ct);
            if (snapshot is not { } live) return SmbOutput(new SmbLinuxPatchReceipt(id, SambaPatchOutcome.Conflict, null));
            var evidence = SambaNativeObservation.Prepare(live.Graph, live.Entry, command.Query, ct, out var plan);
            bool Authorized() => command.Query.ReadOnly is not bool requested ||
                plan != null && SambaAccessPolicy.Revision(plan, requested, ct) == command.Evidence.AccessPolicyRevision;
            if (plan == null || evidence != (command.Evidence with { CandidateValidated = false, AccessPolicyRevision = null })
                || !Authorized())
                return SmbOutput(new SmbLinuxPatchReceipt(id, SambaPatchOutcome.Conflict, null));
            var transaction = new SambaPatchTransaction(new LinuxSambaPatchHost(), Authorized);
            var outcome = await transaction.ApplyAsync(plan, ct);
            return SmbOutput(new SmbLinuxPatchReceipt(id, outcome, transaction.PublishedRevision));
        }
        finally { SambaManagedFile.Gate.Release(); }
    }

    [SupportedOSPlatform("linux")]
    private sealed class LinuxSambaPatchHost : ISambaPatchHost
    {
        public async Task<SambaSourceGraph?> CaptureAsync(SambaServiceEntry expected, CancellationToken ct)
        {
            var snapshot = await SambaNativeObservation.CaptureAsync(ct);
            return snapshot is { } live && live.Entry == expected ? live.Graph : null;
        }

        public Task<bool> ValidateAsync(SambaSourceGraph view, CancellationToken ct) =>
            SambaTestparm.CandidateAsync(view, ct);

        public Task<SambaInput?> ReplaceAsync(SambaExpansion target, ReadOnlyMemory<byte> bytes,
            Func<Task<bool>> current, CancellationToken ct) =>
            SambaManagedFile.ReplaceExternalAsync(target, bytes, current, ct);

        public async Task<bool> ValidateLiveAsync(SambaServiceEntry expected) =>
            expected == await ReadSambaEntryAsync() &&
            await SambaTestparm.LiveAsync(expected.Configuration, CancellationToken.None);

        public async Task<bool> ReloadAsync(SambaServiceEntry expected) =>
            expected.Pid > 1 && expected == await ReadSambaEntryAsync() &&
            (await RunFixedCommandAsync("/usr/bin/systemctl", ["reload", "smbd.service"],
                TimeSpan.FromSeconds(30), "Samba reload failed")).Success;

        public async Task<bool> HealthyAsync(SambaServiceEntry expected) =>
            expected == await ReadSambaEntryAsync() && await IsSmbHealthyAsync();
    }
}

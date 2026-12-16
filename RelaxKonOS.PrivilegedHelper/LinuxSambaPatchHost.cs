using System.Runtime.Versioning;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.FileServices;

namespace RelaxKonOS.PrivilegedHelper;

public static partial class PrivilegedOperationExecutor
{
    // Internal acceptance boundary only. No privileged operation dispatch until
    // effective source coverage and the platform publication gate are verified.
    [SupportedOSPlatform("linux")]
    internal static async Task<SambaPatchOutcome> ApplyReviewedSambaPatchAsync(SmbLinuxPatchQuery query,
        SmbLinuxPatchEvidence reviewed, CancellationToken ct)
    {
        if (!query.IsValid() || reviewed.Blocker != null || !IsSupportedDebianFamily())
            return SambaPatchOutcome.Rejected;
        await SambaManagedFile.Gate.WaitAsync(ct);
        try
        {
            var snapshot = await SambaNativeObservation.CaptureAsync(ct);
            if (snapshot is not { } live) return SambaPatchOutcome.Conflict;
            var evidence = SambaNativeObservation.Prepare(live.Graph, live.Entry, query, ct, out var plan);
            if (plan == null || evidence != reviewed) return SambaPatchOutcome.Conflict;
            return await new SambaPatchTransaction(new LinuxSambaPatchHost()).ApplyAsync(plan, ct);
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

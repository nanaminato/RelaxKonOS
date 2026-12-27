using System.Security.Cryptography;
using RelaxKonOS.Protocol.GatewayProxy;

namespace RelaxKonOS.PrivilegedHelper;

// Local administrator only. Reconciliation observes a state the administrator
// has established. It never replays a permit, reloads Squid or writes its files.
internal static class SquidListenerReconciliation
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (!OperatingSystem.IsLinux() || new LinuxUnixSocketFileSystem().EffectiveUserId != 0) return 77;
        var lookup = args is ["pending"];
        Guid id = default;
        if (!lookup && (args is not [var operation, "candidate" or "original"] ||
            !Guid.TryParseExact(operation, "D", out id) || id == Guid.Empty)) return 64;

        try
        {
            using var lease = SquidLinuxSource.AcquireListenerLock();
            using var journal = SquidLinuxSource.OpenListenerJournal(false);
            if (lookup)
            {
                if (journal.PendingImage() is not { } image) return 66;
                Console.WriteLine(image.Intent.OperationId.ToString("D"));
                return 0;
            }

            var original = args[1] == "original";
            var result = original
                ? new SquidPublishResult(SquidCommitState.Restored, SquidPublishOutcome.ReconciledOriginal)
                : new SquidPublishResult(SquidCommitState.Published, SquidPublishOutcome.ReconciledCandidate);
            if (journal.AlreadyReconciled(id, result)) return 0;
            if (journal.PendingImage() is not { } pending || pending.Intent.OperationId != id) return 66;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var host = SquidListenerPublication.CreateHost(pending.Instance, pending.Intent, (_, _) => Task.FromResult(false));
            if (!await new SquidListenerTransaction(host, TimeProvider.System).VerifyRecoveryAsync(pending, original, deadline.Token)) return 66;
            deadline.Token.ThrowIfCancellationRequested();
            journal.Finish(pending.Intent, result);
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or
            TimeoutException or OperationCanceledException or System.ComponentModel.Win32Exception or
            System.Text.Json.JsonException or CryptographicException)
        {
            return 66;
        }
    }
}

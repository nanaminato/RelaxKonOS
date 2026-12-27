using System.Text.Json;
using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

internal static class SquidListenerPublication
{
    internal static LinuxSquidListenerHost CreateHost(SquidInstance instance, SquidPublishIntent intent,
        Func<SquidPublishIntent, CancellationToken, Task<bool>> authorized)
    {
        async Task<bool> Ready(SquidPublishIntent current, CancellationToken token)
        {
            if (!OperatingSystem.IsLinux() || current != intent || SquidOperations.MaintenancePending() || PrivilegedOperationExecutor.HasPendingSquidPackage())
                return false;
            var inventory = await SquidOperations.InspectRecoveryAsync(new SquidLinuxSource(), SquidLinuxSource.ListenerMarker(), token);
            return new[] { inventory.Publication, inventory.Lifecycle, inventory.Account }.All(item =>
                item is { Marker: SquidMarkerState.Missing, Journal: SquidJournalState.NoRecords or SquidJournalState.Recorded });
        }

        return new LinuxSquidListenerHost(instance.Entry ?? throw new IOException(), LinuxSquidListenerHost.Root,
            authorized, Ready, SquidLinuxSource.ObserveInstanceAsync, SquidLinuxSource.ParseAsync,
            (trial, token) => SquidLinuxSource.ProbeListenerAsync(instance, trial, token));
    }

    internal static async Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request)
    {
        static PrivilegedOperationResult Invalid() => new(false, 64, ProblemCode: PrivilegedProblemCode.InvalidRequest);
        var query = request.Operation == PrivilegedOperationKind.SquidListenerReceipt;
        if ((!query && request.Operation != PrivilegedOperationKind.SquidPublishListener) ||
            request.OperationId is not Guid id || id == Guid.Empty || request.Correlation?.IsValid() != true ||
            request.Correlation.OperationId != id || request.Correlation.Action != "privileged.operation" ||
            request.SquidPublication is not { } command || query != (command.Check == null) ||
            request != new PrivilegedOperationRequest(request.Operation, OperationId: id,
                Correlation: request.Correlation, SquidPublication: command)) return Invalid();
        try { command.OnDeserialized(); }
        catch (JsonException) { return Invalid(); }
        if (!OperatingSystem.IsLinux())
            return new(false, 69, ProblemCode: PrivilegedProblemCode.UnsupportedOperation);

        PrivilegedOperationResult Reply(SquidPublishResult result) => new(true, SquidListenerReceipt: new(id, result));
        try
        {
            if (query)
            {
                using var journal = SquidLinuxSource.OpenListenerJournal(false);
                return Reply(journal.Query(command.Scope, id));
            }

            var expires = command.ExpiresAt!.Value;
            var now = DateTimeOffset.UtcNow;
            if (expires <= now || expires > now.AddMinutes(2))
                return Reply(new(SquidCommitState.NotSubmitted, SquidPublishOutcome.Conflict));
            using var deadline = new CancellationTokenSource(expires - now);
            var ct = deadline.Token;
            var intent = new SquidPublishIntent(id, command.Scope, command.Check!, command.CandidateHash!, expires);
            var instance = await SquidLinuxSource.InspectInstanceAsync(ct);
            if (instance.Entry == null || intent.Check.Instance != instance.Identity)
                return Reply(new(SquidCommitState.NotSubmitted, SquidPublishOutcome.Conflict));

            var host = CreateHost(instance, intent,
                (current, token) => Task.FromResult(current == intent && !token.IsCancellationRequested && expires > DateTimeOffset.UtcNow));
            return Reply(await new SquidListenerTransaction(host, TimeProvider.System).ApplyAsync(intent, ct, reserve: true));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or
            TimeoutException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            return Reply(new(SquidCommitState.Unknown, SquidPublishOutcome.Reconcile));
        }
    }
}

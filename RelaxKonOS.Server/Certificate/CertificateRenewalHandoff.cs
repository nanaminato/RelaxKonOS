using RelaxKonOS.Protocol.Stateless;

namespace RelaxKonOS.Server.Certificate;

internal sealed partial class CertificateRenewalRunRepository
{
    // The host installation lock and repository gate cover this entire admission.
    // An open scan keeps its request key, including when the other executor takes over.
    private sealed class ScanAdmission(CertificateRenewalRunRepository repository, List<Run> history,
        Run? previous, Run target, string? stamp, CertificateOperationStore operations, CancellationToken stopping)
        : ITaskHandoffHost
    {
        private string? _published;

        internal async Task ClaimAsync()
        {
            stopping.ThrowIfCancellationRequested();
            if (previous?.ExecutorId is { } from && from != target.ExecutorId)
            {
                var task = new ContinuousTaskDescriptor(target.Id, ContinuousTaskDomain.CertificateRenewal, from,
                    UserExecution.ServerProcessIdentity.RequireTaskIdentity(), "daily after scan completion", target.StartedAt,
                    null, null, null, false, TaskHandoffDisposition.Continue);
                var result = await new ContinuousTaskHandoffCoordinator(this).HandoffAsync(task,
                    new(target.Id, from, target.ExecutorId!, TaskHandoffDisposition.HandedOff), stopping);
                if (result is not { Stage: TaskHandoffStage.Activated, Disposition: TaskHandoffDisposition.HandedOff }
                    || result.ActiveExecutorId != target.ExecutorId)
                    throw new InvalidDataException("Renewal handoff could not be verified.");
                Console.WriteLine(target.ExecutorId == Core ? "certificate.renewal_handoff_core" : "certificate.renewal_handoff_offline");
                return;
            }

            // A historical scan with no recorded executor cannot attest a transfer.
            // Check its receipts before establishing the first recorded owner.
            if (!await SettledAsync(stopping) || !Ready() || !await PublishAsync() || !Verified())
                throw new InvalidDataException("Renewal admission could not be verified.");
        }

        private bool Unchanged()
        {
            var last = repository.Read(out var current).LastOrDefault();
            return current == stamp && last?.Id == previous?.Id && last?.ExecutorId == previous?.ExecutorId;
        }

        private Task<bool> SettledAsync(CancellationToken ct) => previous == null ? Task.FromResult(true) :
            operations.ScanOperationsSettledAsync(previous.ToSlot().RequestKey, previous.Operations, ct);

        private bool Ready() => !stopping.IsCancellationRequested && repository._executor == target.ExecutorId && Unchanged();

        private async Task<bool> PublishAsync()
        {
            if (previous?.Id == target.Id) history[^1] = target;
            else history.Add(target);
            _published = await repository.SaveAsync(history, stamp, stopping);
            return true;
        }

        private bool Verified()
        {
            var last = repository.Read(out var current).LastOrDefault();
            return current == _published && last is { CompletedAt: null } && last.Id == target.Id &&
                last.ExecutorId == target.ExecutorId && last.StartedAt == target.StartedAt &&
                last.Operations.SequenceEqual(target.Operations) && last.Rejected == target.Rejected &&
                last.OfflineExpiry?.At == target.OfflineExpiry?.At &&
                (last.OfflineExpiry?.Warning ?? []).SequenceEqual(target.OfflineExpiry?.Warning ?? []) &&
                (last.OfflineExpiry?.Expired ?? []).SequenceEqual(target.OfflineExpiry?.Expired ?? []) &&
                (last.RejectedCertificates ?? []).SequenceEqual(target.RejectedCertificates ?? []);
        }

        public Task<bool> FreezeExecutorAsync(Guid id, string executor, CancellationToken ct) =>
            Task.FromResult(id == target.Id && executor == previous?.ExecutorId && Unchanged());

        public Task<bool> VerifyLastBatchCompletedAsync(Guid id, string executor, CancellationToken ct) =>
            id == target.Id && executor == previous?.ExecutorId ? SettledAsync(ct) : Task.FromResult(false);

        public Task<bool> VerifyTargetReadyAsync(Guid id, string executor, CancellationToken ct) =>
            Task.FromResult(id == target.Id && executor == target.ExecutorId && Ready());

        public Task<bool> ActivateExecutorAsync(Guid id, string executor, CancellationToken ct) =>
            id == target.Id && executor == target.ExecutorId ? PublishAsync() : Task.FromResult(false);

        public Task<bool> VerifyNextTriggerAsync(Guid id, string executor, CancellationToken ct) =>
            Task.FromResult(id == target.Id && executor == target.ExecutorId && Verified());

        public Task<bool> ResumeExecutorAsync(Guid id, string executor, CancellationToken ct) =>
            Task.FromResult(id == target.Id && executor == previous?.ExecutorId && _published == null && Unchanged());
    }
}

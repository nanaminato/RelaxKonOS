namespace RelaxKonOS.Protocol.Stateless;

public interface ITaskHandoffHost
{
    Task<bool> FreezeExecutorAsync(Guid taskId, string executorId, CancellationToken ct);
    Task<bool> VerifyLastBatchCompletedAsync(Guid taskId, string executorId, CancellationToken ct);
    Task<bool> VerifyTargetReadyAsync(Guid taskId, string toExecutorId, CancellationToken ct);
    Task<bool> ActivateExecutorAsync(Guid taskId, string toExecutorId, CancellationToken ct);
    Task<bool> VerifyNextTriggerAsync(Guid taskId, string toExecutorId, CancellationToken ct);
    Task<bool> ResumeExecutorAsync(Guid taskId, string executorId, CancellationToken ct);
}

public sealed class ContinuousTaskHandoffCoordinator(ITaskHandoffHost host)
{
    public async Task<TaskHandoffReceipt> HandoffAsync(
        ContinuousTaskDescriptor task, TaskHandoffRequest request, CancellationToken ct)
    {
        task.OnDeserialized();
        request.OnDeserialized();
        if (task.TaskId != request.TaskId || task.ExecutorId != request.FromExecutorId)
            return new(task.TaskId, TaskHandoffStage.Idle, TaskHandoffDisposition.Blocked, task.ExecutorId, "handoff.executorMismatch");

        // Security-mandatory tasks (e.g. credential expiry) must never be downgraded to ConfirmedPaused.
        if (task.SecurityMandatory && request.RequestedDisposition == TaskHandoffDisposition.ConfirmedPaused)
            return new(task.TaskId, TaskHandoffStage.Idle, TaskHandoffDisposition.Blocked, task.ExecutorId, "handoff.securityMandatoryCannotPause");

        // 1. Freeze old scheduler
        if (!await host.FreezeExecutorAsync(task.TaskId, task.ExecutorId, ct))
            return new(task.TaskId, TaskHandoffStage.Idle, TaskHandoffDisposition.Blocked, task.ExecutorId, "handoff.freezeFailed");

        // A pause also requires a settled batch. It has no target executor.
        var pause = request.RequestedDisposition == TaskHandoffDisposition.ConfirmedPaused;
        if (!await host.VerifyLastBatchCompletedAsync(task.TaskId, task.ExecutorId, ct) ||
            (!pause && !await host.VerifyTargetReadyAsync(task.TaskId, request.ToExecutorId, ct)))
        {
            var resumed = await host.ResumeExecutorAsync(task.TaskId, task.ExecutorId, CancellationToken.None);
            return new(task.TaskId, resumed ? TaskHandoffStage.Idle : TaskHandoffStage.Reconcile,
                TaskHandoffDisposition.Blocked, task.ExecutorId,
                resumed ? "handoff.preflightBlocked" : "handoff.rollbackFailed");
        }

        if (pause)
            return new(task.TaskId, TaskHandoffStage.Frozen, TaskHandoffDisposition.ConfirmedPaused, task.ExecutorId, null);

        // 4. Activate new executor
        if (!await host.ActivateExecutorAsync(task.TaskId, request.ToExecutorId, ct))
        {
            var resumed = await host.ResumeExecutorAsync(task.TaskId, task.ExecutorId, CancellationToken.None);
            return new(task.TaskId, resumed ? TaskHandoffStage.Idle : TaskHandoffStage.Reconcile,
                TaskHandoffDisposition.Blocked, task.ExecutorId,
                resumed ? "handoff.activationFailed" : "handoff.rollbackFailed");
        }

        // 5. Verify next trigger on new executor
        if (!await host.VerifyNextTriggerAsync(task.TaskId, request.ToExecutorId, CancellationToken.None))
            return new(task.TaskId, TaskHandoffStage.Reconcile, TaskHandoffDisposition.Blocked,
                request.ToExecutorId, "handoff.triggerUnverified");

        return new(task.TaskId, TaskHandoffStage.Activated, TaskHandoffDisposition.HandedOff,
            request.ToExecutorId, null);
    }
}

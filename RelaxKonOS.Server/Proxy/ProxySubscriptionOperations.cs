using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.ServerModule.Proxy.Contracts;

namespace RelaxKonOS.Server.Proxy;

/// <summary>Queues values only; accepted work owns a scope independent of the HTTP request.</summary>
public sealed class ProxySubscriptionOperations(ProxyOperationStore operations, IServiceScopeFactory scopes)
{
    internal const string EntryType = "RelaxKonOS.ServerModule.Proxy.ProxyQueuedSubscriptionExecutor";
    internal ProxyExecutionCodeGate Execution { private get; init; } = ProxySubscriptionContentNormalizer.BundledGate;

    internal Task<ProxyOperationDto> EnqueueAsync(string key,
        ProxySubscriptionOperation operation, Guid subscriptionId, Guid userId, Guid workspaceId,
        Func<Task<bool>> canAdmit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(canAdmit);
        if (userId == Guid.Empty || workspaceId == Guid.Empty)
            throw new ProxyOperationValidationException(ProxyProblemCodes.PermissionDenied);
        if ((operation == ProxySubscriptionOperation.RefreshAll) != (subscriptionId == Guid.Empty))
            throw new ProxyOperationValidationException(ProxyProblemCodes.SubscriptionInvalid);
        var actor = userId.ToString("D");
        var kind = operation switch
        {
            ProxySubscriptionOperation.RefreshAll => ProxyOperationStore.RefreshBatchKind,
            ProxySubscriptionOperation.Refresh => "subscription.refresh",
            ProxySubscriptionOperation.Activate => "subscription.activate",
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        // The same workspace owner can recover an accepted request from a new device.
        var identity = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { kind, subscriptionId, userId, workspaceId })));
        var scopeFactory = scopes;
        var ledger = operations;
        var execution = Execution;
        return ledger.EnqueueIdentifiedAsync(key, kind, (operationId, _, holdExecution, token) =>
            ProxyOperationScope.RunAsync(scopeFactory, actor, kind, async (services, stopping) =>
            {
                var actions = services.GetRequiredService<IProxySubscriptionActions>();
                var code = execution.Acquire();
                holdExecution(code);
                var executor = code.Create<IProxyQueuedSubscriptionExecutor>(
                    EntryType, actions, new Batch(ledger, actions));
                return await RunAsync(executor, operation, subscriptionId, operationId, stopping);
            }, token), ct, identity, canAdmit);
    }

    private static async Task<string?> RunAsync(IProxyQueuedSubscriptionExecutor executor, ProxySubscriptionOperation operation,
        Guid subscriptionId, Guid operationId, CancellationToken ct)
    {
        try { return await executor.ExecuteAsync(operation, subscriptionId, operationId, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (ProxySubscriptionException error) { throw new ProxySubscriptionException(error.ProblemCode); }
        catch (Exception) { throw new InvalidOperationException("Proxy subscription execution failed."); }
    }

    private sealed class Batch(ProxyOperationStore operations, IProxySubscriptionActions actions) : IProxySubscriptionBatch
    {
        public string InvalidSubscription => ProxyProblemCodes.SubscriptionInvalid;
        public bool RequiresRecovery(string? problem) => problem == ProxyProblemCodes.RecoveryRequired;

        public async Task<IReadOnlyList<ProxySubscriptionStep>> PlanAsync(Guid operationId, CancellationToken ct)
        {
            var ids = await actions.ListIdsAsync(ct);
            var plan = await operations.PlanRefreshBatchAsync(operationId, ids, ct);
            return plan.Select(step => new ProxySubscriptionStep(step.SubscriptionId, step.OperationId)).ToArray();
        }

        public Task StartAsync(Guid operationId, Guid stepId) => operations.StartRefreshStepAsync(operationId, stepId);

        public Task FinishAsync(Guid operationId, Guid stepId, string? problem) =>
            operations.FinishRefreshStepAsync(operationId, stepId, problem);
    }
}

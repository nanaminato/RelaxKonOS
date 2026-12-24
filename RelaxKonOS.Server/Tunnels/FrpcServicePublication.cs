using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Tunnels;

internal sealed partial class FrpcServiceReader
{
    internal async Task<FrpcServiceOutcome> SendAsync(PrivilegedOperationKind kind, Guid id,
        FrpcPublicationCommand command, CancellationToken ct)
    {
        if (!Supported || !OperatingSystem.IsLinux()) return FrpcServiceOutcome.Reconcile;
        var response = await helper.ExecuteAsync(new(kind, OperationId: id, FrpcPublication: command), ct);
        return Supported && response.FrpcPublicationReceipt is { } receipt &&
            response == new PrivilegedOperationResult(true, FrpcPublicationReceipt: receipt) &&
            receipt.OperationId == id && receipt.Target == command.Target && Enum.IsDefined(receipt.Outcome)
                ? receipt.Outcome : FrpcServiceOutcome.Reconcile;
    }
}

internal sealed partial class FrpcPublicationTransaction
{
    private static readonly FrpcPublishResult Unknown = new(FrpcCommitState.Unknown, FrpcPublishOutcome.Reconcile);

    private async Task<FrpcPublishResult> QueryServiceAsync(ObservationScope scope, Guid id,
        FrpcPublicationEntry entry, Func<CancellationToken, Task<bool>> permitted, CancellationToken ct)
    {
        if (observer.Services == null) return Unknown;
        var outcome = await observer.Services.SendAsync(PrivilegedOperationKind.FrpcPublicationStatus, id,
            new(Guid.ParseExact(entry.Service, "N"), ScopeKey(scope), null), ct);
        if (!await permitted(ct) || await store.PublicationByIdAsync(scope, id, ct) == null) return Denied;
        return await FinishServiceAsync(scope, id, entry, outcome);
    }

    private async Task<FrpcPublishResult> ApplyServiceAsync(ObservationScope scope, FrpcTarget target,
        FrpcPublicationEntry entry, FrpcPublishReview review, Func<CancellationToken, Task<bool>> permitted, CancellationToken ct)
    {
        if (observer.Services == null) return Denied;
        using var lease = await host.AcquireAsync(target, entry.ProfileId, ct);
        using var input = await store.PreparePublishAsync(scope, review.Intent, review, observer, secrets, module, permitted, ct, entry);
        if (input?.Change is not { } change) return Conflict;

        // From the durable claim onward the only safe retry is a receipt query.
        try
        {
            if (ct.IsCancellationRequested || clock.GetUtcNow() >= review.ExpiresAt ||
                !await permitted(CancellationToken.None) ||
                (await store.PublicationAsync(scope, review, CancellationToken.None))?.State != "Pending")
                return await FinishServiceAsync(scope, review.OperationId, entry, FrpcServiceOutcome.Conflict);
            var result = await observer.Services.SendAsync(PrivilegedOperationKind.FrpcPublishService,
                review.OperationId, new(change.Query.Target, ScopeKey(scope), change), CancellationToken.None);
            return await FinishServiceAsync(scope, review.OperationId, entry, result);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return Unknown; }
    }

    private async Task<FrpcPublishResult> FinishServiceAsync(ObservationScope scope, Guid id,
        FrpcPublicationEntry entry, FrpcServiceOutcome outcome)
    {
        var state = outcome switch
        {
            FrpcServiceOutcome.Verified => FrpcPublicationState.Verified,
            FrpcServiceOutcome.Restored => FrpcPublicationState.Restored,
            FrpcServiceOutcome.Conflict => FrpcPublicationState.Rejected,
            _ => FrpcPublicationState.Pending
        };
        if (state == FrpcPublicationState.Pending) return Unknown;
        try { await store.CompleteAsync(scope, id, entry.ReviewHash, state); }
        catch (InvalidOperationException)
        {
            if ((await store.PublicationByIdAsync(scope, id, default))?.State != state.ToString()) return Unknown;
        }
        return state switch
        {
            FrpcPublicationState.Verified => new(FrpcCommitState.Published, FrpcPublishOutcome.Verified),
            FrpcPublicationState.Restored => new(FrpcCommitState.Restored, FrpcPublishOutcome.Compensated),
            _ => Conflict
        };
    }
}

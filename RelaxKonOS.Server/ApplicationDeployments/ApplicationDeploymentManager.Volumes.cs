using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.ApplicationDeployments;

internal sealed partial class ApplicationDeploymentManager
{
    internal Func<CancellationToken, Task<LocalDockerInventoryReader>> OpenRemovalInventory { get; init; } =
        runtime.OpenRetainedVolumeEngineAsync;

    private sealed record VolumeApproval(RetainedVolumeReview Review, ApplicationDeploymentCatalogStore.SelectedVolume Selection);

    private static IDataProtector VolumeProofs(BusinessRemovalScope scope) =>
        RemovalProofs.CreateProtector("volume").CreateProtector(scope.Binding);

    private static bool VolumeReadFailure(Exception error) => error is DockerReadException or IOException or
        HttpRequestException or UnauthorizedAccessException or InvalidOperationException or TimeoutException or
        OperationCanceledException or JsonException or FormatException;

    internal async Task<RetainedVolumeReview> ReviewVolumeAsync(Guid id, string key, BusinessRemovalScope scope, CancellationToken ct)
    {
        var selection = catalog.SelectVolume(id, key, scope, secrets);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var reader = await OpenRemovalInventory(budget.Token);
            await reader.ReviewVolumeAsync(selection.Binding, budget.Token);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && VolumeReadFailure(error)) { throw RemovalConflict(); }
        if (selection != catalog.SelectVolume(id, key, scope, secrets)) throw RemovalConflict();
        var review = new RetainedVolumeReview($"uplan-{Guid.NewGuid():N}", id, key, selection.Binding.Name,
            selection.InstancePlan, DateTimeOffset.UtcNow.AddMinutes(2), "");
        return review with { Proof = VolumeProofs(scope).Protect(JsonSerializer.Serialize(new VolumeApproval(review, selection))) };
    }

    internal async Task<RetainedVolumeReceipt> ApplyVolumeAsync(Guid id, string key, BusinessRemovalScope scope,
        RetainedVolumeRequest request, Func<bool> authorized, CancellationToken ct)
    {
        if (request is not { Review: { Proof.Length: > 0 and <= 4096 } review } || request.ConfirmedApplicationId != id ||
            review.ApplicationId != id || review.Key != key || request.ConfirmedVolumeName != review.Name || !authorized())
            throw RemovalConflict();
        VolumeApproval? approval;
        try { approval = JsonSerializer.Deserialize<VolumeApproval>(VolumeProofs(scope).Unprotect(review.Proof)); }
        catch (Exception error) when (error is FormatException or CryptographicException or JsonException)
        {
            throw RemovalConflict();
        }
        if (approval?.Review != (review with { Proof = "" })) throw RemovalConflict();
        if (catalog.VolumeReceipt(id, key, review.PlanId, scope) is { } prior) return prior;
        if (review.ExpiresAt <= DateTimeOffset.UtcNow || catalog.SelectVolume(id, key, scope, secrets) != approval.Selection)
            throw RemovalConflict();

        // This cleanup runs after the application definition and worker are
        // gone. Replays above never need the Engine, new removals do.
        using var admission = ApplicationDeploymentCoordinator.RequireEngine();
        var binding = approval.Selection.Binding;
        var target = new RecordRemovalDriver.Selection($"application-deployments.volumes.{binding.Identity}",
            "relaxkonos.application-deployments", "Permanently remove only the reviewed detached local volume.");
        RetainedVolumeReceipt? receipt = null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        void Reserve()
        {
            if (!authorized() || review.ExpiresAt <= DateTimeOffset.UtcNow) throw RemovalConflict();
            budget.Token.ThrowIfCancellationRequested();
            receipt = catalog.BeginVolumeRemoval(approval.Selection, review.PlanId, scope, secrets);
        }
        async Task<int> Remove()
        {
            RetainedVolumeOutcome outcome;
            try
            {
                using var reader = await OpenRemovalInventory(budget.Token);
                outcome = await reader.RemoveDetachedVolumeAsync(binding, Reserve, budget.Token);
            }
            catch (Exception error) when (VolumeReadFailure(error))
            {
                if (receipt != null) return 0;
                ct.ThrowIfCancellationRequested();
                throw RemovalConflict();
            }
            if (outcome == RetainedVolumeOutcome.Unverified) return 0;
            receipt = catalog.FinishVolumeRemoval(binding, receipt!, outcome);
            return outcome == RetainedVolumeOutcome.Removed ? 1 : 0;
        }
        var completed = await RecordRemovalDriver.ExecuteAsync(review.PlanId, review.ExpiresAt, binding.Identity,
            binding.Identity, 1, Remove, authorized, ct, target);
        if (receipt == null || completed != (receipt.Outcome == RetainedVolumeOutcome.Removed)) throw RemovalConflict();
        return receipt;
    }
}

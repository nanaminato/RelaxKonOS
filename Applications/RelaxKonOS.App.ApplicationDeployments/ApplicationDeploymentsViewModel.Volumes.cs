using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Browser;

namespace RelaxKonOS.App.ApplicationDeployments;

public sealed partial class ApplicationDeploymentsViewModel
{
    public Func<IReadOnlyList<RetainedVolumeDto>, Task<RetainedVolumeDto?>>? SelectRetainedVolumeAsync { get; set; }

    private static bool ValidVolumeReceipt(RetainedVolumeDto row, RetainedVolumeReceipt receipt) =>
        receipt.ApplicationId == row.ApplicationId && receipt.Key == row.Key && receipt.RecordedAt != default
        && BrowserApiRoutes.IsRemovalPlanId(receipt.PlanId) && Enum.IsDefined(receipt.Outcome);

    private static bool ValidVolume(RetainedVolumeDto row) =>
        row is { ApplicationId: var id, Key: { Length: >= 1 and <= 32 } key } && id != Guid.Empty
        && char.IsAsciiLetterLower(key[0]) && key.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_')
        && (row.Name == "relaxkonos-ad-" + id.ToString("N")[..12] + "-" + key
            || row.Name == $"relaxkonos-ca-{id:N}_{key}")
        && BrowserApiRoutes.IsRemovalPlanId(row.InstanceRemovalPlanId) && row.RetiredAt != default
        && (row.LastAttempt == null || ValidVolumeReceipt(row, row.LastAttempt));

    [RelayCommand]
    private async Task ManageRetainedVolumesAsync()
    {
        if (!CanAct || !CanTransfer || ConfirmAsync == null || SelectRetainedVolumeAsync == null) return;
        const string root = DeploymentText.Prefix + ".volumes.";
        IsBusy = true;
        StatusText = ErrorText = DeploymentMessage.Literal(string.Empty);
        var submitted = false;
        try
        {
            var rows = await _client.ListRetainedVolumesAsync();
            if (!CanTransfer) return;
            if (rows.Count == 0) { StatusText = Message(root + "empty"); return; }
            if (!rows.All(ValidVolume) || rows.Select(r => r.Name).Distinct().Count() != rows.Count ||
                rows.Select(r => (r.ApplicationId, r.Key)).Distinct().Count() != rows.Count)
                throw new InvalidDataException();
            var row = await SelectRetainedVolumeAsync(rows);
            if (row == null || !CanTransfer) return;
            if (!rows.Contains(row) || row.LastAttempt?.Outcome is RetainedVolumeOutcome.Unverified or RetainedVolumeOutcome.Removed)
                throw new InvalidDataException();
            var id = row.ApplicationId;
            var review = await _client.ReviewRetainedVolumeAsync(id, row.Key);
            if (!CanTransfer) return;
            if (review.ApplicationId != id || review.Key != row.Key || review.Name != row.Name ||
                review.InstanceRemovalPlanId != row.InstanceRemovalPlanId || !BrowserApiRoutes.IsRemovalPlanId(review.PlanId) ||
                review.PlanId == row.LastAttempt?.PlanId || review.Proof is not { Length: > 0 and <= 4096 } ||
                review.ExpiresAt <= DateTimeOffset.UtcNow) throw new InvalidDataException();
            if (!await ConfirmAsync(Message(root + "confirm", row.Name, id.ToString("D"))) || !CanTransfer) return;
            if (review.ExpiresAt <= DateTimeOffset.UtcNow) throw new InvalidDataException();
            submitted = true;
            RetainedVolumeReceipt receipt;
            try { receipt = await _client.ApplyRetainedVolumeAsync(id, row.Key, new(review, id, row.Name)); }
            catch (ApplicationDeploymentClientException error) when (error.StatusCode is 400 or 403 or 409)
            {
                submitted = false;
                throw;
            }
            catch (Exception error) when (RemovalError(error) && CanTransfer)
            {
                receipt = await _client.GetRetainedVolumeReceiptAsync(id, row.Key, review.PlanId);
            }
            if (!CanTransfer) return;
            if (!ValidVolumeReceipt(row, receipt) || receipt.PlanId != review.PlanId) throw new InvalidDataException();
            if (receipt.Outcome == RetainedVolumeOutcome.Removed) StatusText = Message(root + "removed", row.Name);
            else ErrorText = Message(root + (receipt.Outcome == RetainedVolumeOutcome.Rejected ? "refused" : "unknown"));
        }
        catch (Exception error) when (RemovalError(error))
        {
            if (CanTransfer) ErrorText = Message(root + (submitted ? "unknown" : "refused"));
        }
        finally { IsBusy = false; }
    }
}

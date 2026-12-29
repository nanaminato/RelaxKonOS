using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Browser;

namespace RelaxKonOS.App.ApplicationDeployments;

public sealed partial class ApplicationDeploymentsViewModel
{
    private static bool RemovalError(Exception error) => IsExpected(error)
        || error is InvalidDataException or OperationCanceledException or System.Text.Json.JsonException;
    private sealed record PendingRemoval(Guid Id, string Name, string Plan);
    private PendingRemoval? _pendingCatalog;
    [ObservableProperty] private bool _hasPendingCatalogRemoval;

    private static void ValidateCatalogReview(CatalogRemovalReview review, Guid id, string name, Guid revision)
    {
        if (review.ApplicationId != id || review.Name != name || review.RevisionId != revision
            || !BrowserApiRoutes.IsRemovalPlanId(review.PlanId) || review.Proof is not { Length: > 0 and <= 4096 }
            || review.RevisionCount < 1 || review.SecretVersionCount < 0 || review.PreservedVolumeCount < 0
            || review.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new InvalidDataException();
    }

    public Func<CatalogUninstallAuthorization, Func<bool>, Task>? ShowCatalogGrantAsync { get; set; }

    [RelayCommand]
    private async Task AuthorizeCatalogUninstallAsync()
    {
        if (!CanAct || !CanTransfer || !ShowReinstallAction || ConfirmAsync == null || ShowCatalogGrantAsync == null ||
            _pendingCatalog != null || SelectedApplication is not { } app || app.Model.CurrentRevisionId is not { } revision)
            return;
        bool Current() => CanTransfer && ReferenceEquals(SelectedApplication, app) && ShowReinstallAction;
        IsBusy = true;
        ErrorText = StatusText = DeploymentMessage.Literal(string.Empty);
        CatalogUninstallAuthorization? issued = null;
        var uncertain = false;
        try
        {
            var review = await _client.ReviewCatalogUninstallAsync(app.Id);
            if (!Current()) return;
            ValidateCatalogReview(review, app.Id, app.Name, revision);
            if (!await ConfirmAsync(Message(DeploymentText.Prefix + ".catalog.confirm_grant", app.Name,
                app.Id.ToString("D"), review.RevisionCount, review.SecretVersionCount, review.PreservedVolumeCount))
                || !Current()) return;
            ValidateCatalogReview(review, app.Id, app.Name, revision);
            uncertain = true;
            var grant = await _client.AuthorizeCatalogUninstallAsync(app.Id, new(review, app.Id, app.Name));
            if (!ApplicationDeploymentApiRoutes.IsCatalogUninstallAuthorization(grant.AuthorizationId) ||
                !grant.AuthorizationId.StartsWith($"dpl-{app.Id:N}-", StringComparison.Ordinal))
                throw new InvalidDataException();
            issued = grant;
            if (grant.ApplicationId != app.Id || grant.PlanId != review.PlanId ||
                grant.ExpiresAt > review.ExpiresAt || grant.ExpiresAt <= DateTimeOffset.UtcNow)
                throw new InvalidDataException();
            uncertain = false;
            if (!Current()) return;
            await ShowCatalogGrantAsync(grant, Current);
            if (Current()) StatusText = Message(DeploymentText.Prefix + ".uninstall_closed");
        }
        catch (Exception) { if (Current()) ErrorText = Message(DeploymentText.Prefix + ".catalog.grant_failed"); }
        finally
        {
            if (issued != null)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                try
                {
                    await _client.RevokeCatalogUninstallAsync(issued.AuthorizationId, deadline.Token);
                    uncertain = false;
                }
                catch (Exception) { uncertain = true; }
            }
            if (uncertain && Current())
            {
                StatusText = DeploymentMessage.Literal(string.Empty);
                ErrorText = Message(DeploymentText.Prefix + ".uninstall_uncertain");
            }
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RemoveCatalogInstanceAsync()
    {
        if (!CanAct || !CanTransfer || !ShowReinstallAction || ConfirmAsync == null || _pendingCatalog != null
            || SelectedApplication is not { } app || app.Model.CurrentRevisionId is not { } revision) return;
        bool Current() => CanTransfer && ReferenceEquals(SelectedApplication, app) && ShowReinstallAction;
        IsBusy = true;
        ErrorText = DeploymentMessage.Literal(string.Empty);
        try
        {
            var review = await _client.ReviewCatalogRemovalAsync(app.Id);
            if (!Current()) return;
            ValidateCatalogReview(review, app.Id, app.Name, revision);
            if (!await ConfirmAsync(Message(DeploymentText.Prefix + ".catalog.confirm_remove", app.Name,
                app.Id.ToString("D"), review.RevisionCount, review.SecretVersionCount, review.PreservedVolumeCount))
                || !Current()) return;
            if (review.ExpiresAt <= DateTimeOffset.UtcNow) throw new InvalidDataException();
            var pending = new PendingRemoval(app.Id, app.Name, review.PlanId);
            _pendingCatalog = pending;
            HasPendingCatalogRemoval = true;
            CatalogRemovalReceipt receipt;
            try { receipt = await _client.ApplyCatalogRemovalAsync(app.Id, new(review, app.Id, app.Name)); }
            catch (ApplicationDeploymentClientException error) when (error.StatusCode is 400 or 403 or 409)
            {
                _pendingCatalog = null;
                HasPendingCatalogRemoval = false;
                throw;
            }
            catch (Exception error) when (RemovalError(error) && CanTransfer)
            {
                // A lost response is never a reason to send a second destructive request.
                receipt = await _client.GetCatalogRemovalReceiptAsync(app.Id, pending.Plan);
            }
            await AcceptCatalogReceiptAsync(pending, receipt);
        }
        catch (Exception error) when (RemovalError(error))
        {
            if (CanTransfer) ErrorText = Message(DeploymentText.Prefix + (_pendingCatalog != null
                ? ".catalog.unverified" : ".catalog.refused"));
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task CheckCatalogRemovalAsync()
    {
        if (!CanAct || !CanTransfer || _pendingCatalog is not { } pending) return;
        IsBusy = true;
        try
        {
            var receipt = await _client.GetCatalogRemovalReceiptAsync(pending.Id, pending.Plan);
            await AcceptCatalogReceiptAsync(pending, receipt);
        }
        catch (Exception error) when (RemovalError(error))
        {
            if (CanTransfer) ErrorText = Message(DeploymentText.Prefix + ".catalog.unverified");
        }
        finally { IsBusy = false; }
    }

    private async Task AcceptCatalogReceiptAsync(PendingRemoval pending, CatalogRemovalReceipt receipt)
    {
        if (!CanTransfer || _pendingCatalog != pending) return;
        if (receipt.ApplicationId != pending.Id || receipt.PlanId != pending.Plan || receipt.CommittedAt == default)
            throw new InvalidDataException();
        _pendingCatalog = null;
        HasPendingCatalogRemoval = false;
        if (SelectedApplication?.Id == pending.Id) ClearRemovedSelection();
        await LoadAsync();
        if (CanTransfer) StatusText = Message(DeploymentText.Prefix + ".catalog.removed", pending.Name);
    }
}

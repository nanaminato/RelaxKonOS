using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.BackupRecovery;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.ApplicationDeployments;

public sealed record DefinitionBackupRow(Guid Id, DateTimeOffset VerifiedAt, long Length)
{
    public override string ToString() => $"{VerifiedAt.ToLocalTime():g}   ·   {Id:D}";
}

public sealed partial class ApplicationDeploymentsViewModel
{
    [ObservableProperty] private IReadOnlyList<DefinitionBackupRow> _definitionBackups = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanRemoveBackup))] private DefinitionBackupRow? _selectedBackup;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanRemoveBackup))] private bool _hasPendingBackupRemoval;
    public bool CanRemoveBackup => SelectedBackup != null && !HasPendingBackupRemoval;
    private readonly Dictionary<Guid, (Guid Backup, string Plan)> _pendingRemovals = [];

    private void ClearBackupSelection()
    {
        SelectedBackup = null;
        DefinitionBackups = [];
        HasPendingBackupRemoval = SelectedApplication is { } selected && _pendingRemovals.ContainsKey(selected.Id);
    }

    [RelayCommand]
    private async Task RefreshDefinitionBackupsAsync()
    {
        if (!CanAct || !CanTransfer || SelectedApplication is not { } row) return;
        IsBusy = true;
        ErrorText = DeploymentMessage.Literal(string.Empty);
        try
        {
            var backups = await _client.ListDefinitionBackupsAsync(row.Id);
            if (!CanTransfer || row != SelectedApplication) return;
            if (backups.Any(b => b.ApplicationId != row.Id || b.BackupId == Guid.Empty) ||
                backups.DistinctBy(b => b.BackupId).Count() != backups.Count) throw new InvalidDataException();
            ClearBackupSelection();
            DefinitionBackups = [.. backups.Where(b => b.State == BackupRecoveryOperationState.Verified &&
                b.VerifiedAt != null && b.Objects is [{ Kind: BackupObjectKind.ApplicationDefinition }])
                .Select(b => new DefinitionBackupRow(b.BackupId, b.VerifiedAt!.Value, b.Objects.Single().Length))];
            StatusText = DefinitionBackups.Count == 0 ? Message(DeploymentText.Prefix + ".backup_empty") :
                DeploymentMessage.Literal(string.Empty);
        }
        catch (Exception) { if (CanTransfer && row == SelectedApplication) BackupFailed(); }
        finally { IsBusy = false; }
    }

    private static void ValidateReview(DefinitionBackupRemovalReview review, Guid appId, DefinitionBackupRow selected)
    {
        if (review.ApplicationId != appId || review.BackupId != selected.Id || review.VerifiedAt != selected.VerifiedAt ||
            review.ExpiresAt <= DateTimeOffset.UtcNow || review.Length != selected.Length ||
            !RelaxKonOS.Protocol.Browser.BrowserApiRoutes.IsRemovalPlanId(review.PlanId) ||
            review.Proof is not { Length: > 0 and <= 4096 }) throw new InvalidDataException();
    }

    public Func<DefinitionBackupUninstallAuthorization, Func<bool>, Task>? ShowBackupGrantAsync { get; set; }

    [RelayCommand]
    private async Task AuthorizeBackupUninstallAsync()
    {
        if (!CanAct || !CanTransfer || !CanRemoveBackup || ConfirmAsync == null || ShowBackupGrantAsync == null ||
            SelectedApplication is not { } app || SelectedBackup is not { } selected ||
            !DefinitionBackups.Contains(selected) || _pendingRemovals.ContainsKey(app.Id)) return;
        bool Current() => CanTransfer && app == SelectedApplication && ReferenceEquals(selected, SelectedBackup);
        IsBusy = true;
        ErrorText = StatusText = DeploymentMessage.Literal(string.Empty);
        DefinitionBackupUninstallAuthorization? issued = null;
        var uncertain = false;
        try
        {
            var review = await _client.ReviewDefinitionBackupUninstallAsync(selected.Id);
            if (!Current()) return;
            ValidateReview(review, app.Id, selected);
            if (!await ConfirmAsync(Message(DeploymentText.Prefix + ".backup_uninstall_confirm", selected.Id.ToString("D"),
                    selected.VerifiedAt.ToLocalTime().ToString("g"), selected.Length)) || !Current()) return;
            ValidateReview(review, app.Id, selected);
            uncertain = true;
            var grant = await _client.AuthorizeDefinitionBackupUninstallAsync(selected.Id, new(review, selected.Id));
            if (!BackupRecoveryApiRoutes.IsUninstallAuthorizationId(grant.AuthorizationId) ||
                !grant.AuthorizationId.StartsWith($"bdf-{selected.Id:N}-", StringComparison.Ordinal))
                throw new InvalidDataException();
            issued = grant;
            if (grant.BackupId != selected.Id || grant.PlanId != review.PlanId ||
                grant.ExpiresAt > review.ExpiresAt || grant.ExpiresAt <= DateTimeOffset.UtcNow)
                throw new InvalidDataException();
            uncertain = false;
            if (!Current()) return;
            await ShowBackupGrantAsync(grant, Current);
            if (Current()) StatusText = Message(DeploymentText.Prefix + ".uninstall_closed");
        }
        catch (Exception) { if (Current()) ErrorText = Message(DeploymentText.Prefix + ".backup_uninstall_failed"); }
        finally
        {
            if (issued != null)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                try
                {
                    await _client.RevokeDefinitionBackupUninstallAsync(issued.AuthorizationId, deadline.Token);
                    uncertain = false;
                }
                catch (Exception) { uncertain = true; }
            }
            if (uncertain && CanTransfer && SelectedApplication == app)
            {
                StatusText = DeploymentMessage.Literal(string.Empty);
                ErrorText = Message(DeploymentText.Prefix + ".uninstall_uncertain");
            }
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RemoveDefinitionBackupAsync()
    {
        if (!CanAct || !CanTransfer || ConfirmAsync == null || SelectedApplication is not { } app ||
            SelectedBackup is not { } selected || !DefinitionBackups.Contains(selected) || _pendingRemovals.ContainsKey(app.Id)) return;
        bool Current() => CanTransfer && app == SelectedApplication && ReferenceEquals(selected, SelectedBackup);
        IsBusy = true;
        ErrorText = DeploymentMessage.Literal(string.Empty);
        StatusText = DeploymentMessage.Literal(string.Empty);
        try
        {
            var review = await _client.ReviewDefinitionBackupRemovalAsync(selected.Id);
            if (!Current()) return;
            ValidateReview(review, app.Id, selected);
            if (!await ConfirmAsync(Message(DeploymentText.Prefix + ".backup_confirm", selected.Id.ToString("D"),
                    selected.VerifiedAt.ToLocalTime().ToString("g"), selected.Length)) || !Current()) return;
            _pendingRemovals[app.Id] = (selected.Id, review.PlanId);
            HasPendingBackupRemoval = true;
            DefinitionBackupRemovalReceipt receipt;
            try { receipt = await _client.ApplyDefinitionBackupRemovalAsync(selected.Id, new(review, selected.Id)); }
            catch (ApplicationDeploymentClientException error) when (error.StatusCode == 409 &&
                error.ProblemCode == BackupRecoveryProblemCodes.RemovalConflict)
            {
                _pendingRemovals.Remove(app.Id);
                if (SelectedApplication?.Id == app.Id) HasPendingBackupRemoval = false;
                throw;
            }
            catch (Exception) when (Current())
            {
                receipt = await _client.GetDefinitionBackupRemovalReceiptAsync(selected.Id, review.PlanId);
            }
            if (CanTransfer && app == SelectedApplication) AcceptReceipt(receipt);
        }
        catch (Exception) { if (CanTransfer && app == SelectedApplication) BackupFailed(); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task CheckBackupReceiptAsync()
    {
        if (!CanAct || !CanTransfer || SelectedApplication is not { } app ||
            !_pendingRemovals.TryGetValue(app.Id, out var pending)) return;
        IsBusy = true;
        try
        {
            var result = await _client.GetDefinitionBackupRemovalReceiptAsync(pending.Backup, pending.Plan);
            if (CanTransfer && SelectedApplication == app) AcceptReceipt(result);
        }
        catch (Exception) { if (CanTransfer && SelectedApplication == app) BackupFailed(); }
        finally { IsBusy = false; }
    }

    private void AcceptReceipt(DefinitionBackupRemovalReceipt receipt)
    {
        if (SelectedApplication?.Id != receipt.ApplicationId ||
            !_pendingRemovals.TryGetValue(receipt.ApplicationId, out var pending) ||
            pending != (receipt.BackupId, receipt.PlanId)) throw new InvalidDataException();
        if (SelectedBackup?.Id == receipt.BackupId) SelectedBackup = null;
        DefinitionBackups = [.. DefinitionBackups.Where(b => b.Id != receipt.BackupId)];
        if (!receipt.CleanupPending) _pendingRemovals.Remove(receipt.ApplicationId);
        HasPendingBackupRemoval = receipt.CleanupPending;
        ErrorText = DeploymentMessage.Literal(string.Empty);
        StatusText = Message(DeploymentText.Prefix + (receipt.CleanupPending ? ".backup_pending" : ".backup_removed"));
    }

    private void BackupFailed() => ErrorText = Message(DeploymentText.Prefix +
        (HasPendingBackupRemoval ? ".backup_unknown" : ".backup_failed"));
}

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
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAuthorizeBackups))] private IReadOnlyList<DefinitionBackupRow> _definitionBackups = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanRemoveBackup), nameof(CanAuthorizeBackups))] private DefinitionBackupRow? _selectedBackup;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanRemoveBackup), nameof(CanAuthorizeBackups))] private bool _hasPendingBackupRemoval;
    public bool CanAuthorizeBackups => !HasPendingBackupRemoval && (DefinitionBackups.Count > 1 || SelectedBackup != null);
    private long _backupSelectionVersion;
    partial void OnSelectedBackupChanged(DefinitionBackupRow? value) => _backupSelectionVersion++;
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

    public Func<DefinitionBackupRow[], Func<bool>, Task<DefinitionBackupRow[]?>>? PickBackupsAsync { get; set; }
    public Func<IReadOnlyList<DefinitionBackupUninstallAuthorization>, Func<bool>, Task>? ShowBackupGrantAsync { get; set; }

    [RelayCommand]
    private async Task AuthorizeBackupUninstallAsync()
    {
        if (!CanAct || !CanTransfer || !CanAuthorizeBackups || ConfirmAsync is not { } confirm ||
            ShowBackupGrantAsync is not { } show || SelectedApplication is not { } app ||
            _pendingRemovals.ContainsKey(app.Id)) return;
        var rows = DefinitionBackups;
        var version = _backupSelectionVersion;
        bool Current() => CanTransfer && ReferenceEquals(app, SelectedApplication) &&
            ReferenceEquals(rows, DefinitionBackups) && version == _backupSelectionVersion && !HasPendingBackupRemoval;
        IsBusy = true;
        ErrorText = StatusText = DeploymentMessage.Literal(string.Empty);
        var issued = new List<DefinitionBackupUninstallAuthorization>();
        var uncertain = false;
        try
        {
            DefinitionBackupRow[]? selection;
            if (rows.Count > 1)
            {
                if (PickBackupsAsync == null) return;
                selection = await PickBackupsAsync(rows.ToArray(), Current);
            }
            else selection = SelectedBackup is { } single ? [single] : null;
            if (!Current() || selection is not { Length: > 0 and <= 16 } ||
                selection.DistinctBy(item => item.Id).Count() != selection.Length ||
                selection.Any(item => !rows.Contains(item))) return;

            // Confirm the complete ordered selection before issuing a single authorization.
            var reviews = new List<DefinitionBackupRemovalReview>();
            var expiry = DateTimeOffset.MaxValue;
            foreach (var selected in selection)
            {
                if (!Current() || expiry <= DateTimeOffset.UtcNow) return;
                var review = await _client.ReviewDefinitionBackupUninstallAsync(selected.Id);
                if (!Current()) return;
                ValidateReview(review, app.Id, selected);
                if (reviews.Any(r => r.PlanId == review.PlanId)) throw new InvalidDataException();
                if (review.ExpiresAt < expiry) expiry = review.ExpiresAt;
                if (expiry <= DateTimeOffset.UtcNow) throw new InvalidDataException();
                if (!await confirm(Message(DeploymentText.Prefix + ".backup_uninstall_confirm", selected.Id.ToString("D"),
                        selected.VerifiedAt.ToLocalTime().ToString("g"), selected.Length))) return;
                reviews.Add(review);
            }
            foreach (var review in reviews)
            {
                if (!Current()) return;
                if (expiry <= DateTimeOffset.UtcNow) throw new InvalidDataException();
                var id = review.BackupId;
                uncertain = true;
                var grant = await _client.AuthorizeDefinitionBackupUninstallAsync(id, new(review, id));
                if (!BackupRecoveryApiRoutes.IsUninstallAuthorizationId(grant.AuthorizationId) ||
                    !grant.AuthorizationId.StartsWith($"bdf-{id:N}-", StringComparison.Ordinal))
                    throw new InvalidDataException();
                issued.Add(grant);
                uncertain = false;
                if (grant.ExpiresAt < expiry) expiry = grant.ExpiresAt;
                if (grant.BackupId != id || grant.PlanId != review.PlanId ||
                    grant.ExpiresAt > review.ExpiresAt || expiry <= DateTimeOffset.UtcNow)
                    throw new InvalidDataException();
            }
            if (!Current()) return;
            await show(issued.ToArray(), () => Current() && expiry > DateTimeOffset.UtcNow);
            if (Current()) StatusText = Message(DeploymentText.Prefix + ".uninstall_closed");
        }
        catch (Exception) { if (Current()) ErrorText = Message(DeploymentText.Prefix + ".backup_uninstall_failed"); }
        finally
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            async Task<bool> RevokeAsync(DefinitionBackupUninstallAuthorization grant)
            {
                try
                {
                    await _client.RevokeDefinitionBackupUninstallAsync(grant.AuthorizationId, deadline.Token);
                    return true;
                }
                catch (Exception) { return false; }
            }
            // Always attempt every known revocation, including after an ambiguous later issuance.
            var revoked = await Task.WhenAll(issued.Select(RevokeAsync));
            if ((uncertain || revoked.Contains(false)) && CanTransfer && SelectedApplication == app)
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

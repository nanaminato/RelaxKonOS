using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;

namespace RelaxKonOS.App.FileServices;

public sealed partial class FileServicesViewModel
{
    public Func<string, Task<bool>>? ConfirmPatchAsync { get; set; }
    private sealed record PendingPatch(Guid Id, DetachedPatch? Draft, bool? Managed = null, bool Removing = false);
    private PendingPatch? _pendingPatch;
    private Guid? _lastPatchId;
    private string? _patchResult;
    private IReadOnlyList<Guid> _recoveredIds = [];
    private Guid? _selectedOperation;
    public IReadOnlyList<Guid> RecoveredIds => _recoveredIds;
    public bool HasRecoveredIds => _recoveredIds.Count > 0;
    public Guid? SelectedOperation
    {
        get => _selectedOperation;
        set
        {
            if (SetProperty(ref _selectedOperation, value))
                InspectRecoveredCommand.NotifyCanExecuteChanged();
        }
    }

    private void SetRecovered(IReadOnlyList<Guid> ids)
    {
        _recoveredIds = ids;
        OnPropertyChanged(nameof(RecoveredIds));
        OnPropertyChanged(nameof(HasRecoveredIds));
        SelectedOperation = ids.Count == 0 ? null : ids[0];
    }

    private bool CanDiscover() => CanRead() && permissions.IsGranted(AppPermissions.ServerFileServicesManage)
        && _pendingPatch?.Managed == null;

    private bool CanNextPage() => CanDiscover() && _recoveredIds.Count == 32;
    private bool CanInspectRecovered() => CanDiscover() && SelectedOperation is { } id && _recoveredIds.Contains(id);

    [RelayCommand(CanExecute = nameof(CanDiscover))]
    private Task DiscoverAsync() => DiscoverPageAsync(null);

    [RelayCommand(CanExecute = nameof(CanNextPage))]
    private Task NextPageAsync() => CanNextPage() ? DiscoverPageAsync(_recoveredIds[^1]) : Task.CompletedTask;

    private async Task DiscoverPageAsync(Guid? after)
    {
        if (!CanDiscover()) return;
        IsBusy = true;
        NotifyActions();
        try
        {
            var ids = await client.ListPendingShareOperationsAsync(after);
            EnsureWindowSession();
            if (!permissions.IsGranted(AppPermissions.ServerFileServicesManage) ||
                !permissions.IsGranted(AppPermissions.ServerFileServicesRead))
            {
                SetRecovered([]);
                return;
            }
            if (ids.Count > 32 || ids.Any(id => id == Guid.Empty || after.HasValue && id.CompareTo(after.Value) <= 0)
                || !ids.SequenceEqual(ids.Distinct().Order())) throw new InvalidDataException();
            if (ids.Count != 0 || after == null) SetRecovered(ids.ToArray());
            Status = Ref(ids.Count > 0 ? "patch_choose" : after == null ? "patch_none" : "patch_end");
        }
        catch (Exception) { if (isWindowSessionCurrent()) Status = Ref("patch_lookup_failed"); }
        finally
        {
            if (!isWindowSessionCurrent()) InvalidateWindowSession();
            IsBusy = false;
            NotifyActions();
        }
    }

    [RelayCommand(CanExecute = nameof(CanInspectRecovered))]
    private Task InspectRecoveredAsync()
    {
        if (!CanInspectRecovered() || SelectedOperation is not { } id) return Task.CompletedTask;
        _pendingPatch = new(id, null);
        _lastPatchId = id;
        _patchResult = null;
        return QueryPatchAsync();
    }

    public bool HasPendingPatch => _pendingPatch != null;
    public bool HasPatchReceipt => _lastPatchId != null;
    public string PatchReceipt => _lastPatchId is { } id
        ? T(_patchResult ?? "operation_unknown") + " · " + id.ToString("D") : "";

    private void NotifySubmission()
    {
        OnPropertyChanged(nameof(HasPendingPatch));
        OnPropertyChanged(nameof(HasPatchReceipt));
        OnPropertyChanged(nameof(PatchReceipt));
        SubmitPatchCommand.NotifyCanExecuteChanged();
        QueryPatchCommand.NotifyCanExecuteChanged();
        DiscoverCommand.NotifyCanExecuteChanged();
        NextPageCommand.NotifyCanExecuteChanged();
        InspectRecoveredCommand.NotifyCanExecuteChanged();
    }

    private bool CanSubmitPatch() => ConfirmPatchAsync != null && CanManage && _shareObservation != null &&
        _reviewedIntent is { } intent && PermissionTarget() is { } target &&
        (intent.Kind == ShareChangeKind.RemoveDefinition ? RemovalIntent() : PatchIntent()) == intent &&
        _patchPreview is { Blockers.Count: 0, Apply.Availability: ActionAvailability.RequiresConfirmation,
            Apply.ReasonCode: "host_elevation", ReloadRequired: not null } review &&
        review.ExpiresAtUtc > DateTimeOffset.UtcNow &&
        (_shareObservation.Summary.Outcome == ObservationOutcome.Complete ||
            ShareReviewCoverage.CoversSambaDiskProperties(_shareObservation.Summary) &&
            target.Resource.ProviderId == "samba.disk") &&
        (intent.Patch is { ReadOnly: null } || intent.Patch?.Description == null && review.ReloadRequired == true &&
            target.Resource is { ProviderId: "samba.disk", Value.DiskFlags: { Available: true, GuestAllowed: false } });

    private static DetachedPatch Detach(FileShareItem item, SharePropertyPatch patch)
    {
        var share = item.Resource.Value;
        return new(item.Resource.ProviderId, share.Id, share.Name, share.Path, share.Description,
            share.DiskFlags?.ReadOnly, patch);
    }

    [RelayCommand(CanExecute = nameof(CanSubmitPatch))]
    private async Task SubmitPatchAsync()
    {
        if (!CanSubmitPatch() || _patchPreview is not { } review || ConfirmPatchAsync is not { } confirm ||
            _reviewedIntent is not { } intent || PermissionTarget() is not { } target) return;
        var draft = intent.Patch is { } patch ? Detach(target, patch) : null;
        var share = target.Resource.Value;
        var version = _patchVersion;
        bool Current() => isWindowSessionCurrent() && FactsAvailable && version == _patchVersion &&
            ReferenceEquals(PermissionTarget(), target) && ReferenceEquals(_patchPreview, review) &&
            review.ExpiresAtUtc > DateTimeOffset.UtcNow && permissions.IsGranted(AppPermissions.ServerFileServicesManage)
            && permissions.IsGranted(AppPermissions.ServerFileServicesRead);
        IsAwaitingInput = true;
        NotifyActions();
        try
        {
            if (!await confirm(share.Name + " · " + share.Path + Environment.NewLine + PatchSummary))
            { Status = Ref("share_cancelled"); return; }
            if (!Current()) { Status = Ref("share_target_changed"); return; }
            if (!await EnsureElevatedAsync()) { Status = Ref("status.manage_required"); return; }
            if (!Current()) { Status = Ref("share_target_changed"); return; }
            var request = new ApplyShareChange(Guid.NewGuid(), review.ReviewId, intent);
            _pendingPatch = new(request.OperationId, draft, target.Resource.Value.Managed, intent.Kind == ShareChangeKind.RemoveDefinition);
            _lastPatchId = request.OperationId;
            _patchResult = null;
            IsBusy = true;
            IsAwaitingInput = false;
            FactsAvailable = false;
            InvalidatePatch();
            NotifyActions();
            try
            {
                var result = await client.ApplyShareChangeAsync(request);
                EnsureWindowSession();
                AcceptReceipt(result);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable &&
                ex.Message == FileServiceProblemCodes.AuditUnavailable)
            {
                EnsureWindowSession();
                _pendingPatch = null;
                _patchResult = "problem." + FileServiceProblemCodes.AuditUnavailable;
            }
            catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Conflict
                or System.Net.HttpStatusCode.NotFound)
            {
                EnsureWindowSession();
                HoldForReview(draft);
            }
            catch (Exception) { EnsureWindowSession(); }
            await RefreshAfterPatchAsync();
        }
        catch (Exception) { if (isWindowSessionCurrent()) Status = Ref("operation_failed"); }
        finally
        {
            if (!isWindowSessionCurrent()) InvalidateWindowSession();
            IsAwaitingInput = false;
            IsBusy = false;
            NotifyActions();
        }
    }

    private void HoldForReview(DetachedPatch? draft)
    {
        _pendingPatch = null;
        _patchResult = "preview_conflict";
        _detached = draft;
        _patchRefreshRequired = true;
    }

    private void AcceptReceipt(ShareChangeResult result)
    {
        if (_pendingPatch is not { } pending || result.OperationId != pending.Id || !result.Reobserve) return;
        if (result.Stage == ShareOperationStage.ReconciliationRequired)
        {
            _patchResult = result.NativeCommitted == true ? "patch_native" : "patch_reconcile";
            return;
        }
        if (result.AuditState != ShareRecordState.Recorded ||
            result.LedgerState is not (ShareRecordState.NotRequired or ShareRecordState.Recorded)) return;
        if (result.NativeCommitted == true && pending.Managed is { } managed &&
            managed != (result.LedgerState == ShareRecordState.Recorded)) return;
        if (pending.Removing && result.Stage == ShareOperationStage.ConfigurationOnly) return;
        switch (result.Stage, result.NativeCommitted, result.VerificationState)
        {
            case (ShareOperationStage.Compensated, true, ShareVerificationState.Verified):
                _patchResult = "patch_compensated";
                break;
            case (ShareOperationStage.Verified, true, ShareVerificationState.Verified):
                _patchResult = "patch_verified";
                break;
            case (ShareOperationStage.ConfigurationOnly, true, ShareVerificationState.ConfigurationOnly):
                _patchResult = "patch_configuration";
                break;
            case (ShareOperationStage.Conflict or ShareOperationStage.Rejected, false, _):
                if (pending.Draft != null) HoldForReview(pending.Draft);
                else { _pendingPatch = null; _patchResult = "operation_failed"; }
                return;
            default: return;
        }
        _pendingPatch = null;
    }

    private async Task RefreshAfterPatchAsync()
    {
        try { await LoadAsync(); }
        catch (Exception) { if (isWindowSessionCurrent()) Status = Ref("patch_refresh_failed"); }
    }

    private bool CanQueryPatch() => HasPendingPatch && CanRead() &&
        permissions.IsGranted(AppPermissions.ServerFileServicesManage);

    [RelayCommand(CanExecute = nameof(CanQueryPatch))]
    private async Task QueryPatchAsync()
    {
        if (!CanQueryPatch() || _pendingPatch is not { } pending) return;
        IsBusy = true;
        FactsAvailable = false;
        NotifyActions();
        try
        {
            try
            {
                var result = await client.GetShareOperationAsync(pending.Id);
                if (!isWindowSessionCurrent()) return;
                AcceptReceipt(result);
            }
            catch (Exception) { if (!isWindowSessionCurrent()) return; }
            await RefreshAfterPatchAsync();
        }
        finally
        {
            if (!isWindowSessionCurrent()) InvalidateWindowSession();
            IsBusy = false;
            NotifyActions();
        }
    }
}

using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;

namespace RelaxKonOS.App.FileServices;

public sealed partial class FileServicesViewModel
{
    public Func<string, Task<bool>>? ConfirmPatchAsync { get; set; }
    private sealed record PendingPatch(Guid Id, DetachedPatch Draft);
    private PendingPatch? _pendingPatch;
    private Guid? _lastPatchId;
    private string? _patchResult;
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
    }

    private bool CanSubmitPatch() => ConfirmPatchAsync != null && CanManage && _shareObservation?.Summary.Outcome == ObservationOutcome.Complete && PatchIntent() != null &&
        _patchPreview is { Blockers.Count: 0, Apply.Availability: ActionAvailability.RequiresConfirmation,
            Apply.ReasonCode: "host_elevation", ReloadRequired: not null } review &&
        review.ExpiresAtUtc > DateTimeOffset.UtcNow;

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
            PatchIntent() is not { Patch: { } patch } intent || PermissionTarget() is not { } target) return;
        var draft = Detach(target, patch);
        var version = _patchVersion;
        bool Current() => isWindowSessionCurrent() && FactsAvailable && version == _patchVersion &&
            ReferenceEquals(PermissionTarget(), target) && ReferenceEquals(_patchPreview, review) &&
            review.ExpiresAtUtc > DateTimeOffset.UtcNow && permissions.IsGranted(AppPermissions.ServerFileServicesManage)
            && permissions.IsGranted(AppPermissions.ServerFileServicesRead);
        IsAwaitingInput = true;
        NotifyActions();
        try
        {
            if (!await confirm(draft.Name + " · " + draft.Path + Environment.NewLine + PatchSummary))
            { Status = Ref("share_cancelled"); return; }
            if (!Current()) { Status = Ref("share_target_changed"); return; }
            if (!await EnsureElevatedAsync()) { Status = Ref("status.manage_required"); return; }
            if (!Current()) { Status = Ref("share_target_changed"); return; }
            var request = new ApplyShareChange(Guid.NewGuid(), review.ReviewId, intent);
            _pendingPatch = new(request.OperationId, draft);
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

    private void HoldForReview(DetachedPatch draft)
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
        if (result.AuditState != ShareRecordState.Recorded || result.LedgerState != ShareRecordState.NotRequired) return;
        switch (result.Stage, result.NativeCommitted, result.VerificationState)
        {
            case (ShareOperationStage.Verified, true, ShareVerificationState.Verified):
                _patchResult = "patch_verified";
                break;
            case (ShareOperationStage.ConfigurationOnly, true, ShareVerificationState.ConfigurationOnly):
                _patchResult = "patch_configuration";
                break;
            case (ShareOperationStage.Conflict or ShareOperationStage.Rejected, false, _):
                HoldForReview(pending.Draft);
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

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;

namespace RelaxKonOS.App.FileServices;

public sealed partial class FileServicesViewModel
{
    // No old review, grant or reference is carried over to the refreshed selection.
    private sealed record DetachedPatch(string Provider, string Id, string Name, string Path,
        string? Description, bool? ReadOnly, SharePropertyPatch Changes);
    private DetachedPatch? _detached;
    private bool _patchRefreshRequired;
    public bool HasPatchConflict => _detached != null && CanManage;

    private FileShareItem? ConflictTarget()
    {
        if (_patchRefreshRequired || !HasPatchConflict || _detached is not { } draft || !PatchEligible ||
            PermissionTarget() is not { } item || item.Resource.ProviderId != draft.Provider) return null;
        var share = item.Resource.Value;
        return share.Id == draft.Id && share.Name == draft.Name && share.Path == draft.Path &&
            (draft.Changes.ReadOnly == null || ShowPatchReadOnly) ? item : null;
    }

    public string PatchComparison
    {
        get
        {
            if (!HasPatchConflict || _detached is not { } draft) return "";
            var live = ConflictTarget()?.Resource.Value;
            var lines = new List<string> { T("preview_conflict"), draft.Name + " · " + draft.Path };
            if (live == null) lines.Add(T("preview_detached"));
            lines.Add(T("preview_order"));
            string TextValue(string? text) => string.IsNullOrEmpty(text) ? "—" : text;
            string Flag(bool? value) => value == null ? "?" : T(value.Value ? "preview_yes" : "preview_no");
            lines.Add(T("share_description") + " · " + TextValue(draft.Description) + " → " +
                (live == null ? "?" : TextValue(live.Description)) + " → " +
                (draft.Changes.Description == null ? T("preview_keep") : TextValue(draft.Changes.Description)));
            if (draft.Provider == "samba.disk")
                lines.Add(T("share_read_only") + " · " + Flag(draft.ReadOnly) + " → " + Flag(live?.DiskFlags?.ReadOnly)
                    + " → " + (draft.Changes.ReadOnly == null ? T("preview_keep") : Flag(draft.Changes.ReadOnly)));
            return string.Join(Environment.NewLine, lines);
        }
    }

    private void NotifyConflict()
    {
        OnPropertyChanged(nameof(HasPatchConflict));
        OnPropertyChanged(nameof(PatchComparison));
        OnPropertyChanged(nameof(ShowPatch));
        RestorePatchCommand.NotifyCanExecuteChanged();
    }

    private bool CanRestorePatch() => ConflictTarget() != null;

    [RelayCommand(CanExecute = nameof(CanRestorePatch))]
    private void RestorePatch()
    {
        if (ConflictTarget() == null || _detached is not { } draft) return;
        DiscardPatch();
        if (draft.Changes.Description is { } description) PatchDescription = description;
        if (draft.Changes.ReadOnly is { } readOnly) PatchReadOnly = readOnly;
    }

    [RelayCommand]
    private void DiscardPatch()
    {
        _detached = null;
        ResetPatch();
    }

    private long _patchVersion;
    private ShareChangePreview? _patchPreview;
    private string? _patchFailure;

    [ObservableProperty] private string _patchDescription = "";
    [ObservableProperty] private bool _patchReadOnly;

    public bool ShowPatch => _detached == null && PatchEligible;

    private bool PatchEligible => CanManage && Capabilities?.ConfigurationValidationSupported == true && PermissionTarget() is
    {
        Ownership: ShareOwnershipEvidence.NoRecord,
        Resource: { ProviderId: "windows.netshare" or "samba.disk", Revision.Length: > 0,
            Value: { Managed: false, Drifted: false } }
    } or
    {
        Ownership: ShareOwnershipEvidence.Recorded,
        Resource: { ProviderId: "windows.netshare", Revision.Length: > 0,
            Value: { Managed: true, Drifted: false } }
    };

    public bool ShowPatchReadOnly => PermissionTarget()?.Resource is
        { ProviderId: "samba.disk", Value.DiskFlags.ReadOnly: not null };

    private bool MixedPatch => ShowPatchReadOnly && SelectedShare is { } share &&
        PatchDescription != (share.Description ?? "") && PatchReadOnly != share.DiskFlags?.ReadOnly;

    partial void OnPatchDescriptionChanged(string value) => InvalidatePatch();
    partial void OnPatchReadOnlyChanged(bool value) => InvalidatePatch();

    private void ResetPatch()
    {
        PatchDescription = SelectedShare?.Description ?? "";
        PatchReadOnly = SelectedShare?.DiskFlags?.ReadOnly ?? false;
        InvalidatePatch();
        NotifyConflict();
        OnPropertyChanged(nameof(ShowPatchReadOnly));
    }

    private void InvalidatePatch()
    {
        _patchVersion++;
        _patchPreview = null;
        _patchFailure = null;
        OnPropertyChanged(nameof(PatchSummary));
        PreviewPatchCommand.NotifyCanExecuteChanged();
        SubmitPatchCommand.NotifyCanExecuteChanged();
    }

    private ShareChangeIntent? PatchIntent()
    {
        if (!ShowPatch || MixedPatch || PermissionTarget() is not { } item) return null;
        var resource = item.Resource;
        var share = resource.Value;
        var description = PatchDescription == (share.Description ?? "") ? null : PatchDescription;
        bool? readOnly = ShowPatchReadOnly && share.DiskFlags?.ReadOnly != PatchReadOnly ? PatchReadOnly : null;
        var intent = new ShareChangeIntent(ShareChangeKind.Patch, resource.ResourceKey, resource.Revision,
            new(description, readOnly));
        return intent.ValidShape() ? intent : null;
    }

    private bool CanPreviewPatch() => PatchIntent() != null;

    [RelayCommand(CanExecute = nameof(CanPreviewPatch))]
    private async Task PreviewPatchAsync()
    {
        if (PatchIntent() is not { Patch: { } patch } intent || PermissionTarget() is not { } target) return;
        InvalidatePatch();
        var version = _patchVersion;
        bool Current() => version == _patchVersion && ReferenceEquals(PermissionTarget(), target) && PatchIntent() == intent;
        try
        {
            var preview = await client.PreviewShareChangeAsync(intent);
            if (!Current()) return;
            var expected = new List<SharePropertyDifference>();
            var share = target.Resource.Value;
            if (patch.Description != null) expected.Add(new("description", share.Description, patch.Description));
            if (patch.ReadOnly is { } readOnly) expected.Add(new("readOnly", share.DiskFlags!.ReadOnly == true ? "true" : "false",
                readOnly ? "true" : "false"));
            if (!preview.DirectoryPreserved || preview.AccessMayChange != (patch.ReadOnly != null) ||
                !expected.SequenceEqual(preview.Differences) || preview.ExpiresAtUtc <= DateTimeOffset.UtcNow ||
                string.IsNullOrWhiteSpace(preview.ReviewId) || preview.Apply.Action != "apply" ||
                preview.Apply.Availability != (preview.Blockers.Count == 0
                    ? ActionAvailability.RequiresConfirmation : ActionAvailability.Denied))
                _patchFailure = "preview_failed";
            else _patchPreview = preview;
        }
        catch (Exception ex)
        {
            if (!Current()) return;
            if (ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Conflict or System.Net.HttpStatusCode.NotFound })
            {
                _patchRefreshRequired = true;
                _detached = Detach(target, patch);
                ResetPatch();
                await RefreshAsync();
            }
            else _patchFailure = "preview_failed";
        }
        finally
        {
            if (!isWindowSessionCurrent()) InvalidateWindowSession();
            else
            {
                OnPropertyChanged(nameof(PatchSummary));
                SubmitPatchCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string PatchSummary
    {
        get
        {
            if (ShowPatch && MixedPatch) return T("patch_separate");
            if (_patchFailure != null) return T(_patchFailure);
            if (_patchPreview is not { } preview) return "";
            var lines = preview.Differences.Select(d => T(d.Field == "description" ? "share_description" : "share_read_only")
                + " · " + Display(d, d.Before) + " → " + Display(d, d.After)).ToList();
            lines.Add(T("preview_directory"));
            if (preview.AccessMayChange) lines.Add(T("preview_access"));
            if (preview.ReloadRequired != false) lines.Add(T(preview.ReloadRequired == true ? "preview_reload" : "preview_unknown"));
            if (preview.Blockers.Count != 0)
            {
                lines.Add(T("preview_blocked"));
                foreach (var reason in preview.Blockers)
                    if (reason is "directory_unverified" or "coverage_incomplete" or "patch_not_isolated" or
                        "remark_not_reversible" or "candidate_validation_required" or "remark_preservation_unverified")
                        lines.Add(T("preview_" + reason));
            }
            return string.Join(Environment.NewLine, lines);
        }
    }

    private string Display(SharePropertyDifference change, string? value) =>
        change.Field == "readOnly" ? T(value == "true" ? "preview_yes" : "preview_no") :
        string.IsNullOrEmpty(value) ? "—" : value;
}

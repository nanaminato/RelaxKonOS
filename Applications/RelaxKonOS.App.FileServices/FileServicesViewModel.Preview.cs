using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;

namespace RelaxKonOS.App.FileServices;

public sealed partial class FileServicesViewModel
{
    private long _patchVersion;
    private ShareChangePreview? _patchPreview;
    private string? _patchFailure;

    [ObservableProperty] private string _patchDescription = "";
    [ObservableProperty] private bool _patchReadOnly;

    public bool ShowPatch => CanManage && PermissionTarget() is
    {
        Ownership: ShareOwnershipEvidence.NoRecord,
        Resource: { ProviderId: "windows.netshare" or "samba.disk", Revision.Length: > 0,
            Value: { Managed: false, Drifted: false } }
    };

    public bool ShowPatchReadOnly => PermissionTarget()?.Resource is
        { ProviderId: "samba.disk", Value.DiskFlags.ReadOnly: not null };

    partial void OnPatchDescriptionChanged(string value) => InvalidatePatch();
    partial void OnPatchReadOnlyChanged(bool value) => InvalidatePatch();

    private void ResetPatch()
    {
        PatchDescription = SelectedShare?.Description ?? "";
        PatchReadOnly = SelectedShare?.DiskFlags?.ReadOnly ?? false;
        InvalidatePatch();
        OnPropertyChanged(nameof(ShowPatch));
        OnPropertyChanged(nameof(ShowPatchReadOnly));
    }

    private void InvalidatePatch()
    {
        _patchVersion++;
        _patchPreview = null;
        _patchFailure = null;
        OnPropertyChanged(nameof(PatchSummary));
        PreviewPatchCommand.NotifyCanExecuteChanged();
    }

    private ShareChangeIntent? PatchIntent()
    {
        if (!ShowPatch || PermissionTarget() is not { } item) return null;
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
            if (Current()) _patchFailure = ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Conflict
                or System.Net.HttpStatusCode.NotFound } ? "preview_conflict" : "preview_failed";
        }
        finally
        {
            if (!isWindowSessionCurrent()) InvalidateWindowSession();
            else OnPropertyChanged(nameof(PatchSummary));
        }
    }

    public string PatchSummary
    {
        get
        {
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

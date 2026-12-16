using System.Net;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;

namespace RelaxKonOS.App.FileServices;

public sealed partial class FileServicesViewModel
{
    private async Task<bool> SaveCreationAsync()
    {
        if (!CanCreateShare()) return false;
        if (SharePermissions.Any(p => !p.HasValidPrincipal))
        { Status = Ref("windows_sid_required"); return false; }
        var location = new ShareCreationLocation(ShareName.Trim(), SharePath.Trim());
        var description = ShareDescription.Trim();
        var guest = ShareGuestAllowed;
        var readOnly = ShareReadOnly;
        FileSharePermissionDto[] Grants() => SharePermissions.Select(p =>
            new FileSharePermissionDto(p.Principal.Trim(), p.SelectedAccess.Value)).ToArray();
        var grants = Grants();
        if (!ShareEnabled || location.Name.Length == 0 || location.Path.Length == 0 ||
            grants.Length == 0 && !guest || grants.Length > 128 ||
            grants.Select(p => p.Principal).Distinct(StringComparer.Ordinal).Count() != grants.Length ||
            readOnly && grants.Any(p => p.Access != FileShareAccess.Read))
        { Status = Ref("validation"); return false; }

        if (ConfirmPatchAsync is not { } confirm) { Status = Ref("preview_blocked"); return false; }
        var version = _shareEditorVersion;
        var inventory = _shareObservation;
        bool Current() => isWindowSessionCurrent() && FactsAvailable && version == _shareEditorVersion &&
            ReferenceEquals(inventory, _shareObservation) && !HasPendingPatch &&
            permissions.IsGranted(AppPermissions.ServerFileServicesRead) &&
            permissions.IsGranted(AppPermissions.ServerFileServicesManage) &&
            ShareName.Trim() == location.Name && SharePath.Trim() == location.Path &&
            ShareDescription.Trim() == description && ShareReadOnly == readOnly && ShareGuestAllowed == guest &&
            ShareEnabled && grants.SequenceEqual(Grants());

        IsAwaitingInput = true;
        NotifyActions();
        try
        {
            if (RequiresSharePathWarning(location.Path, true) &&
                !await (ConfirmSharePathAsync?.Invoke(location.Path) ?? Task.FromResult(false)))
            { Status = Ref("share_cancelled"); return false; }
            if (!Current()) { Status = Ref("share_target_changed"); return false; }
            IsBusy = true;
            IsAwaitingInput = false;
            var context = await client.GetShareCreationContextAsync(location);
            EnsureWindowSession();
            var creation = new ShareCreationIntent(context.DirectoryRef, location.Name, description, readOnly, true, guest, grants);
            var intent = new ShareChangeIntent(ShareChangeKind.Create, context.ParentRef, context.ExpectedRevision, Creation: creation);
            bool Valid() => Current() && context.ExpiresAtUtc > DateTimeOffset.UtcNow;
            if (!Valid() || !intent.ValidShape() || context.ParentRef.Length != 121 ||
                context.ExpectedRevision is not { Length: 64 } || !context.ExpectedRevision.All(Uri.IsHexDigit))
            { Status = Ref("preview_blocked"); return false; }
            var review = await client.PreviewShareChangeAsync(intent);
            EnsureWindowSession();
            if (!Valid() || review.ExpiresAtUtc != context.ExpiresAtUtc || review.Blockers.Count != 0 ||
                review.Apply is not { Action: "apply", Availability: ActionAvailability.RequiresConfirmation, ReasonCode: "host_elevation" } ||
                !review.AccessMayChange || !review.DirectoryPreserved || review.ReloadRequired != false ||
                review.ReviewId is not { Length: 46 } || !review.ReviewId.StartsWith("sr_", StringComparison.Ordinal) ||
                !creation.Differences(location.Path).SequenceEqual(review.Differences))
            { Status = Ref("preview_blocked"); return false; }

            string Flag(bool value) => T(value ? "preview_yes" : "preview_no");
            var summary = new List<string>
            {
                location.Name, location.Path, description,
                T("share_enabled") + " · " + Flag(true),
                T("share_read_only") + " · " + Flag(readOnly),
                T("share_guest") + " · " + Flag(guest), T("preview_access")
            };
            summary.AddRange(grants.Select(g => g.Principal + " · " + T("access." + g.Access)));
            IsAwaitingInput = true;
            IsBusy = false;
            if (!await confirm(string.Join(Environment.NewLine, summary)))
            { Status = Ref("share_cancelled"); return false; }
            if (!Valid()) { Status = Ref("share_target_changed"); return false; }
            if (!await EnsureElevatedAsync()) { Status = Ref("status.manage_required"); return false; }
            if (!Valid()) { Status = Ref("share_target_changed"); return false; }
            var request = new ApplyShareChange(Guid.NewGuid(), review.ReviewId, intent);
            return await SubmitEditorAsync(request.OperationId, () => client.ApplyShareChangeAsync(request));
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound)
        { Status = Ref("share_target_changed"); return false; }
        catch (Exception) { if (isWindowSessionCurrent()) Status = Ref("operation_failed"); return false; }
        finally
        {
            if (!isWindowSessionCurrent()) InvalidateWindowSession();
            IsAwaitingInput = false;
            IsBusy = false;
            NotifyActions();
        }
    }
}

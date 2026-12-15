using System.Net;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.App.FileServices;

public sealed partial class FileServicesViewModel
{
    private FileShareItem? _permissionEditorTarget;
    private string? _permissionEditorRevision;

    private async Task EditPermissionsAsync()
    {
        if (!CanEditShare() || _shareEditorOpen || PermissionTarget() is not { } item) return;
        var share = item.Resource.Value;
        SharePermissionDetails details;
        IsBusy = true;
        NotifyActions();
        try
        {
            details = await client.GetSharePermissionsAsync(item.Resource.ResourceKey);
            EnsureWindowSession();
        }
        catch (Exception)
        {
            if (isWindowSessionCurrent()) Status = Ref("preview_directory_unverified");
            return;
        }
        finally { IsBusy = false; NotifyActions(); }
        if (!CanEditShare() || !ReferenceEquals(item, PermissionTarget()) ||
            details.ShareRef != item.Resource.ResourceKey || details.Summary.Outcome != ObservationOutcome.Complete ||
            details.ShareAcl is not { Kind: ShareAclKind.Present, HasDeny: false, HasInherited: false } ||
            details.DirectoryAcl == null || string.IsNullOrWhiteSpace(details.PermissionRevision))
        { Status = Ref("preview_blocked"); return; }

        ShareName = share.Name;
        SharePath = share.Path;
        ShareDescription = share.Description ?? "";
        ShareReadOnly = share.ReadOnly;
        ShareEnabled = share.Enabled;
        ShareGuestAllowed = share.GuestAllowed;
        SharePermissions.Clear();
        foreach (var grant in share.Permissions) AddSharePermission(grant.Principal, grant.Access);
        _permissionEditorTarget = item;
        _permissionEditorRevision = details.PermissionRevision;
        try { await OpenShareEditorAsync(true); }
        finally { _permissionEditorTarget = null; _permissionEditorRevision = null; }
    }

    private SharePermissionIntent? PermissionIntent(FileShareItem item)
    {
        var share = item.Resource.Value;
        if (ShareName != share.Name || SharePath != share.Path || ShareDescription != (share.Description ?? "") ||
            ShareReadOnly != share.ReadOnly || ShareEnabled != share.Enabled || ShareGuestAllowed != share.GuestAllowed ||
            SharePermissions.Count is 0 or > 128) return null;
        var before = new Dictionary<string, FileShareAccess>(StringComparer.Ordinal);
        var after = new Dictionary<string, FileShareAccess>(StringComparer.Ordinal);
        foreach (var grant in share.Permissions)
            if (!before.TryAdd(grant.Principal, grant.Access)) return null;
        foreach (var grant in SharePermissions)
            if (!grant.HasValidPrincipal || !after.TryAdd(grant.Principal.Trim(), grant.SelectedAccess.Value)) return null;

        var changes = new List<WindowsGrantChange>();
        foreach (var sid in before.Keys.Union(after.Keys).Order(StringComparer.Ordinal))
        {
            FileShareAccess? old = before.TryGetValue(sid, out var from) ? from : null;
            FileShareAccess? next = after.TryGetValue(sid, out var to) ? to : null;
            if (old != next) changes.Add(new(sid, old, next));
        }
        return SmbWindowsPermissionsQuery.ValidChanges(changes)
            ? new(item.Resource.Revision, _permissionEditorRevision, changes.ToArray()) : null;
    }

    private async Task<bool> SubmitEditorAsync(Guid operationId, Func<Task<ShareChangeResult>> send)
    {
        _pendingPatch = new(operationId, null, true);
        _lastPatchId = operationId;
        _patchResult = null;
        IsBusy = true;
        IsAwaitingInput = false;
        FactsAvailable = false;
        InvalidatePatch();
        NotifyActions();
        try
        {
            var result = await send();
            EnsureWindowSession();
            AcceptReceipt(result);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound ||
            ex.StatusCode == HttpStatusCode.ServiceUnavailable && ex.Message == FileServiceProblemCodes.AuditUnavailable)
        {
            EnsureWindowSession();
            _pendingPatch = null;
            _patchResult = ex.StatusCode == HttpStatusCode.ServiceUnavailable
                ? "problem." + FileServiceProblemCodes.AuditUnavailable : "share_target_changed";
            await RefreshAfterPatchAsync();
            Status = Ref(_patchResult);
            return false;
        }
        catch (Exception) { EnsureWindowSession(); }
        await RefreshAfterPatchAsync();
        // Unknown submissions must leave the editor and be queried by the original operation ID.
        return true;
    }

    private async Task<bool> SavePermissionsAsync()
    {
        if (!CanEditShare() || !_shareEditorOpen || _permissionEditorTarget is not { } item ||
            !ReferenceEquals(PermissionTarget(), item) || ConfirmPatchAsync is not { } confirm)
        { Status = Ref("share_target_changed"); return false; }
        var intent = PermissionIntent(item);
        if (intent == null) { Status = Ref("permission_delta_invalid"); return false; }
        var key = item.Resource.ResourceKey;
        var version = _shareEditorVersion;
        bool Current() => isWindowSessionCurrent() && FactsAvailable && _shareEditorOpen &&
            version == _shareEditorVersion && ReferenceEquals(PermissionTarget(), item) &&
            permissions.IsGranted(AppPermissions.ServerFileServicesRead) &&
            permissions.IsGranted(AppPermissions.ServerFileServicesManage) &&
            PermissionIntent(item)?.Changes.SequenceEqual(intent.Changes) == true;
        string Access(FileShareAccess? value) => value == null ? "—" : T("access." + value);
        IsBusy = true;
        NotifyActions();
        try
        {
            var review = await client.PreviewSharePermissionsAsync(key, intent);
            EnsureWindowSession();
            bool Valid() => Current() && review.ExpiresAtUtc > DateTimeOffset.UtcNow;
            if (!Valid() || review.Intent.ExpectedRevision != intent.ExpectedRevision ||
                review.Intent.PermissionRevision != intent.PermissionRevision ||
                !review.Intent.Changes.SequenceEqual(intent.Changes) ||
                review.ReviewId is not { Length: 46 } || !review.ReviewId.StartsWith("sp_", StringComparison.Ordinal) ||
                review.Apply is not { Action: "apply", Availability: ActionAvailability.RequiresConfirmation, ReasonCode: "host_elevation" })
            { Status = Ref("preview_blocked"); return false; }
            IsAwaitingInput = true;
            IsBusy = false;
            var summary = string.Join(Environment.NewLine, intent.Changes.Select(change =>
                $"{change.Sid}   {Access(change.Before)} → {Access(change.After)}"));
            var share = item.Resource.Value;
            if (!await confirm($"{share.Name} · {share.Path}{Environment.NewLine}{T("preview_access")}{Environment.NewLine}{summary}"))
            { Status = Ref("share_cancelled"); return false; }
            if (!Valid()) { Status = Ref("share_target_changed"); return false; }
            if (!await EnsureElevatedAsync()) { Status = Ref("status.manage_required"); return false; }
            if (!Valid()) { Status = Ref("share_target_changed"); return false; }
            var request = new ApplySharePermissions(Guid.NewGuid(), review.ReviewId, intent);
            return await SubmitEditorAsync(request.OperationId, () => client.ApplySharePermissionsAsync(key, request));
        }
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

using RelaxKonOS.Protocol.Common;
using RelaxKonOS.App.FileServices;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.FileServices;
using RelaxKonOS.Protocol.FileServices;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.ServerCenter;
using Avalonia;

await ExplorerDownloadChecks.RunAsync();

AppBuilder.Configure<Application>().UsePlatformDetect().SetupWithoutStarting();
SynchronizationContext.SetSynchronizationContext(null);
using var services = new ServiceCollection()
    .AddSingleton(new LocalizationService(new ShellSettings(null!), new SshDesktopSession(null!, new RelaxKonOS.Client.Services.ShellSettings(null!))))
    .BuildServiceProvider();
typeof(RelaxKonOS.Client.App).GetProperty(nameof(RelaxKonOS.Client.App.Services))!.SetValue(null, services);
await EditorWriteChecks.RunAsync();
await UploadTransportChecks.RunAsync();
if (args.Contains("--editor-write-only")) return;

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
var client = new FakeClient();
var vm = new FileServicesViewModel(client, new Permissions(), () => true, RelaxKonOS.Client.Localization.LocalizedText.Get) { RequestHostAdministratorCredentialsAsync = _ => Task.FromResult<HostAdministratorCredentials?>(new("host-admin", "test")) };
Check(!vm.NewShareCommand.CanExecute(null), "No mutations before discovery");
await vm.StartAsync();
Check(!vm.SupportsSambaCredentials && client.UserReads == 0, "Windows capabilities");
Check(vm.ShowRunningActions && !vm.ShowStart && vm.StopCommand.CanExecute(null) && !vm.StartServiceCommand.CanExecute(null), "Running lifecycle");
await vm.StopCommand.ExecuteAsync(null);
Check(client.StatusReads == 2 && vm.ShowStart && !vm.ShowRunningActions && vm.StartServiceCommand.CanExecute(null), "Mutation refresh bypasses busy gate");
await vm.StopCommand.ExecuteAsync(null);
await vm.RestartCommand.ExecuteAsync(null);
Check(client.Writes == 1, "Direct stopped-service commands cannot bypass runtime gates");
vm.AddSharePermission();
Check(vm.SharePermissions[0].IsWindowsServer, "Windows principal selector enabled");
vm.SharePermissions[0].SelectedPrincipal = vm.SharePermissions[0].PrincipalOptions[0];
Check(vm.SharePermissions[0].Principal == "S-1-5-32-544", "Group choice submits SID");
vm.ShareName = "normal share"; vm.SharePath = @"D:\";
vm.SharePermissions[0].Principal = "Administrator";
Check(vm.SharePermissions[0].SelectedPrincipal is null, "Editing the SID clears the old Windows group");
vm.SharePermissions[0].Principal = "S-1-5-32-544";
Check(vm.SharePermissions[0].SelectedPrincipal == vm.SharePermissions[0].PrincipalOptions[0], "Entering a known SID selects its group");
vm.SharePermissions[0].Principal = "Administrator";
vm.ConfirmPatchAsync = _ => Task.FromResult(true);
Check(!await vm.SaveShareAsync(false) && client.Writes == 1, "Account name receives SID validation before submission");
vm.SharePermissions.Clear();
client.Linux = true;
await vm.RefreshCommand.ExecuteAsync(null);
Check(vm.SupportsSambaCredentials && client.UserReads == 1, "Linux users loaded");
vm.SelectedUser = vm.Users.Single();
var sambaPasswordPrompt = new TaskCompletionSource<string?>();
vm.RequestSambaPasswordAsync = () => sambaPasswordPrompt.Task;
var writesBeforePasswordPrompt = client.Writes;
var passwordUpdate = vm.SetSambaPasswordCommand.ExecuteAsync(null);
Check(vm.IsAwaitingInput && !vm.IsBusy && !vm.ToggleUserCommand.CanExecute(null) && client.Writes == writesBeforePasswordPrompt,
    "Entering a Samba password is local input and must not show operation progress or submit a request");
sambaPasswordPrompt.SetResult("a-valid-samba-password");
await passwordUpdate;
Check(!vm.IsAwaitingInput && !vm.IsBusy && client.Writes == writesBeforePasswordPrompt + 1,
    "Samba password update begins only after the local password prompt closes");
vm.AddSharePermission();
Check(vm.SharePermissions[^1].HasPrincipalOptions && vm.SharePermissions[^1].PrincipalOptions.Single().Value == "nanami", "Eligible Linux users are available as permission choices");
var removedUserPrompt = new TaskCompletionSource<string?>();
vm.SelectedUser = vm.Users.Single();
vm.RequestSambaPasswordAsync = () => removedUserPrompt.Task;
var writesBeforeRemovedUser = client.Writes;
var removedUserUpdate = vm.SetSambaPasswordCommand.ExecuteAsync(null);
vm.Users.Clear();
removedUserPrompt.SetResult("test-only-password");
await removedUserUpdate;
Check(client.Writes == writesBeforeRemovedUser && !vm.IsAwaitingInput, "A removed user cannot receive a password submitted from an old prompt");
await vm.RefreshCommand.ExecuteAsync(null);
vm.SelectedUser = new("system", false, false);
Check(!vm.ToggleUserCommand.CanExecute(null), "Ineligible user blocked");
vm.ShareName = "test"; vm.SharePath = "/srv/relaxkonos-shares/test"; vm.SharePermissions.Clear(); vm.AddSharePermission();
var writesBeforeShare = client.Writes;
Check(!await vm.SaveShareAsync(false) && client.Writes == writesBeforeShare, "Empty permission rejected");
Check(!vm.NewShareCommand.CanExecute(null), "Linux creation requires a complete native scope");
client.Linux = false;
await vm.RefreshCommand.ExecuteAsync(null);
client.EnableCreation(vm);
vm.SharePath = @"D:\RelaxKonOSShares\test";
vm.SharePermissions.Clear();
vm.AddSharePermission("S-1-5-32-544");
vm.ShareGuestAllowed = true;
vm.SharePermissions[0].SelectedAccess = vm.SharePermissions[0].AccessOptions.Single(x => x.Value == FileShareAccess.ReadWrite);
var authorization = new TaskCompletionSource<HostAdministratorCredentials?>();
vm.RequestHostAdministratorCredentialsAsync = _ => authorization.Task;
var save = vm.SaveShareAsync(false);
Check(vm.IsAwaitingInput && !vm.IsBusy && !vm.NewShareCommand.CanExecute(null), "Serialized while waiting for authorization");
Check(!await vm.SaveShareAsync(false), "Concurrent save blocked");
authorization.SetResult(new("host-admin", "test"));
Check(await save && client.Writes == writesBeforeShare + 1, "Guest-enabled writable share saves without global read-only");
vm.SelectedShare = new("id", "test", "/test", null, true, true, false, [], true);
client.Linux = true;
client.State = FileServiceRuntimeState.NotInstalled;
await vm.RefreshCommand.ExecuteAsync(null);
Check(!vm.NewShareCommand.CanExecute(null) && !vm.StartServiceCommand.CanExecute(null), "Not installed actions");
client.Supported = false;
await vm.RefreshCommand.ExecuteAsync(null);
Check(vm.SupportsInstall, "Host install capability stays a reported fact even when another capability is unhealthy");
client.Supported = true;
await InstallationRoutingChecks.RunAsync(vm);
await ReadRecoveryChecks.RunAsync();
await PatchPreviewChecks.RunAsync();
var originalShare = new FileShareDto("original", "original", "/srv/relaxkonos-shares/original", null, false, true, false, [new("nanami", FileShareAccess.Read)], true);
var otherShare = originalShare with { Id = "other", Name = "other" };
var windowsOriginal = originalShare with { Path = @"D:\RelaxKonOSShares\original", Permissions = [new("S-1-5-32-544", FileShareAccess.Read)] };
SharePermissionDetails CompleteAcl(string key) => new(key, ObservationSummary.Create(DateTimeOffset.UtcNow,
    [new("directory.acl", ObservationSourceStatus.Succeeded, [])]), new(ShareAclKind.Present, false, false),
    new(ShareAclKind.Present, false, false), null, new string('B', 64),
    new("permissions.change", ActionAvailability.Denied, "review_required"));
var locationClient = new FakeClient { ShareData = [windowsOriginal], ProviderId = "windows.netshare",
    PermissionReader = key => Task.FromResult(CompleteAcl(key)) };
var locationVm = new FileServicesViewModel(locationClient, new Permissions(), () => true, RelaxKonOS.Client.Localization.LocalizedText.Get);
await locationVm.StartAsync();
locationVm.SelectedShare = windowsOriginal;
var editChecked = false;
locationVm.ShowSharePathPickerAsync = () => throw new Exception("Windows edit opened a path picker");
locationVm.RequestHostAdministratorCredentialsAsync = _ => throw new Exception("Changed Windows target requested elevation");
locationVm.ShowShareEditorAsync = async editing =>
{
    Check(editing && !locationVm.CanChangeShareLocation, "Windows edit must lock name and path");
    await locationVm.PickSharePathAsync();
    locationVm.SharePath = @"D:\RelaxKonOSShares\other";
    Check(!await locationVm.SaveShareAsync(true), "Windows draft changed path");
    locationVm.SharePath = windowsOriginal.Path;
    locationVm.ShareName = "renamed";
    Check(!await locationVm.SaveShareAsync(true), "Windows draft changed name");
    editChecked = true;
};
await locationVm.EditShareCommand.ExecuteAsync(null);
Check(editChecked && locationVm.CanChangeShareLocation && locationClient.Writes == 0, "Windows edit leaked constraints or wrote a new target");
SharePermissionDetails Details(string key) => new(key, ObservationSummary.Create(DateTimeOffset.UtcNow,
    [new("directory.acl", ObservationSourceStatus.Failed, [new("directory.acl", "unknown", false)])]),
    new(ShareAclKind.Present, true, true), null, null, null, new("permissions.change", ActionAvailability.Unknown, "unknown"));
var latePermissions = new TaskCompletionSource<SharePermissionDetails>();
locationClient.PermissionReader = key => latePermissions.Task;
var readingPermissions = locationVm.InspectPermissionsCommand.ExecuteAsync(null);
locationVm.SelectedShare = null;
locationVm.SelectedShare = windowsOriginal;
latePermissions.SetResult(Details(windowsOriginal.Id));
await readingPermissions;
Check(locationVm.PermissionText == string.Empty, "A late ACL reply survived a selection change");
locationClient.PermissionReader = key => Task.FromResult(Details(key));
await locationVm.InspectPermissionsCommand.ExecuteAsync(null);
Check(locationVm.PermissionText.Contains(locationVm.Labels("file_services.acl.deny")) &&
    locationVm.PermissionText.Contains(locationVm.Labels("file_services.acl.unknown")) && locationClient.Writes == 0,
    "ACL details confused directory access with share rules");
locationClient.PermissionReader = key => Task.FromResult(Details(key) with
    { ShareAcl = null, UnixDirectory = new(493, true, true) });
await locationVm.InspectPermissionsCommand.ExecuteAsync(null);
Check(locationVm.PermissionText.Contains("0755") &&
    locationVm.PermissionText.Contains(locationVm.Labels("file_services.acl.default")),
    "POSIX directory mode or default ACL was not distinguished from share rules.");
locationClient.PartialShares = true;
await locationVm.RefreshCommand.ExecuteAsync(null);
Check(locationVm.ShareCoverageIncomplete && locationVm.Shares.Count == 1 &&
    !locationVm.NewShareCommand.CanExecute(null) && !locationVm.EditShareCommand.CanExecute(null) &&
    locationVm.StopCommand.CanExecute(null) &&
    !await locationVm.SaveShareAsync(false) && locationClient.Writes == 0, "Partial coverage lost rows or opened share writes");
locationClient.PartialShares = false;
await locationVm.RefreshCommand.ExecuteAsync(null);
Check(!locationVm.ShareCoverageIncomplete && locationVm.EditShareCommand.CanExecute(null), "Complete share refresh failed to recover");
var targetClient = new FakeClient { ProviderId = "windows.netshare", ShareRevision = new string('A', 64),
    ShareData = [windowsOriginal, otherShare], PermissionReader = key => Task.FromResult(CompleteAcl(key)) };
var targetVm = new FileServicesViewModel(targetClient, new Permissions(), () => true, key => key)
{ RequestHostAdministratorCredentialsAsync = _ => Task.FromResult<HostAdministratorCredentials?>(new("admin", "test")) };
await targetVm.StartAsync();
targetVm.SelectedShare = windowsOriginal;
var permissionPreviews = 0;
var permissionSubmissions = 0;
var signedReview = "sp_" + new string('R', 43);
targetClient.PermissionPreview = (key, intent) =>
{
    permissionPreviews++;
    Check(key == windowsOriginal.Id && intent.ExpectedRevision == targetClient.ShareRevision &&
        intent.PermissionRevision == new string('B', 64) && intent.Changes is
        [{ Sid: "S-1-5-32-545", Before: null, After: FileShareAccess.ReadWrite }], "Wrong permission delta");
    return Task.FromResult(new SharePermissionPreview(signedReview, DateTimeOffset.UtcNow.AddMinutes(1), intent,
        new("apply", ActionAvailability.RequiresConfirmation, "host_elevation")));
};
var validPreview = targetClient.PermissionPreview;
targetVm.ConfirmPatchAsync = _ => throw new Exception("Unexpected confirmation");
targetVm.ShowShareEditorAsync = async editing =>
{
    Check(!await targetVm.SaveShareAsync(false), "Edit dialog submitted a create request");
    targetVm.AddSharePermission("S-1-5-32-545", FileShareAccess.ReadWrite);
    targetVm.SelectedShare = otherShare;
    Check(!await targetVm.SaveShareAsync(editing) && permissionPreviews == 0, "A changed selection redirected an edit");
    targetVm.SelectedShare = windowsOriginal;
    targetClient.PermissionPreview = async (key, intent) =>
    {
        var valid = await validPreview(key, intent);
        return valid with { Intent = intent with { PermissionRevision = new string('C', 64) } };
    };
    Check(!await targetVm.SaveShareAsync(editing) && targetVm.StatusText.Contains("preview_blocked"),
        "Mismatched ACL evidence was accepted");
    targetClient.PermissionPreview = async (key, intent) => (await validPreview(key, intent)) with
        { Apply = new("apply", ActionAvailability.Denied, "permission_publication_unverified") };
    Check(!await targetVm.SaveShareAsync(editing) && targetVm.StatusText.Contains("preview_blocked"),
        "Unavailable publisher reached confirmation");
    targetClient.PermissionPreview = validPreview;
    targetVm.ConfirmPatchAsync = _ => { targetVm.SharePermissions[1].Principal = "S-1-5-11"; return Task.FromResult(true); };
    Check(!await targetVm.SaveShareAsync(editing) && targetClient.ElevationCredentials.Count == 0, "Changed draft reached elevation");
    targetVm.SharePermissions[1].Principal = "S-1-5-32-545";
    await targetVm.RefreshCommand.ExecuteAsync(null);
    Check(!await targetVm.SaveShareAsync(editing) && permissionPreviews == 3, "Refresh reused a stale permission draft");
};
await targetVm.EditShareCommand.ExecuteAsync(null);
targetVm.SelectedShare = windowsOriginal;
targetVm.ConfirmPatchAsync = summary => Task.FromResult(summary.Contains("S-1-5-32-545") && !summary.Contains("S-1-5-32-544"));
Guid sent = default;
targetClient.PermissionSubmit = (key, request) =>
{
    permissionSubmissions++;
    Check(key == windowsOriginal.Id && request.ReviewId == signedReview, "Wrong submission reference or review");
    sent = request.OperationId;
    throw new IOException("lost receipt");
};
targetVm.ShowShareEditorAsync = async editing =>
{
    targetVm.AddSharePermission("S-1-5-32-545", FileShareAccess.ReadWrite);
    Check(await targetVm.SaveShareAsync(editing), "Unknown write left the editor open for resubmission");
};
await targetVm.EditShareCommand.ExecuteAsync(null);
Check(sent != Guid.Empty && targetVm.HasPendingPatch && !targetVm.EditShareCommand.CanExecute(null),
    "Permission submission failed to block duplicate writes");
targetClient.QueryPatch = id => Task.FromResult(new ShareChangeResult(id, ShareOperationStage.ConfigurationOnly, true,
    ShareRecordState.Recorded, ShareRecordState.Recorded, ShareVerificationState.ConfigurationOnly, true));
await targetVm.QueryPatchCommand.ExecuteAsync(null);
Check(!targetVm.HasPendingPatch && permissionSubmissions == 1 && targetVm.PatchReceipt.Contains(sent.ToString("D")),
    "Permission receipt recovery resubmitted or lost the operation");
var pickedPath = new TaskCompletionSource<string?>();
Task? pendingPicker = null;
targetVm.ShowSharePathPickerAsync = () => pickedPath.Task;
targetVm.ShowShareEditorAsync = _ => { pendingPicker = targetVm.PickSharePathAsync(); return Task.CompletedTask; };
await targetVm.NewShareCommand.ExecuteAsync(null);
targetVm.SharePath = "new draft path";
pickedPath.SetResult("late old path");
await pendingPicker!;
Check(targetVm.SharePath == "new draft path", "A picker returning after the editor closes cannot overwrite a new draft");
var pathChange = new TaskCompletionSource<string?>();
targetVm.ShowSharePathPickerAsync = () => pathChange.Task;
var pathTask = targetVm.PickSharePathAsync();
targetVm.SharePath = "manually corrected path";
pathChange.SetResult("picked path");
await pathTask;
Check(targetVm.SharePath == "manually corrected path", "Late picker result preserves a manual path correction");
targetClient.ShareData = [originalShare, otherShare];
await targetVm.RefreshCommand.ExecuteAsync(null);
targetVm.SelectedShare = originalShare;
Check(!FileServicesViewModel.RequiresSharePathWarning(@"d:\RelaxKonOSShares\folder", true), "Default Windows subtree needs no warning");
Check(FileServicesViewModel.RequiresSharePathWarning(@"D:\RelaxKonOSSharesOther", true), "Sibling prefix is outside default root");
Check(FileServicesViewModel.RequiresSharePathWarning(@"D:\RelaxKonOSShares\..\private", true), "Traversal cannot skip warning");
Check(!FileServicesViewModel.RequiresSharePathWarning("/srv/relaxkonos-shares/folder", false), "Default Linux subtree needs no warning");
{
    var warningClient = new FakeClient();
    var warningVm = new FileServicesViewModel(warningClient, new Permissions(), () => true, RelaxKonOS.Client.Localization.LocalizedText.Get);
    await warningVm.StartAsync();
    warningVm.ShareName = "共享"; warningClient.EnableCreation(warningVm); warningVm.AddSharePermission("S-1-5-32-544"); warningVm.SharePath = @"E:\Test";
    var passwordRequests = 0;
    warningVm.RequestHostAdministratorCredentialsAsync = _ => { passwordRequests++; return Task.FromResult<HostAdministratorCredentials?>(new("host-admin", "test")); };
    var confirmation = new TaskCompletionSource<bool>();
    warningVm.ConfirmSharePathAsync = _ => confirmation.Task;
    var pendingSave = warningVm.SaveShareAsync(false);
    Check(warningVm.IsAwaitingInput && !warningVm.IsBusy && passwordRequests == 0 && warningClient.Writes == 0, "Path confirmation precedes password and mutation");
    Check(!await warningVm.SaveShareAsync(false), "Concurrent save cannot bypass warning");
    confirmation.SetResult(false);
    Check(!await pendingSave && warningClient.Writes == 0 && passwordRequests == 0, "Cancel leaves share untouched");
    warningVm.ConfirmSharePathAsync = _ => Task.FromResult(true);
    var previewCreation = warningClient.PreviewReader!;
    var confirmations = 0;
    warningVm.ConfirmPatchAsync = _ => { confirmations++; return Task.FromResult(true); };
    warningClient.PreviewReader = async intent => (await previewCreation(intent)) with
        { Differences = [new("directory", null, "unexpected")] };
    Check(!await warningVm.SaveShareAsync(false) && confirmations == 0 && passwordRequests == 0,
        "Altered creation preview reached confirmation");
    warningClient.PreviewReader = previewCreation;
    warningVm.ConfirmPatchAsync = _ => { warningVm.SharePath = @"E:\Other"; return Task.FromResult(true); };
    Check(!await warningVm.SaveShareAsync(false) && passwordRequests == 0 && warningClient.Writes == 0,
        "Changing the directory during confirmation reused the original review");
    warningVm.SharePath = @"E:\Test";
    warningVm.ConfirmPatchAsync = summary => Task.FromResult(summary.Contains(warningVm.ShareName) &&
        summary.Contains(warningVm.SharePath) && summary.Contains("S-1-5-32-544"));
    Check(await warningVm.SaveShareAsync(false) && warningClient.Writes == 1 && passwordRequests == 1, "Confirmed non-default path is shared");
}
var retryClient = new FakeClient { InvalidElevationAttempts = 1 };
var retryVm = new FileServicesViewModel(retryClient, new Permissions(), () => true, RelaxKonOS.Client.Localization.LocalizedText.Get);
await retryVm.StartAsync();
var promptErrors = new List<string?>();
retryVm.RequestHostAdministratorCredentialsAsync = error =>
{
    promptErrors.Add(error);
    return Task.FromResult<HostAdministratorCredentials?>(new("host-admin", error is null ? "incorrect" : "correct"));
};
await retryVm.StopCommand.ExecuteAsync(null);
Check(promptErrors.Count == 2 && promptErrors[0] is null && !string.IsNullOrWhiteSpace(promptErrors[1])
    && retryClient.ElevationCredentials.SequenceEqual([new("host-admin", "incorrect"), new("host-admin", "correct")]) && retryClient.Writes == 1,
    "An invalid host administrator credential shows an error and requests a replacement before the operation runs");
var nonAdministratorClient = new FakeClient { NonAdministratorElevationAttempts = 1 };
var nonAdministratorVm = new FileServicesViewModel(nonAdministratorClient, new Permissions(), () => true, RelaxKonOS.Client.Localization.LocalizedText.Get);
await nonAdministratorVm.StartAsync();
var nonAdministratorErrors = new List<string?>();
nonAdministratorVm.RequestHostAdministratorCredentialsAsync = error =>
{
    nonAdministratorErrors.Add(error);
    return Task.FromResult<HostAdministratorCredentials?>(new(error is null ? "standard-user" : "host-admin", "correct"));
};
await nonAdministratorVm.StopCommand.ExecuteAsync(null);
Check(nonAdministratorErrors.Count == 2 && nonAdministratorErrors[0] is null && !string.IsNullOrWhiteSpace(nonAdministratorErrors[1])
    && nonAdministratorClient.ElevationCredentials.SequenceEqual([new("standard-user", "correct"), new("host-admin", "correct")]) && nonAdministratorClient.Writes == 1,
    "A non-administrator account asks for a different administrator credential before the operation runs");
Console.WriteLine("Passed: platform discovery, lifecycle refresh, user eligibility, validation, authorization serialization, password retry and installation routing.");

sealed class Permissions : IAppPermissionScope
{
 public AppPermissionStatus GetStatus(string id) => AppPermissionStatus.Granted;
 public bool IsGranted(string id) => true;
 public Task<AppPermissionStatus> RequestAsync(string id, CancellationToken ct = default) => Task.FromResult(AppPermissionStatus.Granted);
 public Task OpenSettingsAsync() => Task.CompletedTask;
}
sealed class FakeClient : IServerFileServices
{
 public string? FailRead;
 public Action<string>? BeforeRead;
 public Func<string, SharePermissionIntent, Task<SharePermissionPreview>>? PermissionPreview;
 public Func<string, ApplySharePermissions, Task<ShareChangeResult>>? PermissionSubmit;
 public bool LoseWriteReceipt;
 public HttpStatusCode? RejectWrite;
 public Action? BeforeWriteReceipt;
 public IReadOnlyList<FileShareDto> ShareData = [];
 private void Read(string stage) { BeforeRead?.Invoke(stage); if (FailRead == stage) throw new HttpRequestException("test read failure"); }
 public bool Linux; public bool Supported = true; public int StatusReads, UserReads, Writes, InvalidElevationAttempts, NonAdministratorElevationAttempts;
 public List<HostAdministratorCredentials> ElevationCredentials { get; } = [];
 public FileServiceRuntimeState State = FileServiceRuntimeState.Running;
 public Task<FileServiceStatusDto> GetStatusAsync(CancellationToken ct = default) { Read("status"); StatusReads++; return Task.FromResult(new FileServiceStatusDto(FileServiceProtocol.Smb, State, "test", State == FileServiceRuntimeState.Running, true)); }
 public bool ShareCreationSupported = true;
 public Task<FileServiceCapabilitiesDto> GetCapabilitiesAsync(CancellationToken ct = default) { Read("capabilities"); return Task.FromResult(new FileServiceCapabilitiesDto(Supported, Linux, Linux, !Linux, true, ShareCreationSupported, true, true, true, true, true, null)); }
 public Func<ApplyShareChange, Task<ShareChangeResult>>? SubmitPatch;
 public Func<Guid, Task<ShareChangeResult>>? QueryPatch;
 public Task<ShareChangeResult> ApplyShareChangeAsync(ApplyShareChange request, CancellationToken ct = default) =>
     SubmitPatch?.Invoke(request) ?? throw new InvalidOperationException("Unexpected share submission");
 public Func<Guid?, Task<IReadOnlyList<Guid>>>? PendingReader;
 public Task<IReadOnlyList<Guid>> ListPendingShareOperationsAsync(Guid? after, CancellationToken ct = default) =>
     PendingReader?.Invoke(after) ?? throw new InvalidOperationException("Unexpected pending query");
 public Task<ShareChangeResult> GetShareOperationAsync(Guid operationId, CancellationToken ct = default) =>
     QueryPatch?.Invoke(operationId) ?? throw new InvalidOperationException("Unexpected share operation query");
 public Func<ShareChangeIntent, Task<ShareChangePreview>>? PreviewReader;
 public string ProviderId = "fixture";
 public string? ShareReference;
 public string ShareRevision = "test";
 public Task<ShareChangePreview> PreviewShareChangeAsync(ShareChangeIntent intent, CancellationToken ct = default) =>
     PreviewReader?.Invoke(intent) ?? throw new InvalidOperationException("Unexpected share preview");
 public Task<ShareChangeResult> ApplySharePermissionsAsync(string shareRef, ApplySharePermissions request, CancellationToken ct = default) =>
    PermissionSubmit?.Invoke(shareRef, request) ?? throw new InvalidOperationException("Unexpected permission submission.");
 public Task<ShareCreationContext> GetShareCreationContextAsync(ShareCreationLocation location, CancellationToken ct = default) =>
    CreationReader?.Invoke(location) ?? throw new InvalidOperationException("Unexpected share creation context.");
 public Func<ShareCreationLocation, Task<ShareCreationContext>>? CreationReader;
 public void EnableCreation(FileServicesViewModel model)
 {
     model.ConfirmPatchAsync = _ => Task.FromResult(true);
     var scope = new ShareCreationContext("sc_" + new string('x', 118), new string('B', 64),
         "sd_" + new string('a', 90), DateTimeOffset.UtcNow.AddMinutes(4));
     var review = "sr_" + new string('c', 43);
     string path = "";
     CreationReader = location => { path = location.Path; return Task.FromResult(scope); };
     PreviewReader = intent => Task.FromResult(new ShareChangePreview(review, scope.ExpiresAtUtc,
         intent.Creation!.Differences(path), false, true, true, [],
         new("apply", ActionAvailability.RequiresConfirmation, "host_elevation")));
     SubmitPatch = request =>
     {
         if (request.ReviewId != review || request.Intent.Kind != ShareChangeKind.Create ||
             request.Intent.Creation?.DirectoryRef != scope.DirectoryRef || request.Intent.ShareRef != scope.ParentRef ||
             request.Intent.ExpectedRevision != scope.ExpectedRevision) throw new Exception("Wrong creation evidence");
         Result();
         return Task.FromResult(new ShareChangeResult(request.OperationId, ShareOperationStage.ConfigurationOnly, true,
             ShareRecordState.Recorded, ShareRecordState.Recorded, ShareVerificationState.ConfigurationOnly, true));
     };
 }
 public Task<SharePermissionPreview> PreviewSharePermissionsAsync(string shareRef, SharePermissionIntent intent, CancellationToken ct = default) =>
    PermissionPreview?.Invoke(shareRef, intent) ?? throw new InvalidOperationException("Unexpected permission preview.");
 public Task<SharePermissionDetails> GetSharePermissionsAsync(string shareRef, CancellationToken ct = default) =>
     PermissionReader?.Invoke(shareRef) ?? throw new InvalidOperationException();
 public Func<string, Task<SharePermissionDetails>>? PermissionReader;
 public bool PartialShares, OnlyAccessMissing, RemovalOffered;
 public string? RemovalTargetId;
 public Task<Observation<FileShareItem>> ObserveSharesAsync(CancellationToken ct = default)
 {
     Read("shares");
     var source = OnlyAccessMissing ? "samba.disk" : "fixture";
     var summary = ObservationSummary.Create(DateTimeOffset.UtcNow, [new(source, ObservationSourceStatus.Succeeded,
         OnlyAccessMissing ? [new(source, "effective_access_unverified", false)] :
         PartialShares ? [new(source, "partial", true)] : [])]);
     return Task.FromResult(new Observation<FileShareItem>(summary, ShareData.Select(x =>
         new FileShareItem(new(ProviderId, ShareReference ?? x.Id, "fixture", ShareRevision, x,
             [new("edit", ActionAvailability.RequiresConfirmation, "test"), RemovalOffered && (RemovalTargetId == null || RemovalTargetId == x.Id)
                 ? new("remove", ActionAvailability.RequiresConfirmation, "removal_review_required")
                 : new("remove", PartialShares ? ActionAvailability.Unknown : ActionAvailability.Denied,
                 PartialShares ? "evidence_incomplete" : "creation_continuity_unverified")]),
             x.Managed ? ShareOwnershipEvidence.Recorded : ShareOwnershipEvidence.NoRecord, true)).ToArray()));
 }
 public Task<IReadOnlyList<FileServiceUserDto>> ListUsersAsync(CancellationToken ct = default) { Read("users"); UserReads++; return Task.FromResult<IReadOnlyList<FileServiceUserDto>>(Linux ? [new("nanami", false, true)] : []); }
 public Task<FileServiceConnectionInfoDto> GetConnectionAsync(CancellationToken ct = default) { Read("connection"); return Task.FromResult(new FileServiceConnectionInfoDto("host",445,"\\\\host\\","smb://host/")); }
 private Task<FileServiceOperationResultDto> Result() { Writes++; BeforeWriteReceipt?.Invoke(); if (RejectWrite is { } status) throw new HttpRequestException("test refusal", null, status); if (LoseWriteReceipt) throw new HttpRequestException("test lost receipt"); return Task.FromResult(new FileServiceOperationResultDto(Guid.NewGuid(),true)); }
 public Task<FileServiceOperationResultDto> LifecycleAsync(SmbLifecycleAction action, CancellationToken ct = default) { State = action == SmbLifecycleAction.Stop ? FileServiceRuntimeState.Stopped : FileServiceRuntimeState.Running; return Result(); }
 public Task<FileServiceOperationResultDto> SetUserEnabledAsync(string username,bool enabled,CancellationToken ct = default) => Result();
 public Task<FileServiceOperationResultDto> SetSambaPasswordAsync(string username,SetSambaPasswordRequest r,CancellationToken ct = default) => Result();
 public Task<bool> ElevateAsync(HostAdministratorCredentials credentials,CancellationToken ct = default)
 {
     ElevationCredentials.Add(credentials);
     if (InvalidElevationAttempts-- > 0) throw new HttpRequestException("elevation-password-invalid", null, HttpStatusCode.Forbidden);
     if (NonAdministratorElevationAttempts-- > 0) throw new HttpRequestException("elevation-account-not-administrator", null, HttpStatusCode.Forbidden);
     return Task.FromResult(true);
 }
}

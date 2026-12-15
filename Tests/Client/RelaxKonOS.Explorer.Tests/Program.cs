using RelaxKonOS.App.Explorer;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Apps.Explorer.Converters;
using RelaxKonOS.UI.FileBrowser;
using RelaxKonOS.UI.Imaging;
using System.Reflection;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.Client.Apps.Explorer.ViewModels;
using RelaxKonOS.Client.Services.UserExecution;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.UserExecution;
using ExplorerSortField = RelaxKonOS.AppSDK.ExplorerSortField;
using ExplorerViewPreferences = RelaxKonOS.AppSDK.ExplorerViewPreferences;

if (OperatingSystem.IsWindows() && args.Length == 1 && args[0].StartsWith("--clipboard-"))
{
    Environment.ExitCode = WindowsClipboardAcceptance.Run(args[0]);
    return;
}

var passed = 0;
void Check(bool condition, string label)
{
    if (!condition) throw new Exception(label);
    Console.WriteLine($"PASS {++passed}: {label}");
}
Check(CloudAuthorizationNavigation.TryGetBrowserUri("baidu-netdisk", "https://openapi.baidu.com/device", out _), "Baidu device authorization uses official HTTPS origin");
foreach (var address in new[] { "http://openapi.baidu.com/", "https://openapi.baidu.com.evil.test/", "https://evil.test/", "https://user@openapi.baidu.com/", "https://openapi.baidu.com:8443/", "file:///etc/passwd", "javascript:alert(1)" })
    Check(!CloudAuthorizationNavigation.TryGetBrowserUri("baidu-netdisk", address, out _), "Reject unsafe authorization navigation: " + address);
Check(!CloudAuthorizationNavigation.TryGetBrowserUri("webdav", "https://openapi.baidu.com/", out _), "Reject unsupported authorization protocol");
var accountNavigation = new CloudAccountNavigation();
var baiduOne = Guid.NewGuid();
var baiduTwo = Guid.NewGuid();
var folderOne = new CloudEntryDto("account-one-reference", "Shared name", true, null, null);
var folderTwo = new CloudEntryDto("account-two-reference", "Shared name", true, null, null);
accountNavigation.Save(baiduOne, [folderOne]);
accountNavigation.Save(baiduTwo, [folderTwo]);
Check(accountNavigation.Get(baiduOne).Single().Reference == folderOne.Reference && accountNavigation.Get(baiduTwo).Single().Reference == folderTwo.Reference, "Multiple Baidu navigation states isolated");
Check(accountNavigation.Get(Guid.NewGuid()).Length == 0, "New account starts at its own root");
var navigationCopy = accountNavigation.Get(baiduOne);
navigationCopy[0] = folderTwo;
Check(accountNavigation.Get(baiduOne).Single() == folderOne, "Navigation caller cannot modify another snapshot");
accountNavigation.Retain([baiduTwo]);
Check(accountNavigation.Get(baiduOne).Length == 0 && accountNavigation.Get(baiduTwo).Length == 1, "Revocation drops only revoked account navigation");
accountNavigation.Clear();
Check(accountNavigation.Get(baiduTwo).Length == 0, "Disconnect clears every account reference");
await PickerMemoryChecks.RunAsync(Check);
await OwnershipDialogChecks.RunAsync(Check);
FileBrowserPresentationChecks.Run(Check);
WorkspaceHistoryChecks.Run(Check);
CloudBrowserChecks.Run(Check);
ComputerOverviewChecks.Run(Check);
ComputerDriveCard LocalCard(FileSystemEntryDto entry) => ComputerDriveCard.Local(entry, LocalizedText.Get, EntrySizeToStringConverter.FormatDriveCapacity);
var capacityEntry = new FileSystemEntryDto("/data", "Data", 100, FileSystemEntryType.Drive, null, null, null, false, false, null) { AvailableFreeSpace = 25 };
Check(LocalCard(capacityEntry).UsedPercent == 75, "Drive card reports measured utilization");
Check(LocalCard(capacityEntry with { AvailableFreeSpace = 0 }).UsedPercent == 100, "Full disk preserves zero free capacity");
Check(LocalCard(capacityEntry with { Size = null }).UsedPercent is null, "Unknown capacity has no fabricated progress");
Check(LocalCard(capacityEntry with { AvailableFreeSpace = 101 }).UsedPercent is null, "Invalid capacity is not displayed as a misleading gauge");
var cloudCard1 = ComputerDriveCard.Cloud(new CloudConnectionDto(baiduOne, "Personal", "baidu-netdisk", true), LocalizedText.Get);
var cloudCard2 = ComputerDriveCard.Cloud(new CloudConnectionDto(baiduTwo, "Personal", "baidu-netdisk", true), LocalizedText.Get);
Check(cloudCard1.ConnectionId != cloudCard2.ConnectionId && cloudCard1.Detail != cloudCard2.Detail, "Same-name cloud accounts retain separate identity and labels");
Check(cloudCard1.Path is null && cloudCard1.UsedPercent is null, "Cloud accounts never become local paths or fabricated capacity");
var navigationDrives = typeof(ExplorerViewModel).GetMethod("GetNavigationDrives", BindingFlags.NonPublic | BindingFlags.Static)!;
var filteredDrives = (IReadOnlyList<DriveDto>)navigationDrives.Invoke(null, new object[] { new DriveDto[] {
    new("Root", "/", 100, 20, true, true), new("External", "/media/disk", 200, 40, true, true),
    new("Denied", "/secret", 200, 40, true, false), new("Offline", "/offline", null, null, false, true) } })!;
Check(filteredDrives.Count == 2 && filteredDrives[1].Path == "/media/disk", "Computer keeps browsable mounted disks alongside Linux root and excludes unavailable/denied drives");

var driveClient = DispatchProxy.Create<IExplorerClient, ExplorerFake>();
var driveFake = (ExplorerFake)(object)driveClient;
driveFake.Drive = driveFake.Drive with { TotalSize = 4096, AvailableFreeSpace = 1024 };
using (var driveView = new ExplorerViewModel(driveClient) { FileListCacheEnabled = true })
{
    await driveView.LoadRootAsync();
    Check(driveView.Nodes.All(n => !n.IsNetwork), "Explorer omits nonfunctional Network navigation");
    await driveView.NavigateToAsync(null);
    Check(driveView.Entries.Single() is { Size: 4096, AvailableFreeSpace: 1024 },
        "Computer keeps both capacity fields from the drive listing");
    await driveView.NavigateToAsync("/other");
    driveFake.Drive = driveFake.Drive with { AvailableFreeSpace = 0 };
    await driveView.NavigateToAsync(null);
    Check(driveView.Entries.Single() is { Size: 4096, AvailableFreeSpace: 0 },
        "Computer refreshes cached drive capacity and preserves zero free bytes");
}
ImageViewerChecks.Run(Check);
await ArchiveBrowserChecks.RunAsync(Check);
await HostFileClipboardChecks.RunAsync(Check);
await MacosClipboardChecks.RunAsync(Check);
await LinuxClipboardChecks.RunAsync(Check);
FileTransferMetricsChecks.Run(Check);
WindowsFileClipboardChecks.Run(Check);
Check(ExplorerBreadcrumb.ParentPath("/home/alice") == "/home", "POSIX parent");
Check(ExplorerBreadcrumb.ParentPath("/") is null, "POSIX root goes to Computer");
Check(ExplorerBreadcrumb.ParentPath(@"C:\Users\Alice") == @"C:\Users", "Windows parent on any client OS");
Check(ExplorerBreadcrumb.ParentPath(@"C:\") is null, "Drive root goes to Computer");
Check(ExplorerBreadcrumb.ParentPath(@"\\host\share\folder") == @"\\host\share", "UNC share parent");
Check(ExplorerBreadcrumb.ParentPath(@"\\host\share") is null, "UNC share is a root");
Check(ExplorerBreadcrumb.FromPath("/a/back\\slash")[^1].Path == "/a/back\\slash", "POSIX filenames can contain backslashes");

// 标签条的图标与导航树同源。标签代表的是一个"位置"而不是一个文件，所以它只有三种身份：
// 没有位置（此电脑）、位置本身是根（盘符）、其余都是目录。"是不是根"复用面包屑的判据，
// 因为它已经同时覆盖 POSIX、Windows 盘符与 UNC 共享三种形态。
var iconTabs = new ExplorerTabs(key => LocalizedText.Get(key), ExplorerBreadcrumb.IsRoot);
Check(iconTabs.Open(null, null).IconKind == TreeNodeIconKind.Computer, "A tab without a location is the Computer");
Check(iconTabs.Open("/", null).IconKind == TreeNodeIconKind.Drive, "The POSIX root tab is a drive");
Check(iconTabs.Open(@"C:\", null).IconKind == TreeNodeIconKind.Drive, "A Windows drive root tab is a drive");
Check(iconTabs.Open(@"\\host\share", null).IconKind == TreeNodeIconKind.Drive, "A UNC share root tab is a drive");
Check(iconTabs.Open("/home/alice", null).IconKind == TreeNodeIconKind.Folder, "A nested location tab is a folder");
Check(iconTabs.Open(@"C:\Program Files", null).IconKind == TreeNodeIconKind.Folder, "A nested Windows location tab is a folder");

// 用户执行被拒时，用户看到的必须是本地化的原因与出路，而不是服务端的英文 detail。
// 这里只断言映射决策（键），文案由三语包与 verify-localization.py 保证。
Check(UserExecutionProblemText.TryResolveKey(
        UserExecutionProblemTypes.Uri(UserExecutionProblemCode.IdentityNotEligible), out var ineligibleKey)
    && ineligibleKey == "common.problem.identity_not_eligible",
    "An ineligible identity resolves to its localized explanation");
Check(UserExecutionProblemText.TryResolveKey(UserExecutionProblemTypes.IdentityNotExecutable, out var notExecutableKey)
    && notExecutableKey == "common.problem.identity_not_executable",
    "A bare problem code resolves like the full problem type URI");
Check(UserExecutionProblemText.ResolveKeyForReason(ServerExecutionEligibilityReasons.ReservedIdentity)
        == "common.problem.identity_not_eligible"
    && UserExecutionProblemText.ResolveKeyForReason(ServerExecutionEligibilityReasons.ServerAccountRequired)
        == "common.problem.identity_not_executable",
    "Login-time eligibility reasons map onto the same explanations");
Check(!UserExecutionProblemText.TryResolveKey("https://relaxkonos.app/problems/device-unavailable", out _)
    && UserExecutionProblemText.ResolveKeyForReason(ServerExecutionEligibilityReasons.UnsupportedPlatform) is null,
    "An unknown cause keeps the server detail instead of a wrong explanation");

using (var upward = new ExplorerViewModel(DispatchProxy.Create<IExplorerClient, ExplorerFake>()))
{
    await upward.NavigateToAsync("/a/folder");
    await upward.GoUpCommand.ExecuteAsync(null);
    Check(upward.SelectedEntry?.Path == "/a/folder" && upward.SelectedEntries.Single() == upward.SelectedEntry,
        "Up selects the directory just left");
    await upward.NavigateToAsync("/a/folder/child");
    await upward.NavigateToAsync("/a");
    Check(upward.SelectedEntry?.Path == "/a/folder", "An ancestor jump finds the direct child");
    await upward.NavigateToAsync("/a/folder-old");
    await upward.NavigateToAsync("/a");
    Check(upward.SelectedEntry is null, "An absent child never selects a prefix match");
    await upward.NavigateToAsync("/a/Folder");
    await upward.NavigateToAsync("/a");
    Check(upward.SelectedEntry is null, "POSIX ancestor selection respects case");
    await upward.NavigateToAsync(@"C:\Data\FOLDER");
    await upward.NavigateToAsync(@"C:\data");
    Check(upward.SelectedEntry?.Name == "folder", "Windows ancestor selection ignores case and separator differences");
}

foreach (var mode in new[] { ExplorerPickerMode.OpenFile, ExplorerPickerMode.SelectFolder, ExplorerPickerMode.SaveFile })
{
    using var returning = new ExplorerViewModel(DispatchProxy.Create<IExplorerClient, ExplorerFake>(),
        new(Mode: mode, DefaultFileName: mode == ExplorerPickerMode.SaveFile ? "draft.txt" : null),
        _ => throw new Exception("Unexpected picker confirmation"));
    FileSystemEntryDto? anchor = null;
    returning.RevealViewportAnchor = row => anchor = row;
    await returning.NavigateToAsync("/a/folder/child");
    await returning.NavigateToAsync("/a");
    Check(anchor?.Path == "/a/folder" && !returning.HasSelection &&
        (mode != ExplorerPickerMode.SaveFile || returning.PickerEntryName == "draft.txt"),
        $"{mode} reveals a direct ancestor without changing the pending target");
    anchor = null;
    await returning.NavigateToAsync("/a/folder-old");
    await returning.GoUpCommand.ExecuteAsync(null);
    Check(anchor is null && !returning.HasSelection, $"{mode} ignores a similarly named folder");
}

var mutationClient = DispatchProxy.Create<IExplorerClient, ExplorerFake>();
var mutationFake = (ExplorerFake)(object)mutationClient;
using (var changes = new ExplorerViewModel(mutationClient))
{
    await changes.NavigateToAsync("/slow");
    FileSystemEntryDto? revealed = null;
    changes.RevealViewportAnchor = row => revealed = row;
    changes.RequestTextInputAsync = (_, _, _, _, _) => Task.FromResult<string?>("new-folder");
    var original = ExplorerFake.Directory("/slow");
    mutationFake.Pending = new();
    mutationFake.Pending.SetResult(original with { Directories = [.. original.Directories,
        original.Directories[0] with { Name = "new-folder", Path = "/slow/new-folder" }] });
    await changes.NewFolderCommand.ExecuteAsync(null);
    Check(revealed?.Path == "/slow/new-folder" && changes.SelectedEntry == revealed &&
        changes.StatusText.ToString() == "explorer.status.folder_created: new-folder",
        "Creating a folder selects and reveals its fresh row");
    revealed = null;
    changes.CaptureViewportAnchor = () => changes.Entries.Last();
    changes.SearchText = "note";
    changes.SelectedEntry = changes.Entries.Single();
    await changes.RenameCommand.ExecuteAsync(null);
    changes.RenameDraft = "final.txt";
    mutationFake.Pending = new();
    mutationFake.Pending.SetResult(original with { Files = [original.Files[0] with { Name = "final.txt", Path = "/slow/final.txt" }] });
    Check(await changes.CommitRenameAsync() && changes.SearchText == "note" && !changes.HasSelection &&
        revealed is null && changes.StatusText.ToString() == "explorer.status.result_hidden: final.txt",
        "Renaming outside the visible filter reports the target without changing the filter");
    changes.SearchText = "";
    Check(revealed?.Path == "/slow/final.txt" && !changes.HasSelection &&
        changes.StatusText.ToString() == "explorer.status.renamed: final.txt",
        "Clearing the filter reveals the renamed item ahead of the previous reading position without selecting it");
    changes.CaptureViewportAnchor = null;
    revealed = null;
    changes.SearchText = "final";
    changes.SearchText = "";
    Check(revealed is null, "A revealed rename does not hijack later filter changes");
    changes.SelectedEntry = changes.Entries.Single(row => row.Name == "final.txt");
    await changes.RenameCommand.ExecuteAsync(null);
    changes.RenameDraft = "note.txt";
    mutationFake.Pending = new();
    mutationFake.Pending.SetResult(original);
    Check(await changes.CommitRenameAsync() && revealed?.Path == "/slow/note.txt" &&
        changes.SelectedEntry == revealed && changes.StatusText.ToString() == "explorer.status.renamed: note.txt",
        "A visible rename reveals the refreshed entry and retains success feedback");
    revealed = null;
    changes.SearchText = "note";
    mutationFake.Pending = new();
    mutationFake.Pending.SetResult(original with { Directories = [.. original.Directories,
        original.Directories[0] with { Name = "new-folder", Path = "/slow/new-folder" }] });
    await changes.NewFolderCommand.ExecuteAsync(null);
    changes.SelectedEntry = changes.Entries.Single();
    changes.SearchText = "";
    Check(revealed is null, "Choosing another file cancels the hidden folder reveal");
    changes.RequestTextInputAsync = (_, _, _, _, _) => Task.FromResult<string?>(".private");
    mutationFake.Pending = new();
    mutationFake.Pending.SetResult(original with { Directories = [original.Directories[0] with
        { Name = ".private", Path = "/slow/.private", IsHidden = true }] });
    await changes.NewFolderCommand.ExecuteAsync(null);
    Check(revealed is null, "Creating a hidden folder does not turn on hidden files");
    changes.ShowHiddenFiles = true;
    Check(revealed?.Path == "/slow/.private" && !changes.HasSelection,
        "Showing hidden files reveals the newly created directory without selecting it");
    revealed = null;
    mutationFake.AccessDenied = "/slow";
    await changes.NewFolderCommand.ExecuteAsync(null);
    Check(revealed is null && changes.StatusText.ToString() == "explorer.status.directory_denied",
        "A failed listing after creation keeps the directory error instead of claiming a visible result");
}

var client = DispatchProxy.Create<IExplorerClient, ExplorerFake>();
var fake = (ExplorerFake)(object)client;
var vm = new ExplorerViewModel(client);
fake.FailSpecialLocations = true;
await vm.LoadRootAsync();
Check(vm.Nodes.Single(node => node.IsComputer).Children.Single().Path == "/",
    "A failed special-location request still leaves Computer and its drive available");
fake.FailSpecialLocations = false;
await vm.NavigateToAsync("/a");
Check(vm.AddressbarPath == "/a" && vm.Entries.Count == 2, "Navigation commits loaded directory and hides hidden files");
Check(vm.Entries[0].Type == FileSystemEntryType.Directory, "Folders appear before files");
vm.AddressInput = "/unsubmitted";
Check(vm.AddressbarPath == "/a", "Address editing cannot change file operation destination");
vm.CancelAddressEdit();
Check(vm.AddressInput == "/a", "Escape restores committed address");
await vm.NavigateToAsync("/denied");
Check(vm.AddressbarPath == "/a" && vm.Entries.Count == 2 && !vm.CanGoBack, "Failed navigation preserves listing and history");
await vm.NavigateToAsync("/a");
Check(!vm.CanGoBack, "Repeated location does not duplicate history");
await vm.NavigateToAsync("/b");
fake.Denied = "/a";
await vm.GoBackCommand.ExecuteAsync(null);
Check(vm.AddressbarPath == "/b" && vm.CanGoBack && !vm.CanGoForward, "Failed Back does not move history cursor");
fake.Denied = null;
await vm.GoBackCommand.ExecuteAsync(null);
Check(vm.AddressbarPath == "/a" && vm.CanGoForward, "Back navigates to previous committed folder");
await vm.NavigateToAsync("/c");
Check(!vm.CanGoForward, "New navigation truncates forward history");
vm.ShowHiddenFiles = true;
Check(vm.Entries.Count == 3, "Hidden toggle reveals cached hidden files");
vm.SelectedEntry = vm.Entries.Last();
vm.UpdatePickerSelection([vm.SelectedEntry]);
vm.SearchText = "NOTE";
Check(vm.Entries.Count == 1 && vm.Entries[0].Name == "note.txt" && !vm.HasSelection, "Filtering is case-insensitive and clears stale selection");
await vm.RefreshCommand.ExecuteAsync(null);
Check(vm.SearchText == "NOTE" && vm.Entries.Count == 1, "Refresh preserves current filter");
await vm.NavigateToAsync("/d");
Check(vm.SearchText == "", "Changing location clears filter");
fake.Pending = new TaskCompletionSource<DirectoryDto>();
var loading = vm.NavigateToAsync("/slow");
await vm.NavigateToAsync("/ignored");
Check(vm.IsBusy && vm.AddressbarPath == "/d", "Overlapping navigation cannot replace committed state");
fake.Pending.SetResult(ExplorerFake.Directory("/slow"));
await loading;
Check(!vm.IsBusy && vm.AddressbarPath == "/slow", "Loading ends after successful commit");
var elevationRequests = 0;
fake.ProtectedDirectory = "/protected";
vm.RequestFileElevationAsync = (path, capability) =>
{
    elevationRequests++;
    fake.ElevatedDirectory = path;
    return Task.FromResult(capability == FileElevationCapability.Read);
};
await vm.NavigateToAsync("/protected");
Check(elevationRequests == 1 && vm.AddressbarPath == "/protected", "Protected directory navigation prompts once and retries after elevation");
vm.RequestFileElevationAsync = null;
fake.ProtectedDirectory = null;
await vm.NavigateToAsync("/slow");
vm.SelectedEntry = vm.Entries.First(e => e.Type == FileSystemEntryType.Directory);
await vm.OpenCommand.ExecuteAsync(null);
Check(vm.AddressbarPath == "/slow/folder", "Context Open enters directories");
using (var protectedPicker = new ExplorerViewModel(client, new(Mode: ExplorerPickerMode.SelectFolder), _ => { }))
{
    await protectedPicker.NavigateToAsync("/first");
    await protectedPicker.NavigateToAsync("/second");
    var prompts = 0;
    fake.ProtectedDirectory = "/first";
    protectedPicker.RequestFileElevationAsync = (_, _) => { prompts++; return Task.FromResult(false); };
    await protectedPicker.GoBackCommand.ExecuteAsync(null);
    Check(prompts == 1 && protectedPicker.AddressbarPath == "/second" && protectedPicker.CanGoBack &&
        !protectedPicker.CanGoForward && !protectedPicker.IsBusy, "Cancelled history authorization keeps the current folder and history");
    protectedPicker.RequestFileElevationAsync = (path, _) =>
    {
        prompts++;
        fake.ElevatedDirectory = path;
        return Task.FromResult(true);
    };
    await protectedPicker.GoBackCommand.ExecuteAsync(null);
    Check(prompts == 2 && protectedPicker.AddressbarPath == "/first", "Back retries a protected folder after authorization");
    fake.ProtectedDirectory = "/second";
    await protectedPicker.GoForwardCommand.ExecuteAsync(null);
    Check(prompts == 3 && protectedPicker.AddressbarPath == "/second", "Forward retries a protected folder after authorization");
    fake.ElevatedDirectory = null;
    using (var filterPicker = new ExplorerViewModel(client, new(Filters: [new("Text", ["*.txt"]), new("Images", ["*.png"])]), _ => { }))
    {
        await filterPicker.NavigateToAsync("/filtered");
        fake.Denied = "/filtered";
        filterPicker.SelectedFilter = filterPicker.Filters[1];
        Check(filterPicker.Entries.Single().Name == "folder" && !filterPicker.CanConfirmPicker,
            "A failed type refresh retains folders without showing files from the previous type");
        fake.Denied = null;
        filterPicker.SelectedFilter = filterPicker.Filters[0];
        Check(filterPicker.Entries.Any(entry => entry.Name == "note.txt"), "Returning to Text restores matching files");
        fake.ProtectedDirectory = "/filtered";
        filterPicker.RequestFileElevationAsync = protectedPicker.RequestFileElevationAsync;
        filterPicker.SelectedFilter = filterPicker.Filters[1];
        Check(prompts == 3 && !filterPicker.IsBusy && filterPicker.Entries.Count == 0 && !filterPicker.CanConfirmPicker,
            "Automatic refresh after changing file type does not prompt for authorization");
        fake.ProtectedDirectory = "/second";
    }
    protectedPicker.RequestFileElevationAsync = (_, _) => { prompts++; return Task.FromResult(true); };
    await protectedPicker.RefreshCommand.ExecuteAsync(null);
    Check(prompts == 4 && !protectedPicker.IsBusy && !protectedPicker.CanConfirmPicker,
        "Refresh stops after one unsuccessful authorization retry and blocks stale selection");
    var grant = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    protectedPicker.RequestFileElevationAsync = (_, _) => grant.Task;
    var refresh = protectedPicker.RefreshCommand.ExecuteAsync(null);
    Check(protectedPicker.IsBusy && !protectedPicker.CanConfirmPicker, "Authorization keeps picker busy");
    protectedPicker.InvalidateFileListCache();
    fake.ElevatedDirectory = "/second";
    grant.SetResult(true);
    await refresh;
    Check(!protectedPicker.IsBusy && !protectedPicker.CanConfirmPicker && protectedPicker.Entries.Count == 0,
        "Invalidation during authorization prevents a late retry");
    fake.ProtectedDirectory = fake.ElevatedDirectory = null;
}
var folderPicker = new ExplorerViewModel(client, new(Mode: ExplorerPickerMode.SelectFolder), _ => { });
await folderPicker.NavigateToAsync("/a");
Check(folderPicker.Entries.All(e => e.Type != FileSystemEntryType.File), "Folder picker still excludes files");
var picker = new ExplorerViewModel(client, new(Filters: [new("Text", ["*.txt"])]), _ => { });
await picker.NavigateToAsync("/a");
Check(picker.Entries.Count == 2, "File picker retains folders and matching files");
picker.SelectedEntry = picker.Entries.Single(e => e.Type == FileSystemEntryType.File);
picker.SearchText = "missing";
Check(!picker.CanConfirmPicker && picker.PickerEntryName == "", "Filtering clears picker filename and confirmation");
var savePicker = new ExplorerViewModel(client, new(Mode: ExplorerPickerMode.SaveFile, DefaultFileName: "draft.txt"), _ => { });
await savePicker.NavigateToAsync("/a");
savePicker.SearchText = "missing";
Check(savePicker.PickerEntryName == "draft.txt" && savePicker.CanConfirmPicker, "Save picker keeps explicitly entered filename");
foreach (var mode in new[] { ExplorerPickerMode.SaveFile, ExplorerPickerMode.SelectFolder, ExplorerPickerMode.OpenFile })
{
    string? resultPath = null;
    using var guarded = new ExplorerViewModel(client, new(Mode: mode, DefaultFileName: "draft.txt"),
        paths => resultPath = paths.Single());
    await guarded.NavigateToAsync("/a");
    if (mode == ExplorerPickerMode.OpenFile) guarded.SelectedEntry = guarded.Entries.First(e => e.Type == FileSystemEntryType.File);
    Check(guarded.ConfirmPickerCommand.CanExecute(null), $"{mode} accepts a loaded directory");
    fake.Denied = "/a";
    await guarded.RefreshCommand.ExecuteAsync(null);
    fake.Denied = null;
    Check(!guarded.CanConfirmPicker && !guarded.ConfirmPickerCommand.CanExecute(null),
        $"{mode} cannot confirm a stale directory after a failed refresh");
    await guarded.ConfirmPickerCommand.ExecuteAsync(null);
    Check(resultPath is null, $"{mode} direct confirmation cannot return a stale path");
    fake.AccessDenied = "/a";
    await guarded.RefreshCommand.ExecuteAsync(null);
    fake.AccessDenied = null;
    Check(guarded.Entries.Count == 0 && !guarded.CanConfirmPicker, $"{mode} blocks access after permission withdrawal");
    await guarded.RefreshCommand.ExecuteAsync(null);
    if (mode == ExplorerPickerMode.OpenFile) guarded.SelectedEntry = guarded.Entries.First(e => e.Type == FileSystemEntryType.File);
    Check(guarded.CanConfirmPicker && (mode != ExplorerPickerMode.SaveFile || guarded.PickerEntryName == "draft.txt"),
        $"{mode} retry restores confirmation without losing a save draft");
}
using (var scopedPicker = new ExplorerViewModel(client, new(Mode: ExplorerPickerMode.SelectFolder),
    _ => throw new Exception("Expired directory returned")))
{
    var pickerScope = "one";
    scopedPicker.FileListCacheScope = () => pickerScope;
    await scopedPicker.NavigateToAsync("/a");
    pickerScope = "two";
    Check(!scopedPicker.CanConfirmPicker, "A changed picker session cannot confirm the previous folder");
    await scopedPicker.ConfirmPickerCommand.ExecuteAsync(null);
    fake.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
    var read = scopedPicker.NavigateToAsync("/slow");
    scopedPicker.InvalidateFileListCache();
    fake.Pending.SetResult(ExplorerFake.Directory("/slow"));
    await read;
    fake.Pending = null;
    Check(!scopedPicker.CanConfirmPicker && scopedPicker.Entries.Count == 0,
        "A late read cannot repopulate an invalidated picker");
}
Check(ExplorerPath.Combine("C:/Users/Alice", "New folder") == @"C:\Users\Alice\New folder", "Remote Windows combine is independent of client OS");
Check(ExplorerPath.Combine(@"/data/back\slash", @"child\name") == @"/data/back\slash/child\name", "POSIX backslash names survive combining");
Check(ExplorerPath.Equal(@"C:\USERS\Alice\", "c:/users/alice"), "Windows comparison accepts case and separator variants");
Check(!ExplorerPath.Equal("/Data/a", "/data/a"), "POSIX comparison remains case-sensitive");
Check(!ExplorerPath.IsAncestorOrEqual("/data/a", @"/data/a\b"), "POSIX backslash is not an ancestor separator");
Check(ExplorerPath.IsAncestorOrEqual(@"C:\Users", @"c:\users\alice"), "Windows descendant comparison is case-insensitive");
Check(!ExplorerPath.IsAncestorOrEqual("/data/a", "/data/abc"), "Prefix sibling is not a descendant");
Check(ExplorerPath.IsAncestorOrEqual("/", "/data"), "POSIX root ancestor");
Check(!ExplorerPath.IsValidName("../escape", "/data") && !ExplorerPath.IsValidName("NUL.txt", @"C:\data"), "Reject escaping and Windows reserved leaf names");
Check(ExplorerPath.IsValidName(@"back\slash", "/data") && !ExplorerPath.IsValidName(@"back\slash", @"C:\data"), "Filename validation follows remote path flavor");
Check(ExplorerPath.Resolve(@"C:\data", "sub/note.txt") == @"C:\data\sub\note.txt", "Picker relative subpaths use remote separators");
Check(FileName.CompareNaturally("file2.txt", "file10.txt") < 0, "Natural numeric filename order");
Check(FileName.CompareNaturally("file999999999999999999999999", "file1000000000000000000000000") < 0, "Numeric comparison cannot overflow");
var sortEntries = new[]
{
    new FileSystemEntryDto("/sort/file10.txt", "file10.txt", 10, FileSystemEntryType.File, null, DateTimeOffset.UnixEpoch, null, false, false, null),
    new FileSystemEntryDto("/sort/file2.txt", "file2.txt", 2, FileSystemEntryType.File, null, DateTimeOffset.UnixEpoch.AddDays(1), null, false, false, null),
    new FileSystemEntryDto("/sort/z", "z", null, FileSystemEntryType.Directory, null, null, null, false, false, null),
};
foreach (var field in Enum.GetValues<ExplorerSortField>())
{
    foreach (var descending in new[] { false, true })
        Check(sortEntries.OrderBy(e => e, new ExplorerEntryComparer(field, descending)).First().Type == FileSystemEntryType.Directory,
            $"Folders remain first for {field}, descending={descending}");
}
vm.Entries.Clear();
foreach (var entry in sortEntries) vm.Entries.Add(entry);
vm.SelectedEntry = sortEntries[0];
vm.UpdatePickerSelection([sortEntries[0], sortEntries[1]]);
vm.SortField = ExplorerSortField.Size;
Check(vm.Entries[1].Size == 2 && vm.SelectedEntries.Count == 2 && vm.SelectedEntry == sortEntries[0], "Sorting preserves selected entries");
vm.SortBy(ExplorerSortField.Size);
Check(vm.SortDescending && vm.Entries[1].Size == 10, "Clicking same header reverses value order");
vm.SortBy(ExplorerSortField.Name);
Check(!vm.SortDescending && vm.Entries[1].Name == "file2.txt", "New sort column starts ascending with natural order");
vm.SortByCommand.Execute(ExplorerSortField.Modified);
Check(vm.SortField == ExplorerSortField.Modified && vm.Entries[1].Modified < vm.Entries[2].Modified,
    "Header sort command selects the requested field and reorders entries");
vm.SortBy(ExplorerSortField.Name);
ExplorerViewPreferences? savedView = null;
vm.SaveViewPreferencesAsync = preferences => { savedView = preferences; return Task.CompletedTask; };
vm.IsCompactView = true;
vm.ViewModeIndex = (int)ExplorerViewMode.LargeIcons;
await vm.SaveDefaultViewCommand.ExecuteAsync(null);
Check(savedView is { IsCompactView: true, SortField: ExplorerSortField.Name }, "Default view command captures current preferences");
var restored = new ExplorerViewModel(client);
restored.ApplyViewPreferences(savedView!);
Check(restored.ViewMode == ExplorerViewMode.LargeIcons && restored.IsCompactView && restored.SortField == ExplorerSortField.Name, "Saved view restores on a new view model");
restored.ApplyViewPreferences(new((ExplorerSortField)999));
Check(restored.SortField == ExplorerSortField.Name, "Unknown persisted sort field falls back to Name");
vm.SaveViewPreferencesAsync = _ => throw new IOException("Conflict");
await vm.SaveDefaultViewCommand.ExecuteAsync(null);
Check(vm.StatusText.ToString().Contains("view_save_failed"), "Preference save failure is visible");

await vm.NavigateToAsync(@"C:\data");
vm.RequestTextInputAsync = (_, _, _, _, validate) =>
{
    Check(validate is not null && validate("CON") is not null && validate("a/b") is not null && validate("New folder") is null,
        "New folder dialog validates Windows reserved names and path separators inline");
    return Task.FromResult<string?>("New folder");
};
await vm.NewFolderCommand.ExecuteAsync(null);
Check(fake.CreatedPath == @"C:\data\New folder", "New folder API receives a Windows path on any client OS");
vm.RequestTextInputAsync = (_, _, _, _, _) => Task.FromResult<string?>("../escape");
fake.CreatedPath = null;
await vm.NewFolderCommand.ExecuteAsync(null);
Check(fake.CreatedPath is null, "New folder rejects path traversal before calling API");
vm.RequestTextInputAsync = async (_, _, _, _, _) =>
{
    await vm.NavigateToAsync("/a");
    return "wrong-target";
};
await vm.NewFolderCommand.ExecuteAsync(null);
Check(fake.CreatedPath is null, "Navigation while prompting cannot create a folder at the new location");
vm.RequestTextInputAsync = (_, _, _, _, validate) =>
{
    Check(validate is not null && validate("a:b") is null && validate("../a") is not null,
        "New folder dialog accepts POSIX colons and rejects traversal");
    return Task.FromResult<string?>(null);
};
await vm.NewFolderCommand.ExecuteAsync(null);
await vm.NavigateToAsync("/a");
var renameEntry = vm.Entries.Single(e => e.Name == "note.txt");
vm.SelectedEntry = renameEntry;
vm.UpdatePickerSelection([renameEntry]);
vm.CutCommand.Execute(null);
FileSystemEntryDto? renameFocus = null;
vm.RequestRenameFocus = entry => renameFocus = entry;
await vm.RenameCommand.ExecuteAsync(null);
Check(ReferenceEquals(vm.EditingEntry, renameEntry) && ReferenceEquals(renameFocus, renameEntry)
    && vm.RenameDraft == "note.txt", "Rename command starts inline editing and requests focus");
Check(await vm.CanCloseWindowAsync() && vm.EditingEntry is null, "Unchanged inline rename needs no prompt");
await vm.RenameCommand.ExecuteAsync(null);
vm.RenameDraft = "draft.txt";
renameFocus = null;
var discardRename = new TaskCompletionSource<bool>();
vm.RequestConfirmAsync = (_, _, _) => discardRename.Task;
var closeRename = vm.CanCloseWindowAsync();
Check(!closeRename.IsCompleted && !await vm.CommitRenameAsync() && !await vm.CanCloseWindowAsync()
    && fake.RenamedSource is null, "Closing cannot implicitly submit a rename or open a second prompt");
discardRename.SetResult(false);
Check(!await closeRename && vm.RenameDraft == "draft.txt" && renameFocus == renameEntry && !vm.IsRenameBusy,
    "Cancelling close restores the draft and editor focus");
vm.RequestConfirmAsync = (_, _, _) => Task.FromResult(true);
Check(await vm.CanCloseWindowAsync() && vm.EditingEntry is null && fake.RenamedSource is null,
    "Discarding an inline rename closes without a file request");
await vm.RenameCommand.ExecuteAsync(null);
vm.RenameDraft = "../escape";
Check(!await vm.CommitRenameAsync() && ReferenceEquals(vm.EditingEntry, renameEntry) && fake.RenamedSource is null,
    "Invalid inline rename remains editable and makes no request");
vm.CancelRename();
Check(vm.EditingEntry is null && fake.RenamedSource is null, "Escape-style rename cancellation makes no request");
await vm.RenameCommand.ExecuteAsync(null);
vm.RenameDraft = "report.txt";
Check(await vm.CommitRenameAsync() && vm.EditingEntry is null && fake.RenamedSource == "/a/note.txt"
    && fake.RenamedName == "report.txt" && vm.CutEntryPaths.SequenceEqual(["/a/report.txt"]),
    "Inline rename commits through the existing file API and updates a pending cut");
await vm.NavigateToAsync("/a");
renameEntry = vm.Entries.Single(e => e.Name == "note.txt");
vm.SelectedEntry = renameEntry;
vm.UpdatePickerSelection([renameEntry]);
await vm.RenameCommand.ExecuteAsync(null);
vm.RenameDraft = "pending.txt";
fake.PendingRename = new TaskCompletionSource<FileSystemEntryDto>(TaskCreationOptions.RunContinuationsAsynchronously);
var pendingRenameCommit = vm.CommitRenameAsync();
Check(vm.IsRenameBusy && !await vm.CanCloseWindowAsync() && !await vm.CommitRenameAsync(),
    "Inline rename exposes an in-progress commit so losing focus cannot start or reclaim a second edit");
fake.PendingRename.SetResult(renameEntry with { Path = "/a/pending.txt", Name = "pending.txt" });
Check(await pendingRenameCommit && !vm.IsRenameBusy && vm.EditingEntry is null,
    "Inline rename clears its in-progress state after the request completes");
fake.PendingRename = null;
var windowsEntry = sortEntries[2] with { Path = @"C:\data\folder", Name = "folder" };
Check(!vm.CanMoveEntryToDirectory(windowsEntry, @"c:\DATA\FOLDER\child"), "Drag validation rejects case-varied Windows descendants");
vm.SelectedEntry = windowsEntry;
vm.UpdatePickerSelection([windowsEntry]);
vm.RequestDeleteConfirmationAsync = _ => Task.FromResult(true);
string? elevatedDirectory = null;
fake.RequireElevation = true;
vm.RequestFileOperationElevationAsync = (paths, _) => { elevatedDirectory = paths.Single(); return Task.FromResult(true); };
await vm.DeleteCommand.ExecuteAsync(null);
Check(elevatedDirectory == @"C:\data", "Delete elevation uses remote parent directory");
var windowsPicker = new ExplorerViewModel(client, new(Filters: [new("Uppercase", ["*.TXT"])]), _ => { });
await windowsPicker.NavigateToAsync(@"C:\data");
Check(windowsPicker.Entries.Any(e => e.Name == "note.txt"), "Windows picker filters use remote case-insensitive matching");
await windowsPicker.NavigateToAsync("/data");
Check(windowsPicker.Entries.All(e => e.Type != FileSystemEntryType.File), "POSIX picker filters use remote case-sensitive matching");
Check(ExplorerPath.Resolve(@"C:\data\child", @"\root") == @"C:\root", "Windows root-relative picker path");
await vm.NavigateToAsync(@"C:\data");
await vm.AddressbarGoAsync("sub/folder");
Check(vm.AddressbarPath == @"C:\data\sub\folder", "Relative address resolves against current remote directory");
await vm.AddressbarGoAsync("D:");
Check(vm.AddressbarPath == @"D:\", "Bare drive in address bar navigates to drive root");
var cachedClient = DispatchProxy.Create<IExplorerClient, ExplorerFake>();
var cacheFake = (ExplorerFake)(object)cachedClient;
using (var cachedView = new ExplorerViewModel(cachedClient))
{
    Check(!cachedView.FileListCacheEnabled, "Directory snapshots default to disabled");
    cachedView.FileListCacheEnabled = true;
    await cachedView.NavigateToAsync("/slow");
    await cachedView.NavigateToAsync("/other");
    cacheFake.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
    var cachedNavigation = cachedView.NavigateToAsync("/slow");
    Check(cachedNavigation.IsCompleted && cachedView.IsShowingCachedFiles && !cachedView.IsBusy
        && cachedView.AddressbarPath == "/slow", "Cached directory appears without waiting for the slow server");
    var revalidation = (Task)typeof(ExplorerViewModel).GetField("_cacheRefreshTask", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(cachedView)!;
    cacheFake.Denied = "/other";
    await cachedView.NavigateToAsync("/other");
    cacheFake.Pending.SetResult(ExplorerFake.Directory("/slow"));
    await revalidation;
    Check(cachedView.AddressbarPath == "/other", "Late cached-directory refresh cannot replace newer navigation");
    Check(cachedView.IsShowingCachedFiles, "Failed revalidation leaves the cached listing visible");
    await cachedView.RefreshCommand.ExecuteAsync(null);
    Check(cachedView.IsShowingCachedFiles && cachedView.Entries.Count > 0 &&
        cachedView.StatusText.ToString().Contains("cache.refresh_failed") && !cachedView.StatusText.ToString().Contains("Denied"),
        "A failed forced refresh keeps the cache marker and reports stale data without raw errors");
    cacheFake.Denied = null;
    var reads = cacheFake.DirectoryReads;
    await cachedView.RefreshCommand.ExecuteAsync(null);
    Check(cacheFake.DirectoryReads > reads && !cachedView.IsShowingCachedFiles, "Explicit refresh bypasses and invalidates snapshots");
    cacheFake.AccessDenied = "/other";
    await cachedView.RefreshCommand.ExecuteAsync(null);
    Check(!cachedView.IsShowingCachedFiles && cachedView.Entries.Count == 0 &&
        cachedView.StatusText.ToString().Contains("directory_denied"), "Revoked access clears the visible directory");
    cacheFake.AccessDenied = null;
    cachedView.FileListCacheEnabled = false;
    reads = cacheFake.DirectoryReads;
    await cachedView.NavigateToAsync("/other");
    Check(cacheFake.DirectoryReads > reads, "Disabling snapshots restores server reads");
}
var scopeIdentity = "first-session";
cacheFake.Pending = null;
using (var scopedView = new ExplorerViewModel(cachedClient) { FileListCacheEnabled = true, FileListCacheScope = () => scopeIdentity })
{
    await scopedView.NavigateToAsync("/slow");
    scopeIdentity = "second-session";
    cacheFake.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
    var newSessionRead = scopedView.NavigateToAsync("/slow");
    Check(!newSessionRead.IsCompleted && !scopedView.IsShowingCachedFiles && scopedView.Entries.Count == 0,
        "A new authenticated session cannot reuse an earlier user's directory snapshot");
    cacheFake.Pending.SetResult(ExplorerFake.Directory("/slow"));
    await newSessionRead;
}
var bounded = new DirectoryListingCache<int>();
for (var index = 0; index < 65; index++) bounded.Put("/" + index, index, 1);
Check(!bounded.TryGet("/0", out _) && bounded.TryGet("/64", out _), "Directory snapshots evict least-recently-used folders at their bound");
bounded.Put("/oversize", 0, 50001);
Check(!bounded.TryGet("/oversize", out _), "Oversized directory snapshots are not retained");

var snapshotTime = DateTimeOffset.UtcNow;
var expiring = new DirectoryListingCache<int>(() => snapshotTime);
expiring.Put("/ttl", 1, 1);
snapshotTime += TimeSpan.FromMinutes(4);
Check(expiring.TryGet("/ttl", out _), "Directory snapshot is available before its expiry");
snapshotTime += TimeSpan.FromMinutes(1);
Check(!expiring.TryGet("/ttl", out _), "Reading a snapshot does not extend its five-minute expiry");

await ExplorerBatchChecks.RunAsync(Check);
await ExplorerOperationCenterChecks.RunAsync(Check);
await ArchiveCommandChecks.RunAsync(Check);
await LargeUploadChecks.RunAsync(Check);
Console.WriteLine($"{passed} Explorer regression checks passed.");



public class ExplorerFake : DispatchProxy
{
    public DriveDto Drive { get; set; } = new("/", "/", null, null, true, true);
    public int DriveReads { get; private set; }
    public string? HomePath { get; set; }
    public int DirectoryReads { get; private set; }
    public string? Denied { get; set; }
    public string? AccessDenied { get; set; }
    public string? CreatedPath { get; set; }
    public bool RequireElevation { get; set; }
    public string? RenamedSource { get; set; }
    public string? RenamedName { get; set; }
    public string? ProtectedDirectory { get; set; }
    public string? ElevatedDirectory { get; set; }
    public bool FailSpecialLocations { get; set; }
    public TaskCompletionSource<DirectoryDto>? Pending { get; set; }
    public TaskCompletionSource<FileSystemEntryDto>? PendingRename { get; set; }
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name == nameof(IExplorerClient.GetDirectoryAsync))
        {
            DirectoryReads++;
            var path = (string)args![0]!;
            if (path == AccessDenied) return Task.FromException<DirectoryDto>(new UnauthorizedAccessException());
            if (path == "/denied" || path == Denied) return Task.FromException<DirectoryDto>(new IOException("Denied"));
            if (path == ProtectedDirectory && path != ElevatedDirectory)
                return Task.FromException<DirectoryDto>(new RelaxKonOS.Client.Services.Auth.RelaxKonOsAuthException(
                    new RelaxKonOS.Protocol.Common.ProblemDetails("test/elevation-required", "Elevation", 403, "Denied", null)));
            if (path == "/slow" && Pending is not null) return Pending.Task;
            return Task.FromResult(Directory(path));
        }
        if (method.Name == nameof(IExplorerClient.GetDrivesAsync))
        {
            DriveReads++;
            return Task.FromResult<IReadOnlyList<DriveDto>>([Drive]);
        }
        if (method.Name == nameof(IExplorerClient.GetSpecialLocationsAsync))
        {
            if (HomePath is not null)
                return Task.FromResult<IReadOnlyList<SpecialLocationDto>>([new(SpecialFolderKind.Home, "Home", HomePath)]);
            if (FailSpecialLocations)
                return Task.FromException<IReadOnlyList<SpecialLocationDto>>(new UnauthorizedAccessException());
            return Task.FromResult<IReadOnlyList<SpecialLocationDto>>([]);
        }
        if (method.Name == nameof(IExplorerClient.CreateDirectoryAsync))
        {
            CreatedPath = (string)args![0]!;
            return Task.FromResult(new FileSystemEntryDto(CreatedPath, "New folder", null, FileSystemEntryType.Directory, null, null, null, false, false, null));
        }
        if (method.Name == nameof(IExplorerClient.RenameAsync))
        {
            RenamedSource = (string)args![0]!;
            RenamedName = (string)args[1]!;
            if (PendingRename is not null) return PendingRename.Task;
            var renamedPath = ExplorerPath.Combine(ExplorerBreadcrumb.ParentPath(RenamedSource)!, RenamedName);
            return Task.FromResult(new FileSystemEntryDto(renamedPath, RenamedName, 100, FileSystemEntryType.File,
                null, null, null, false, false, null));
        }
        if (method.Name == nameof(IExplorerClient.DeleteAsync))
        {
            if (RequireElevation)
            {
                RequireElevation = false;
                return Task.FromException(new RelaxKonOS.Client.Services.Auth.RelaxKonOsAuthException(
                    new RelaxKonOS.Protocol.Common.ProblemDetails("test/elevation-required", "Elevation", 403, "Denied", null)));
            }
            return Task.CompletedTask;
        }
        throw new NotSupportedException(method.Name);
    }
    public static DirectoryDto Directory(string path) => new(path, path, FileSystemEntryType.Directory,
        [new(path + "/folder", "folder", null, FileSystemEntryType.Directory, null, null, null, false, false, null)],
        [new(path + "/note.txt", "note.txt", ".txt", 100, null, null, null, false, false, "text/plain"),
         new(path + "/.secret", ".secret", null, 20, null, null, null, true, false, "text/plain")], null, null);
}

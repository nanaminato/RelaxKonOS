using RelaxKonOS.App.Registry;
using IServerRegistry = RelaxKonOS.AppSDK.IServerRegistry;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Apps.Registry;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Registry;

internal static class RegistryChecks
{
    public static async Task RunAsync(RelaxKonOS.Client.Services.ShellSettings settings)
    {
        await CheckHostRevocationAsync();
        await CheckEditorRevocationAsync();
        await CheckReadRevocationAsync();
        await PresentationPreferencesChecks.RunAsync();
        await ServerRuntimeClientChecks.RunAsync(settings);
        var client = new FakeRegistryClient();
        var vm = new RegistryViewModel(client);
        await vm.RefreshAsync();
        var server = vm.Keys.Single();
        var hkcu = server.Children.Single(node => node.Kind == RegistryKeyKind.CurrentUser);
        var hku = server.Children.Single(node => node.Kind == RegistryKeyKind.Users);
        Check(hkcu.Name.Contains("nanami"), "HKCU must identify the authenticated remote user.");
        await vm.LoadChildrenAsync(hku);
        var alias = hku.Children.Single(node => node.TargetUserId == client.Owner).Children.Single();
        var own = hkcu.Children.Single();
        var other = hku.Children.Single(node => node.TargetUserId == client.Other).Children.Single();
        Check(own.Address == alias.Address, "HKCU and HKU must share the same canonical address.");
        Check(hku.Children.Single(node => node.TargetUserId == client.Other).Children.Count == 1, "Workspace discovery failed.");

        var slow = new TaskCompletionSource<IReadOnlyList<RegistryEntryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Pending = slow.Task;
        vm.SelectedKey = own;
        client.Pending = null;
        vm.SelectedKey = other;
        await Until(() => vm.Entries.Count == 1 && !vm.IsLoading);
        var status = vm.StatusText.Resolve();
        slow.SetException(new InvalidOperationException("late owner error"));
        await Task.Delay(30);
        Check(vm.StatusText.Resolve() == status && vm.Entries.Single().Source.Address.OwnerUserId == client.Other,
            "A late error overwrote another user's selection.");
        vm.ApplySaved(client.Value(client.Owner, "changed"));
        Check(vm.Entries.Single().DesiredValue == "alice", "A save callback crossed owner boundaries.");

        vm.NavigationPathInput = "HKCU\\Workspace";
        await vm.NavigateCommand.ExecuteAsync(null);
        await Until(() => vm.Entries.Count == 1 && !vm.IsLoading);
        Check(vm.NavigationPathInput == "HKEY_CURRENT_USER\\Workspace", "HKCU input did not normalize.");
        vm.NavigationPathInput = $"HKU\\{client.Other:D}\\Workspace";
        await vm.NavigateCommand.ExecuteAsync(null);
        Check(vm.SelectedKey?.Address == other.Address, "HKU did not resolve the stable user ID.");
        vm.BackCommand.Execute(null);
        Check(vm.SelectedKey?.Address == own.Address && vm.ForwardCommand.CanExecute(null), "Navigation history changed the owner.");
        vm.ForwardCommand.Execute(null);
        Check(vm.SelectedKey?.Address == other.Address, "Forward navigation must preserve the target owner.");
        vm.BackCommand.Execute(null);
        vm.NavigationPathInput = "unfinished";
        vm.CancelAddressEdit();
        Check(vm.NavigationPathInput == @"HKEY_CURRENT_USER\Workspace", "Escape restores the selected path.");
        vm.SelectedEntry = vm.Entries.Single();
        var previous = vm.SelectedEntry;
        await vm.RefreshAsync();
        Check(vm.SelectedEntry?.Source.Name == previous.Source.Name && !ReferenceEquals(vm.SelectedEntry, previous),
            "Refresh selects the new row for the same canonical value.");

        var create = new RegistryValueDialogViewModel(RegistryScope.Workspace, "Workspace", client.ForUser(client.Other), _ => { }, _ => { });
        create.ValueText = "typed";
        create.ValueType = RegistryValueType.Json;
        Check(create.IsRawJson, "A new JSON value starts in an editable text view.");
        create.ValueText = "{";
        create.ValueType = RegistryValueType.String;
        Check(create.ValueText == "typed", "Switching types restores a string draft.");
        create.ValueType = RegistryValueType.Json;
        Check(create.ValueText == "{", "Switching types preserves even incomplete JSON.");
        var entry = client.Value(client.Other, "alice");
        var dialog = new RegistryValueDialogViewModel(RegistryEntryRow.From(entry), client.ForUser(client.Other), _ => { }, _ => { });
        Check(dialog.ValueText == "alice" && !dialog.CanChangeIdentity, "Managed strings should not require JSON quoting.");
        Check(!dialog.HasChanges, "An untouched string has no pending changes.");
        dialog.ValueText = "edited";
        var write = new TaskCompletionSource<RegistryEntryDto>();
        client.PendingWrite = write.Task;
        var saving = dialog.SaveCommand.ExecuteAsync(null);
        Check(dialog.IsSaving && !dialog.CancelCommand.CanExecute(null) && !await dialog.CanCancelAsync(() => Task.FromResult(true)),
            "Writing a registry value locks the editor and window cancellation.");
        write.SetException(new InvalidOperationException("offline"));
        await saving;
        Check(dialog.Error == "offline" && dialog.CanEdit && dialog.ValueText == "edited" && dialog.HasChanges,
            "An unavailable server retains edited text without reporting an invalid value.");
        client.PendingWrite = null;
        await dialog.SaveCommand.ExecuteAsync(null);
        Check(client.SavedOwner == client.Other && client.SavedRequest?.Value.GetString() == "edited", "Dialog lost its fixed owner or string type.");
        dialog.ResetCommand.Execute(null);
        Check(dialog.ValueText == "default", "Restore default must use the schema value.");
        var flag = entry with { ValueType = RegistryValueType.Boolean, DesiredValue = JsonSerializer.SerializeToElement(true) };
        var booleanDialog = new RegistryValueDialogViewModel(RegistryEntryRow.From(flag), client.ForUser(client.Other), _ => { }, _ => { });
        Check(booleanDialog.IsBoolean && booleanDialog.BooleanValue, "Boolean editor did not load its typed value.");
        booleanDialog.BooleanValue = false;
        await booleanDialog.SaveCommand.ExecuteAsync(null);
        Check(client.SavedRequest?.Value.ValueKind == JsonValueKind.False, "Boolean control did not save a Boolean.");

        await CheckPaneStatesAsync(client, vm, own, other);
        await CheckRenameAsync(client, vm, entry);
        await CheckCreateKeyAsync(client);
        await CheckRemovalAsync();
        await CheckEditorsAsync(client);
        await CheckJsonEditorAsync(client);
        CheckSurfaces(client, vm, entry);
        CheckTreeScrollbars(client);
        await CheckListNavigationAsync(client, vm, own);

        Console.WriteLine("PASS: registry aliases, stable-owner navigation, late-error isolation, fixed dialogs and typed default editing.");
        Console.WriteLine("PASS: registry read-outcome states, status bar owner/permission, rename, typed editors and lazy JSON editing/mode switching.");
    }

    /// <summary>A refused read, a transport failure and an empty key must never render as each other.</summary>
    private static async Task CheckPaneStatesAsync(FakeRegistryClient client, RegistryViewModel vm, RegistryKeyNode own, RegistryKeyNode other)
    {
        var emptyText = LocalizedText.Get("registry.status.empty", "No values in this key.");
        client.Failure = new RelaxKonOS.AppSDK.RegistryRequestException(403, "Registry access denied");
        vm.SelectedKey = own;
        vm.SelectedKey = other;
        await Until(() => vm.PaneState == RegistryPaneState.Denied && !vm.IsLoading);
        Check(vm.Entries.Count == 0 && vm.StatusText.Resolve() != emptyText,
            "A refused read was reported as an empty key.");

        client.Failure = new HttpRequestException("connection reset");
        vm.SelectedKey = own;
        await Until(() => vm.PaneState == RegistryPaneState.Disconnected && !vm.IsLoading);
        Check(vm.StatusText.Resolve() != emptyText, "A transport failure was reported as an empty key.");

        client.Failure = null;
        vm.SelectedKey = other;
        await Until(() => vm.PaneState == RegistryPaneState.Ready && !vm.IsLoading);
        Check(vm.Entries.Count == 1 && vm.StatusText.Resolve() == "", "A successful read must leave the pane in a ready state.");
        Check(vm.ShowPermissionNotice && vm.TargetText.Resolve().Contains("alice") && vm.TargetText.Resolve().Contains("nanami"),
            "The status bar must show the signed-in account, the target owner and the permission requirement.");
        Check(vm.ValueCountText.Resolve().Contains("1"), "The status bar must report the value count.");
        vm.SelectedKey = own;
        await Until(() => vm.PaneState == RegistryPaneState.Ready && !vm.IsLoading);
        Check(!vm.ShowPermissionNotice, "The own hive must not demand administrator authorization.");
    }

    private static async Task CheckRemovalAsync()
    {
        var client = new FakeRegistryClient();
        var value = client.Value(client.Owner, "sample");
        client.Values = [value with { Schema = value.Schema with { CanDelete = true } }];
        var model = new RegistryViewModel(client);
        await model.RefreshAsync();
        var root = model.Keys.Single().Children.Single(node => node.Kind == RegistryKeyKind.CurrentUser).Children.Single();
        model.SelectedKey = root;
        await Until(() => model.Entries.Count == 1);
        var row = model.Entries.Single();
        model.SelectedEntry = row;
        model.ConfirmDeleteAsync = (_, message, _) =>
        {
            Check(message.Contains(client.Owner.ToString()) && message.Contains(value.Path) && message.Contains(value.Name),
                "Removal identifies the owner, path and value.");
            return Task.FromResult(false);
        };
        await model.DeleteCommand.ExecuteAsync(null);
        Check(client.Deletes == 0 && model.SelectedEntry == row, "Cancelling keeps the selected value.");
        model.ConfirmDeleteAsync = (_, _, _) => { model.SelectedEntry = null; return Task.FromResult(true); };
        await model.DeleteCommand.ExecuteAsync(null);
        Check(client.Deletes == 0, "A changed selection invalidates confirmation.");
        model.SelectedEntry = row;
        model.ConfirmDeleteAsync = (_, _, _) => Task.FromResult(true);
        await model.DeleteCommand.ExecuteAsync(null);
        Check(client.Deletes == 1 && model.Entries.Count == 0 && model.PaneState == RegistryPaneState.Empty,
            "A confirmed deletion removes exactly one value.");
        var child = new RegistryKeyNode("Example", @"Workspace\Example", RegistryScope.Workspace, root)
        {
            Address = new("server", client.Owner, RegistryScope.Workspace, value.Address.ScopeId, @"Workspace\Example"),
            AllowDelete = true
        };
        root.Children.Add(child);
        model.SelectedKey = child;
        model.ConfirmDeleteAsync = (_, _, _) => Task.FromResult(false);
        await model.DeleteKeyCommand.ExecuteAsync(null);
        Check(client.Deletes == 1 && root.Children.Contains(child), "Cancelling keeps the key.");
        model.ConfirmDeleteAsync = (_, _, _) => Task.FromResult(true);
        await model.DeleteKeyCommand.ExecuteAsync(null);
        model.MoveHistory(-1);
        Check(client.Deletes == 2 && model.SelectedKey != child && !root.Children.Contains(child),
            "History must not reopen a deleted key.");
    }

    private static async Task CheckHostRevocationAsync()
    {
        var client = new FakeRegistryClient();
        var vm = new RegistryViewModel(client);
        var probes = new List<RegistryElevationQuery>();
        client.Probe = query => { probes.Add(query); return Task.FromResult(true); };
        await vm.RefreshAsync();
        await vm.CheckVisibleAccessAsync();
        Check(probes.Count == 0, "A personal tree must not poll host grants.");
        var users = vm.Keys.Single().Children.Single(k => k.Kind == RegistryKeyKind.Users);
        await vm.LoadChildrenAsync(users);
        var other = users.Children.Single(k => k.TargetUserId == client.Other).Children.Single();
        vm.SelectedKey = other;
        await Until(() => vm.Entries.Count == 1 && !vm.IsLoading);
        Check(probes.Last().Users && probes.Last().Owners.SequenceEqual([client.Other]) && !probes.Last().ServerRuntime,
            "A foreign workspace requires both the listing and the specific owner grant.");
        var editor = vm.CaptureEditorAccess();
        var slow = new TaskCompletionSource<IReadOnlyList<RegistryEntryDto>>();
        client.Pending = slow.Task;
        var refresh = vm.RefreshAsync();
        client.Probe = _ => Task.FromResult(false);
        await vm.CheckVisibleAccessAsync();
        Check(vm.Keys.Count == 0 && !editor() && vm.PaneState == RegistryPaneState.Denied,
            "Lost host authority must invalidate cached nodes and editors independently of application permissions.");
        client.Pending = null;
        client.Probe = _ => Task.FromResult(true);
        await vm.RefreshAsync();
        slow.SetResult([client.Value(client.Other, "stale")]);
        await refresh;
        Check(vm.Entries.Count == 0 && vm.SelectedKey?.Kind == RegistryKeyKind.CurrentUser,
            "A delayed foreign response cannot populate the reopened tree.");
        client.Probe = _ => Task.FromException<bool>(new HttpRequestException("offline"));
        await vm.LoadChildrenAsync(vm.Keys.Single().Children.Single(k => k.Kind == RegistryKeyKind.Users));
        Check(vm.Keys.Count == 0 && vm.PaneState == RegistryPaneState.Disconnected,
            "Unavailable authorization evidence must suppress the fresh listing and preserve failure semantics.");
    }

    private static async Task CheckEditorRevocationAsync()
    {
        var connected = true;
        var client = new FakeRegistryClient();
        var vm = new RegistryViewModel(client, connectionCurrent: () => connected);
        await vm.RefreshAsync();
        var pending = new TaskCompletionSource<RegistryKeyDto>();
        client.KeyWrite = pending.Task;
        var dismissed = 0;
        var published = false;
        var editor = new RegistryKeyDialogViewModel(RegistryScope.Workspace, "Workspace", client.ForUser(client.Owner),
            _ => published = true, _ => published = true) { Name = "private" };
        editor.BindAccess(vm.CaptureEditorAccess(), () => dismissed++);
        var save = editor.SaveCommand.ExecuteAsync(null);
        Check(editor.IsSaving, "The first save must reach the registry.");
        connected = false;
        Check(!editor.CheckAccess() && dismissed == 1 && vm.Keys.Count == 0,
            "Connection loss must dismiss a dirty editor even during save.");
        connected = true;
        await vm.RefreshAsync();
        pending.SetResult(new RegistryKeyDto(RegistryScope.Workspace, @"Workspace\private"));
        await save;
        Check(!published && !editor.CanEdit && !editor.CheckAccess() && dismissed == 1,
            "Reconnection cannot revive an expired editor or deliver a stale receipt.");

        var access = vm.CaptureEditorAccess();
        connected = false;
        vm.CheckReadAccess();
        connected = true;
        await vm.RefreshAsync();
        Check(!access(), "A dialog must observe a revoked generation even if its own timer missed the transition.");
    }

    private static async Task CheckReadRevocationAsync()
    {
        var readable = true;
        var permissions = TaskManagerProbe.CreateFor<RelaxKonOS.AppSDK.IAppPermissionScope>((name, args) =>
        {
            var allowed = readable && Equals(args![0], RelaxKonOS.Core.Applications.AppPermissions.ServerRegistryRead);
            var status = allowed ? RelaxKonOS.AppSDK.AppPermissionStatus.Granted : RelaxKonOS.AppSDK.AppPermissionStatus.Undecided;
            return name switch
            {
                "GetStatus" => status,
                "IsGranted" => allowed,
                "RequestAsync" => Task.FromResult(status),
                _ => throw new InvalidOperationException(name)
            };
        });
        var client = new FakeRegistryClient();
        var vm = new RegistryViewModel(client, permissions: permissions);
        await vm.RefreshAsync();
        var root = vm.Keys.Single();
        var users = root.Children.Single(k => k.Kind == RegistryKeyKind.Users);
        vm.SelectedKey = users;
        var own = root.Children.Single(k => k.Kind == RegistryKeyKind.CurrentUser).Children.Single();
        vm.SelectedKey = own;
        vm.SelectedEntry = vm.Entries.Single();
        Check(!await vm.EnsurePermissionAsync(true) && vm.SelectedEntry != null && vm.BackCommand.CanExecute(null),
            "Write denial must preserve readable values.");
        var slow = new TaskCompletionSource<IReadOnlyList<RegistryEntryDto>>();
        client.Pending = slow.Task;
        var other = users.Children.Single(k => k.TargetUserId == client.Other).Children.Single();
        var expansion = vm.LoadChildrenAsync(other);
        readable = false;
        Check(!vm.CheckReadAccess() && vm.SelectedKey is null && vm.SelectedEntry is null &&
            vm.Keys.Count == 0 && vm.Entries.Count == 0 && !vm.BackCommand.CanExecute(null) &&
            vm.NavigationPathInput == "HKEY_USERS", "Read revocation must clear the entire registry view.");
        readable = true;
        client.Pending = null;
        await vm.RefreshAsync();
        slow.SetResult([]);
        await expansion;
        Check(!other.ChildrenLoaded && vm.Keys.Single() != root && vm.SelectedKey?.Parent == vm.Keys.Single(),
            "An old expansion cannot publish after reauthorization.");
    }

    private static async Task CheckCreateKeyAsync(FakeRegistryClient client)
    {
        bool? closed = null;
        RegistryKeyDto? created = null;
        var editor = new RegistryKeyDialogViewModel(RegistryScope.Workspace, "Workspace", client.ForUser(client.Other),
            result => closed = result, key => created = key);
        Check(!editor.SaveCommand.CanExecute(null) && await editor.CanCancelAsync(() => throw new InvalidOperationException()),
            "An untouched editor needs no discard prompt.");
        editor.Name = "My key";
        var pending = new TaskCompletionSource<RegistryKeyDto>();
        client.KeyWrite = pending.Task;
        var save = editor.SaveCommand.ExecuteAsync(null);
        editor.CancelCommand.Execute(null);
        Check(!editor.CanEdit && !editor.SaveCommand.CanExecute(null) && closed is null &&
            !await editor.CanCancelAsync(() => Task.FromResult(true)), "An in-flight create cannot be cancelled or repeated.");
        pending.SetException(new InvalidOperationException("offline"));
        await save;
        Check(editor.Name == "My key" && editor.CanEdit && editor.Error == "offline" && closed is null,
            "A failed write keeps the original target and draft.");
        client.KeyWrite = Task.FromResult(new RegistryKeyDto(RegistryScope.Workspace, @"Workspace\My key"));
        await editor.SaveCommand.ExecuteAsync(null);
        Check(created?.Path == @"Workspace\My key" && client.CreatedPath == created.Path && closed == true,
            "A successful retry creates the key under the original parent.");
    }

    private static async Task CheckRenameAsync(FakeRegistryClient client, RegistryViewModel vm, RegistryEntryDto otherEntry)
    {
        var custom = otherEntry with
        {
            Address = new("server", client.Other, RegistryScope.Workspace, client.OtherWorkspaceId, "Workspace\\Custom"),
            Path = "Workspace\\Custom", Name = "Alpha", OwnerUsername = "alice",
            Schema = otherEntry.Schema with { CanDelete = true, CanRename = true, DefaultValue = null },
        };
        vm.SelectedEntry = RegistryEntryRow.From(custom);
        Check(vm.CanRenameValue && !vm.CanResetValue, "A custom value must expose rename but not restore-default.");
        RegistryEntryRow? requested = null;
        vm.ShowRenameDialogAsync = row => { requested = row; return Task.CompletedTask; };
        await vm.RenameSelectedCommand.ExecuteAsync(null);
        Check(requested?.Source.Name == "Alpha", "F2 rename did not open the fixed-target dialog for the selected value.");

        var rename = new RegistryRenameDialogViewModel(requested!, client.ForUser(client.Other), _ => { }, _ => { });
        Check(rename.TargetLabel == @"server · alice · Workspace\Custom → Alpha" && rename.OwnerId == client.Other.ToString("D"),
            "Rename shows a single scope and retains the fixed owner ID.");
        var anonymous = new RegistryValueDialogViewModel(RegistryEntryRow.From(custom with { OwnerUsername = " " }),
            client.ForUser(client.Other), _ => { }, _ => { });
        Check(anonymous.TargetLabel == $@"server · {client.Other:D} · Workspace\Custom",
            "When the username is unavailable, show the owner ID without empty brackets.");
        Check(!rename.SaveCommand.CanExecute(null), "Unchanged names cannot be submitted.");
        rename.NewName = "wrong/path";
        await rename.SaveCommand.ExecuteAsync(null);
        Check(rename.Error is not null && client.RenameRequest is null, "An invalid name cannot reach the server.");
        rename.NewName = "Beta";
        Check(rename.Error is null && !await rename.CanCancelAsync(() => Task.FromResult(false)), "A corrected name clears the error and keeps its draft.");
        await rename.SaveCommand.ExecuteAsync(null);
        Check(client.RenameRequest is { Name: "Alpha", NewName: "Beta" } && client.RenameOwner == client.Other,
            "The rename dialog did not send the fixed address with the new name.");
        Check(client.RenameRequest is { } sent && sent.Scope == RegistryScope.Workspace && sent.Path == "Workspace\\Custom",
            "The rename lost its key path or scope.");
    }

    private static async Task CheckEditorsAsync(FakeRegistryClient client)
    {
        var listEntry = CustomEntry(client, "visibleAppIds", RegistryValueType.Json, JsonSerializer.SerializeToElement(Array.Empty<string>()),
            RegistryEditorKind.StringList, JsonSerializer.SerializeToElement(Array.Empty<string>()));
        var listDialog = new RegistryValueDialogViewModel(RegistryEntryRow.From(listEntry), client.ForUser(client.Other), _ => { }, _ => { });
        Check(listDialog.IsStringList && !listDialog.IsJson && listDialog.ListItems.Count == 0,
            "An empty string list must use the list editor instead of raw JSON.");
        foreach (var item in new[] { "relaxkonos.terminal", "relaxkonos.browser" })
        {
            listDialog.NewListItem = item;
            listDialog.AddListItemCommand.Execute(null);
        }
        listDialog.RemoveListItemCommand.Execute(listDialog.ListItems[1]);
        listDialog.NewListItem = "relaxkonos.registry";
        Check(listDialog.HasChanges, "The uncommitted final list row is a pending edit.");
        await listDialog.SaveCommand.ExecuteAsync(null);
        Check(client.SavedRequest?.Value.GetArrayLength() == 2 && client.SavedRequest.Value[1].GetString() == "relaxkonos.registry",
            "The list editor must save a real array with the edited rows.");

        var integerEntry = CustomEntry(client, "fontWeight", RegistryValueType.Number, JsonSerializer.SerializeToElement(16),
            RegistryEditorKind.Integer, JsonSerializer.SerializeToElement(16));
        var integerDialog = new RegistryValueDialogViewModel(RegistryEntryRow.From(integerEntry), client.ForUser(client.Other), _ => { }, _ => { });
        Check(integerDialog.IsInteger && !integerDialog.IsNumber, "An integer field must not use the floating-point editor.");
        integerDialog.IsHex = true;
        Check(integerDialog.HexText == "0x10", "The hexadecimal display must render the current value.");
        integerDialog.HexText = "0xFF";
        Check(integerDialog.NumberValue == 255, "Hexadecimal input must update the numeric value.");
        await integerDialog.SaveCommand.ExecuteAsync(null);
        Check(client.SavedRequest?.Value.ValueKind == JsonValueKind.Number && client.SavedRequest.Value.GetInt64() == 255,
            "An integer field must submit a number, never hexadecimal text.");
        integerDialog.IsHex = false;
        integerDialog.NumberValue = 1.5m;
        await integerDialog.SaveCommand.ExecuteAsync(null);
        Check(integerDialog.Error is not null && client.SavedRequest!.Value.GetInt64() == 255,
            "Integer settings must reject fractional input instead of silently truncating it.");

        var colorEntry = CustomEntry(client, "backgroundColor", RegistryValueType.String, JsonSerializer.SerializeToElement("#0C0C0C"),
            RegistryEditorKind.Color, JsonSerializer.SerializeToElement("#0C0C0C"));
        var colorDialog = new RegistryValueDialogViewModel(RegistryEntryRow.From(colorEntry), client.ForUser(client.Other), _ => { }, _ => { });
        Check(colorDialog.IsColor && !colorDialog.IsText && colorDialog.Palette.Count > 0, "A colour field must offer the palette and preview.");
        colorDialog.ValueText = "not-a-colour";
        await colorDialog.SaveCommand.ExecuteAsync(null);
        Check(colorDialog.Error is not null, "An illegal colour must be rejected before the write reaches the server.");
        colorDialog.PickColorCommand.Execute("#3B78FF");
        Check(colorDialog.ValueText == "#3B78FF", "A palette swatch must set a legal colour value.");
        await colorDialog.SaveCommand.ExecuteAsync(null);
        Check(colorDialog.Error is null && client.SavedRequest?.Value.GetString() == "#3B78FF", "A palette colour must save as a string.");
    }

    private static async Task CheckJsonEditorAsync(FakeRegistryClient client)
    {
        var value = JsonSerializer.Deserialize<JsonElement>("""{"nested":{"items":[{"text":"hello","enabled":true},null,1.25]},"untouched":{"large":9007199254740993}}""");
        var entry = CustomEntry(client, "document", RegistryValueType.Json, value, RegistryEditorKind.Json, value);
        var dialog = new RegistryValueDialogViewModel(RegistryEntryRow.From(entry), client.ForUser(client.Other), _ => { }, _ => { });
        dialog.IsRawJson = true;
        Check(!dialog.HasChanges, "Formatting JSON alone must not dirty the document.");
        dialog.ValueText = "{";
        Check(dialog.HasChanges && !await dialog.CanCancelAsync(() => Task.FromResult(false)), "Malformed JSON remains a protected draft.");
        dialog.ResetCommand.Execute(null);
        dialog.IsRawJson = false;
        var root = dialog.JsonRoots.Single();
        var nested = root.Children.Single(node => node.Name == "nested");
        Check(nested.Children.Single().Name == "…", "Nested JSON was eagerly materialized.");
        nested.IsExpanded = true;
        var items = nested.Children.Single();
        items.IsExpanded = true;
        items.Children[0].IsExpanded = true;
        items.Children[0].Children.Single(node => node.Name == "text").ValueText = "quoted \"text\"\n中文";
        var flag = items.Children[0].Children.Single(node => node.Name == "enabled");
        flag.ValueText = "false";
        await dialog.SaveCommand.ExecuteAsync(null);
        var saved = client.SavedRequest!.Value;
        Check(saved.GetProperty("nested").GetProperty("items")[0].GetProperty("text").GetString() == "quoted \"text\"\n中文",
            "Structured strings lost escaping or Unicode.");
        Check(saved.GetProperty("untouched").GetProperty("large").GetInt64() == 9007199254740993,
            "An unopened branch lost numeric precision.");
        Check(saved.GetProperty("nested").GetProperty("items")[1].ValueKind == JsonValueKind.Null && client.SavedRequest.ExpectedRevision == 7,
            "JSON null or versioned save was lost.");
        flag.ValueText = "123";
        dialog.IsRawJson = true;
        Check(!dialog.IsRawJson && dialog.Error is not null, "Invalid property type escaped through mode switching.");
        flag.ValueText = "true";
        dialog.IsRawJson = true;
        Check(dialog.IsRawJson && dialog.ValueText.Contains("9007199254740993"), "Raw mode discarded tree edits.");
        dialog.ValueText = "{broken";
        dialog.IsRawJson = false;
        Check(dialog.IsRawJson && dialog.Error is not null, "Malformed JSON replaced the property tree.");
        dialog.ValueText = "{\"new\": [false, null]}";
        dialog.IsRawJson = false;
        Check(dialog.IsStructuredJson && dialog.JsonRoots.Single().Children.Single().Name == "new", "Raw edits did not rebuild the tree.");
        dialog.ResetCommand.Execute(null);
        Check(dialog.JsonRoots.Single().BuildValue()!.ToJsonString() == value.GetRawText(), "Reset did not rebuild the JSON document.");
    }

    private static void CheckTreeScrollbars(FakeRegistryClient client)
    {
        var vm = new RegistryViewModel(client);
        var root = new RegistryKeyNode("Root", null, null, null, RegistryKeyKind.Root) { IsExpanded = true };
        for (var index = 0; index < 80; index++)
            root.Children.Add(new RegistryKeyNode($"[{index}] A long registry node name that must remain accessible by horizontal scrolling", null, null, root, RegistryKeyKind.Root));
        vm.Keys.Add(root);
        var view = new RegistryView { DataContext = vm };
        var window = new Window { Width = 700, Height = 380, Content = view };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var grid = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(view).OfType<DataGrid>().Single();
        Check(grid.Columns.Select(column => column.Header).SequenceEqual(new[]
        {
            vm.Text.Get("registry.column.name"), vm.Text.Get("registry.column.type"), vm.Text.Get("registry.column.data")
        }), "Packaged Registry column headings must resolve through the workspace model.");
        var tree = view.FindControl<TreeView>("RegistryTree")!;
        var bars = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(tree).OfType<Avalonia.Controls.Primitives.ScrollBar>().ToArray();
        var vertical = bars.Single(bar => bar.Orientation == Avalonia.Layout.Orientation.Vertical);
        var horizontal = bars.Single(bar => bar.Orientation == Avalonia.Layout.Orientation.Horizontal);
        Check(vertical.IsVisible && horizontal.IsVisible, "Overflowing registry trees must retain both scrollbars.");
        Check(vertical.Bounds.Width == 6 && horizontal.Bounds.Height == 6, "Registry scrollbar tracks must be 6px thick.");
        var scroller = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(tree).OfType<ScrollViewer>().First();
        Check(!scroller.AllowAutoHide && scroller.Extent.Width > scroller.Viewport.Width && scroller.Extent.Height > scroller.Viewport.Height,
            "Tree scrollbars must remain visible when overflow exists.");
        scroller.Offset = new Avalonia.Vector(100, 100);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Check(scroller.Offset.X > 0 && scroller.Offset.Y > 0, "Both tree scrolling axes must remain usable.");
        var output = System.IO.Path.Combine(AppContext.BaseDirectory, "layout-qa");
        System.IO.Directory.CreateDirectory(output);
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(700, 380));
        bitmap.Render(window);
        bitmap.Save(System.IO.Path.Combine(output, "registry-scrollbars.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        window.Close();
    }

    private static async Task CheckListNavigationAsync(FakeRegistryClient client, RegistryViewModel vm, RegistryKeyNode own)
    {
        var document = client.Value(client.Owner, "") with
        {
            Name = "windows", ValueType = RegistryValueType.Json, Revision = 23,
            DesiredValue = JsonSerializer.Deserialize<JsonElement>("""[{"key":"relaxkonos.settings:设置","width":1110,"layout":{"panes":[{"name":"左侧","size":240}]}},{"title":"终端","width":900},"bash",null]"""),
            Schema = new("windows", true, false, false, null) { Editor = RegistryEditorKind.Json },
        };
        client.Values = [document];
        vm.SelectedKey = own;
        await vm.RefreshAsync();
        var list = own.Children.Single(node => node.Kind == RegistryKeyKind.Json);
        Check(list.Name.StartsWith("windows · 4") && list.Children.Single().Kind == RegistryKeyKind.Placeholder, "List roots need counts and lazy children.");
        await vm.LoadChildrenAsync(list);
        Check(list.Children.Select(node => node.Name).SequenceEqual(new[] { "[0] 设置", "[1] 终端", "[2] \"bash\"", "[3] null" }), "List labels must combine indexes with readable descriptions.");
        var first = list.Children[0];
        vm.SelectedKey = first;
        await Until(() => vm.PaneState == RegistryPaneState.Ready && vm.Entries.Count == 3);
        Check(!vm.CanCreateKey && !vm.CanDeleteKey && first.Children.Single().Name == "layout", "Virtual nodes must not expose real key mutations.");
        var width = vm.Entries.Single(row => row.Name == "width");
        vm.SelectedEntry = width;
        Check(vm.CanEditValue && !vm.CanDeleteValue && !vm.CanRenameValue && !vm.CanResetValue, "Projected properties must inherit write permission without document-level destructive actions.");
        var dialog = new RegistryValueDialogViewModel(width, client.ForUser(client.Owner), _ => { }, saved => vm.ApplySaved(saved));
        dialog.NumberValue = 1280;
        await dialog.SaveCommand.ExecuteAsync(null);
        var request = client.SavedRequest!;
        Check(dialog.Error is null && request.Name == "windows" && request.Path == "Workspace" && request.ExpectedRevision == 23 && client.SavedOwner == client.Owner,
            "Editing a property must write the original document identity, owner and revision.");
        Check(request.Value[0].GetProperty("width").GetInt32() == 1280 && request.Value[1].GetProperty("width").GetInt32() == 900 && request.Value[3].ValueKind == JsonValueKind.Null,
            "Editing one property must preserve siblings and null items.");
        await Until(() => vm.Entries.Any(row => row.Name == "width" && row.DesiredValue == "1280"));
        own.Parent!.IsExpanded = true;
        own.IsExpanded = true;
        list.IsExpanded = true;
        first.IsExpanded = true;
        var preview = new Window { Width = 1120, Height = 700, Content = new RegistryView { DataContext = vm } };
        preview.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var output = System.IO.Path.Combine(AppContext.BaseDirectory, "layout-qa");
        System.IO.Directory.CreateDirectory(output);
        using (var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(1120, 700)))
        {
            bitmap.Render(preview);
            bitmap.Save(System.IO.Path.Combine(output, "registry-list-tree.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        preview.Close();
        var layout = first.Children.Single();
        await vm.LoadChildrenAsync(layout);
        var panes = layout.Children.Single();
        await vm.LoadChildrenAsync(panes);
        vm.SelectedKey = panes.Children.Single();
        await Until(() => vm.Entries.Any(row => row.Name == "size"));
        var nestedRow = vm.Entries.Single(row => row.Name == "size");
        var nestedRequest = RegistryJsonProjection.Write(nestedRow.Document!, nestedRow.JsonPath, JsonSerializer.SerializeToElement(300));
        Check(nestedRequest.Value[0].GetProperty("layout").GetProperty("panes")[0].GetProperty("size").GetInt32() == 300
            && nestedRequest.Value[0].GetProperty("width").GetInt32() == 1280, "Nested array edits must preserve the rest of the same document.");
        Check(!RegistryJsonProjection.ProjectValue(document with { Schema = document.Schema with { CanWrite = false } }, "width", ["0", "width"]).Schema.CanWrite,
            "JSON properties must preserve the server's read-only capability.");
        Check(vm.NavigationPathInput.EndsWith("\\windows\\[0]\\layout\\panes\\[0]"), "JSON addresses must use indexes rather than display names.");
        vm.NavigationPathInput = "HKCU\\Workspace\\windows\\[2]";
        await vm.NavigateCommand.ExecuteAsync(null);
        await Until(() => vm.Entries.Count == 1 && vm.Entries[0].DesiredValue == "bash");
        Check(vm.Entries[0].JsonPath.SequenceEqual(new[] { "2" }), "Primitive array elements must remain editable by index.");
        client.Values = [document with { DesiredValue = JsonSerializer.Deserialize<JsonElement>("""[{"name":"更新"},1,"zsh"]""") }];
        await vm.RefreshAsync();
        Check(vm.Entries.Single().DesiredValue == "zsh", "Refresh must resolve the selected index against the latest document.");
        await vm.LoadChildrenAsync(list);
        Check(list.Children.Count == 3 && list.Children[0].Name == "[0] 更新", "Refresh must rebuild labels and remove old array elements.");
        client.Values = [document with { DesiredValue = JsonSerializer.Deserialize<JsonElement>("[]") }];
        await vm.RefreshAsync();
        Check(vm.PaneState == RegistryPaneState.Failed && vm.Entries.Count == 0, "A removed index must report a read failure rather than stale data or an empty key.");
        await vm.LoadChildrenAsync(list);
        Check(list.Children.Count == 0, "An empty array must remove stale item nodes.");
        client.Values = null;
        Console.WriteLine("PASS: lazy main-tree list navigation, labels, nested property writes, owner/revision preservation and refresh.");
    }

    private static RegistryEntryDto CustomEntry(FakeRegistryClient client, string name, RegistryValueType type, JsonElement value,
        RegistryEditorKind editor, JsonElement? defaultValue)
    {
        const string path = "Workspace\\Desktop\\desktopDisplay";
        return new RegistryEntryDto(RegistryScope.Workspace, path, name, type, value, 7, RegistryEntryState.Synced,
            DateTimeOffset.UtcNow, null, RegistryApplyMode.Immediate, null, null, null)
        {
            Address = new("server", client.Other, RegistryScope.Workspace, client.OtherWorkspaceId, path),
            Schema = new(name, true, true, false, defaultValue) { Editor = editor },
        };
    }

    /// <summary>
    /// Every redesigned surface must parse and apply its templates: a missing click handler or a
    /// malformed binding is invisible to a view-model-only check.
    /// </summary>
    private static void CheckSurfaces(FakeRegistryClient client, RegistryViewModel vm, RegistryEntryDto entry)
    {
        var owned = client.ForUser(client.Other);
        var stringEntry = entry with { OwnerUsername = "alice", Schema = entry.Schema with { DefaultValue = JsonSerializer.SerializeToElement("default") } };
        var surfaces = new Control[]
        {
            new RegistryView { DataContext = vm },
            new RegistryValueDialogView { DataContext = new RegistryValueDialogViewModel(RegistryEntryRow.From(
                CustomEntry(client, "document", RegistryValueType.Json, JsonSerializer.Deserialize<JsonElement>("""{"appearance":{"fontSize":14,"colors":{"background":"#101828"}},"shells":["pwsh","bash"],"enabled":true}"""),
                    RegistryEditorKind.Json, null)), owned, _ => { }, _ => { }) },
            new RegistryValueDialogView { DataContext = new RegistryValueDialogViewModel(RegistryEntryRow.From(stringEntry), owned, _ => { }, _ => { }) },
            new RegistryValueDialogView { DataContext = new RegistryValueDialogViewModel(RegistryEntryRow.From(
                CustomEntry(client, "visibleAppIds", RegistryValueType.Json, JsonSerializer.SerializeToElement(new[] { "relaxkonos.terminal" }),
                    RegistryEditorKind.StringList, JsonSerializer.SerializeToElement(Array.Empty<string>()))), owned, _ => { }, _ => { }) },
            new RegistryValueDialogView { DataContext = new RegistryValueDialogViewModel(RegistryEntryRow.From(
                CustomEntry(client, "fontWeight", RegistryValueType.Number, JsonSerializer.SerializeToElement(14),
                    RegistryEditorKind.Integer, JsonSerializer.SerializeToElement(14))), owned, _ => { }, _ => { }) },
            new RegistryValueDialogView { DataContext = new RegistryValueDialogViewModel(RegistryEntryRow.From(
                CustomEntry(client, "backgroundColor", RegistryValueType.String, JsonSerializer.SerializeToElement("#0C0C0C"),
                    RegistryEditorKind.Color, JsonSerializer.SerializeToElement("#0C0C0C"))), owned, _ => { }, _ => { }) },
            new RegistryRenameDialogView { DataContext = new RegistryRenameDialogViewModel(RegistryEntryRow.From(
                entry with { OwnerUsername = "alice", Schema = entry.Schema with { CanRename = true } }), owned, _ => { }, _ => { }) },
            new RegistryKeyDialogView { DataContext = new RegistryKeyDialogViewModel(RegistryScope.Workspace, "Workspace", owned, _ => { }, _ => { }) },
        };
        foreach (var surface in surfaces)
        {
            if (surface.DataContext is RegistryValueDialogViewModel { IsStructuredJson: true } json)
            {
                var appearance = json.JsonRoots.Single().Children.Single(node => node.Name == "appearance");
                appearance.IsExpanded = true;
                appearance.Children.Single(node => node.Name == "colors").IsExpanded = true;
                json.SelectedJsonNode = appearance.Children.Single(node => node.Name == "fontSize");
            }
            var numeric = surface.DataContext is RegistryValueDialogViewModel { ValueType: RegistryValueType.Number };
            var window = new Window { Width = numeric ? 600 : 900, Height = numeric ? 320 : 620, Content = surface };
            window.Show();
            if (surface.DataContext is RegistryValueDialogViewModel { IsStringList: true } list)
            {
                window.Width = 360;
                window.Height = 420;
                void Pump()
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                }
                void PressButton(Button button)
                {
                    Check(button.Focus(), "The list action must accept keyboard focus.");
                    window.KeyPress(Key.Space, default, PhysicalKey.Space, null);
                    window.KeyRelease(Key.Space, default, PhysicalKey.Space, null);
                    Pump();
                }
                Pump();
                var input = surface.FindControl<TextBox>("ListInput")!;
                var add = surface.FindControl<Button>("AddRow")!;
                var rows = surface.FindControl<ItemsControl>("ListRows")!;
                Button RemoveAt(int index) => rows.ContainerFromIndex(index)!.GetVisualDescendants().OfType<Button>().Single();
                bool Editing(int index) => rows.ContainerFromIndex(index)!.GetVisualDescendants().OfType<TextBox>().Single().IsFocused;
                input.SetCurrentValue(TextBox.TextProperty, "　 ");
                Pump();
                Check(!add.IsEffectivelyEnabled, "A blank row cannot be added.");
                foreach (var value in new[] { "browser", "editor" })
                {
                    input.SetCurrentValue(TextBox.TextProperty, value);
                    Pump();
                    PressButton(add);
                    Check(input.IsFocused && !add.IsEffectivelyEnabled, "Adding returns focus to the empty input.");
                }
                PressButton(RemoveAt(1));
                Check(list.ListItems.Count == 2 && list.ListItems[1].Value == "editor" && Editing(1),
                    "Removing a middle row focuses the following value.");
                PressButton(RemoveAt(1));
                Check(Editing(0), "Removing the last row focuses the preceding value.");
                PressButton(RemoveAt(0));
                Check(input.IsFocused && list.ListItems.Count == 0, "Removing the only row returns focus to the new item.");
            }
            if (surface is RegistryKeyDialogView or RegistryRenameDialogView)
            {
                window.Width = 320;
                window.Height = 240;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var input = surface.FindControl<TextBox>("NameInput")!;
                Check(input.Bounds.Width is > 150 and < 320, "The name field must fit a compact modal.");
                var directory = System.IO.Path.Combine(AppContext.BaseDirectory, "layout-qa");
                System.IO.Directory.CreateDirectory(directory);
                using var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(320, 240));
                frame.Render(window);
                frame.Save(System.IO.Path.Combine(directory, $"registry-{surface.GetType().Name}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            if (numeric || surface is RegistryView || surface.DataContext is RegistryValueDialogViewModel { IsStructuredJson: true })
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                if (numeric)
                {
                    window.UpdateLayout();
                    var notice = surface.FindControl<TextBlock>("ApplyNotice")!;
                    var footer = surface.FindControl<Border>("ActionFooter")!;
                    Check(notice.IsEffectivelyVisible && notice.Bounds.Height > 0 &&
                        notice.TranslatePoint(default, footer) is { } point && point.Y + notice.Bounds.Height <= 0, "The apply notice must fit above the numeric editor footer.");
                }
                var output = System.IO.Path.Combine(AppContext.BaseDirectory, "layout-qa");
                System.IO.Directory.CreateDirectory(output);
                using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(numeric ? 600 : 900, numeric ? 320 : 620));
                bitmap.Render(window);
                bitmap.Save(System.IO.Path.Combine(output, numeric ? "registry-number.png" : surface is RegistryView ? "registry-browser.png" : "registry-json.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                if (surface is RegistryView browser)
                {
                    var table = browser.FindControl<DataGrid>("EntriesGrid")!;
                    var tree = browser.FindControl<TreeView>("RegistryTree")!;
                    var panes = browser.FindControl<Grid>("RegistryPanes")!;
                    var initialWidth = panes.ColumnDefinitions[0].Width;
                    foreach (var width in new[] { 320, 540, 900 })
                    {
                        window.Width = width;
                        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                        window.UpdateLayout();
                        if (width < 650)
                        {
                            Check(Grid.GetRow(table) == 2 && tree.Bounds.Height > 80 && table.Bounds.Width >= width - 32
                                && table.Columns.Sum(column => column.ActualWidth) <= table.Bounds.Width,
                                $"Registry tree and all data columns remain accessible at {width} DIP.");
                            using var compact = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(width, 620));
                            compact.Render(window);
                            compact.Save(System.IO.Path.Combine(output, $"registry-browser-{width}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                        }
                        else Check(Grid.GetColumn(table) == 2 && panes.ColumnDefinitions[0].Width == initialWidth,
                            "Expanding the browser restores the saved sidebar width.");
                    }
                }
            }
            window.Close();
        }
    }

    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(10);
        Check(condition(), "Registry request did not complete.");
    }

    private sealed class FakeRegistryClient : IServerRegistry
    {
        private readonly FakeRegistryClient? _root;
        private readonly Guid _target;
        private FakeRegistryClient Root => _root ?? this;
        public Guid Owner { get; } = Guid.NewGuid();
        public Guid Other { get; } = Guid.NewGuid();
        private Guid Workspace { get; } = Guid.NewGuid();
        private Guid OtherWorkspace { get; } = Guid.NewGuid();
        public Guid OtherWorkspaceId => OtherWorkspace;
        public Task<IReadOnlyList<RegistryEntryDto>>? Pending { get; set; }
        public Exception? Failure { get; set; }
        public IReadOnlyList<RegistryEntryDto>? Values { get; set; }
        public Task<RegistryEntryDto>? PendingWrite { get; set; }
        public Guid? SavedOwner { get; private set; }
        public PutRegistryEntryRequest? SavedRequest { get; private set; }
        public Guid? RenameOwner { get; private set; }
        public RenameRegistryEntryRequest? RenameRequest { get; private set; }
        public FakeRegistryClient() { }
        private FakeRegistryClient(FakeRegistryClient root, Guid target) { _root = root; _target = target; }
        public IServerRegistry ForServer(Guid instanceId) => throw new NotSupportedException();
        public IServerRegistry ForUser(Guid targetUserId) => new FakeRegistryClient(Root, targetUserId);
        public Func<RegistryElevationQuery, Task<bool>>? Probe { get; set; }
        public Task<bool> CheckElevationAsync(RegistryElevationQuery query, CancellationToken ct = default) =>
            Root.Probe?.Invoke(query) ?? Task.FromResult(true);
        public Task<RegistryContextDto> GetContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(new RegistryContextDto("server", Root.Owner, "nanami", Root.Workspace, true, null, Guid.NewGuid()));
        public Task<IReadOnlyList<RegistryUserDto>> ListUsersAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<RegistryUserDto>>([
            new(Root.Owner, "nanami", true, Root.Workspace), new(Root.Other, "alice", false, Root.OtherWorkspace)]);
        public Task<IReadOnlyList<RegistryKeyDto>> ListKeysAsync(RegistryScope scope, string parentPath, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<RegistryKeyDto>>([]);
        public Task<IReadOnlyList<RegistryEntryDto>> ListValuesAsync(RegistryScope scope, string path, CancellationToken cancellationToken = default) =>
            Root.Failure is { } failure ? Task.FromException<IReadOnlyList<RegistryEntryDto>>(failure)
            : Root.Pending ?? Task.FromResult<IReadOnlyList<RegistryEntryDto>>(Root.Values ?? [Root.Value(_target, _target == Root.Owner ? "nanami" : "alice")]);
        public RegistryEntryDto Value(Guid owner, string text) => new(RegistryScope.Workspace, "Workspace", "field", RegistryValueType.String,
            JsonSerializer.SerializeToElement(text), 1, RegistryEntryState.Synced, DateTimeOffset.UtcNow, null, RegistryApplyMode.Immediate, null, null, null)
        {
            Address = new("server", owner, RegistryScope.Workspace, owner == Owner ? Workspace : OtherWorkspace, "Workspace"),
            Schema = new("field", true, false, false, JsonSerializer.SerializeToElement("default")),
        };
        public Task<RegistryEntryDto> SaveAsync(PutRegistryEntryRequest request, CancellationToken cancellationToken = default)
        {
            Root.SavedOwner = _target; Root.SavedRequest = request;
            if (Root.PendingWrite is not null) return Root.PendingWrite;
            return Task.FromResult(Root.Value(_target, "saved") with
            {
                DesiredValue = request.Value, ValueType = request.ValueType, Path = request.Path, Name = request.Name,
                Address = new("server", _target, request.Scope, _target == Root.Owner ? Root.Workspace : Root.OtherWorkspace, request.Path),
            });
        }
        public Task<RegistryEntryDto> RenameAsync(RenameRegistryEntryRequest request, CancellationToken cancellationToken = default)
        {
            Root.RenameOwner = _target; Root.RenameRequest = request;
            return Task.FromResult(Root.Value(_target, "renamed") with
            {
                Name = request.NewName, Path = request.Path,
                Address = new("server", _target, request.Scope, _target == Root.Owner ? Root.Workspace : Root.OtherWorkspace, request.Path),
            });
        }
        public string? CreatedPath { get; private set; }
        public Task<RegistryKeyDto>? KeyWrite { get; set; }
        public Task<RegistryKeyDto> CreateKeyAsync(CreateRegistryKeyRequest request, CancellationToken cancellationToken = default)
        {
            Root.CreatedPath = request.Path;
            return Root.KeyWrite ?? throw new NotSupportedException();
        }
        public int Deletes { get; private set; }
        public Task DeleteKeyAsync(RegistryScope scope, string path, CancellationToken cancellationToken = default)
        {
            Root.Deletes++;
            return Task.CompletedTask;
        }
        public Task DeleteAsync(RegistryScope scope, string path, string name, CancellationToken cancellationToken = default)
        {
            Root.Deletes++;
            return Task.CompletedTask;
        }
    }
}

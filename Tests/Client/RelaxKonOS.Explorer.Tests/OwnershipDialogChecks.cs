using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using RelaxKonOS.Protocol.Files;

public static class OwnershipDialogChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        var before = new FilePropertiesDto("/project", "project", FileSystemEntryType.Directory,
            null, null, null, null, "0755", "Directory", 0x1ed, 0, 0);
        var sends = 0;
        var cancel = false;
        var fail = false;
        var vm = new FilePropertiesDialogViewModel(before, null, () => { }, (owner, group, recursive) =>
        {
            sends++;
            check(owner == "nanami" && group == "1000" && recursive, "Ownership dialog sends trimmed owner, group and selected recursion");
            if (cancel) throw new OperationCanceledException();
            if (fail) throw new IOException("denied");
            return Task.FromResult(before with { UnixOwnerId = 1000, UnixGroupId = 1000 });
        });
        check(vm.OwnershipOwner == "0" && vm.OwnershipGroup == "0" && vm.CanEditOwnership,
            "Ownership dialog displays the actual current UID and GID");
        vm.OwnershipOwner = " ";
        await vm.SaveOwnershipCommand.ExecuteAsync(null);
        check(sends == 0 && vm.OwnershipStatus == "explorer.ownership.required", "Missing ownership input does not send a mutation");
        vm.OwnershipOwner = " nanami "; vm.OwnershipGroup = "1000"; vm.RecursiveOwnership = true;
        await vm.SaveOwnershipCommand.ExecuteAsync(null);
        check(vm.Properties.UnixOwnerId == 1000 && vm.OwnershipOwner == "1000" && !vm.IsSavingOwnership,
            "Successful ownership save refreshes metadata from the server");
        vm.Properties = before; vm.RecursiveOwnership = true; vm.OwnershipOwner = "nanami"; vm.OwnershipGroup = "1000"; cancel = true;
        await vm.SaveOwnershipCommand.ExecuteAsync(null);
        check(vm.Properties == before && vm.OwnershipStatus != "explorer.ownership.saved" && !vm.IsSavingOwnership,
            "Canceled authorization preserves metadata and never reports success");
        cancel = false; fail = true;
        await vm.SaveOwnershipCommand.ExecuteAsync(null);
        check(vm.Properties == before && vm.OwnershipStatus.Contains("save_failed") && !vm.IsSavingOwnership,
            "Failed ownership save preserves displayed metadata and releases the busy state");
        var pending = new TaskCompletionSource<FilePropertiesDto>();
        var closed = false;
        var writes = 0;
        var editable = new FilePropertiesDialogViewModel(before, (mode, recursive) =>
        {
            writes++;
            check(mode == 0x1a0 && recursive, "Permission save includes mode 0640 and recursion.");
            return pending.Task;
        }, () => closed = true, (_, _, _) => Task.FromResult(before with { UnixOwnerId = 42, UnixMode = 0x1a0 }));
        check(!editable.HasChanges && !editable.SavePermissionsCommand.CanExecute(null) &&
            !editable.SaveOwnershipCommand.CanExecute(null), "Unchanged metadata is not submitted.");
        editable.PermissionOctalInput = "755";
        check(!editable.HasChanges, "Equivalent octal spelling does not make a draft dirty.");
        editable.PermissionOctalInput = "998";
        check(editable.HasChanges && !editable.SavePermissionsCommand.CanExecute(null), "Invalid octal remains a protected draft.");
        editable.OthersRead = false;
        check(!editable.HasPermissionOctalError && editable.PermissionOctalInput == "0751", "Checkboxes correct invalid octal text.");
        editable.OwnershipOwner = "42";
        editable.PermissionOctalInput = "640";
        editable.RecursivePermissions = true;
        var saving = editable.SavePermissionsCommand.ExecuteAsync(null);
        editable.CloseCommand.Execute(null);
        await editable.SavePermissionsCommand.ExecuteAsync(null);
        check(!closed && writes == 1 && editable.IsBusy && !editable.CanEditOwnership && !editable.CloseCommand.CanExecute(null),
            "Busy permissions prevent duplicate writes, ownership edits and close.");
        pending.SetResult(before with { UnixMode = 0x1a0 });
        await saving;
        check(!editable.RecursivePermissions && editable.HasChanges && editable.OwnershipOwner == "42" &&
            editable.SaveOwnershipCommand.CanExecute(null), "Permission receipt preserves a separate ownership draft.");
        editable.PermissionOctalInput = "06";
        await editable.SaveOwnershipCommand.ExecuteAsync(null);
        check(editable.HasPermissionOctalError && editable.PermissionOctalInput == "06" && editable.HasChanges,
            "Ownership receipt preserves unfinished octal text.");
        editable.PermissionOctalInput = "0640";
        check(!editable.HasChanges, "Restored drafts compare against the last server receipt.");
        editable.RecursivePermissions = true;
        check(editable.SavePermissionsCommand.CanExecute(null), "Recursion can apply the same mode to descendants.");
        pending = new();
        pending.SetException(new IOException("denied"));
        await editable.SavePermissionsCommand.ExecuteAsync(null);
        check(editable.HasChanges && editable.RecursivePermissions && editable.PermissionStatus.Contains("save_failed") &&
            editable.SavePermissionsCommand.CanExecute(null), "Rejected permission changes preserve recursion and permit retry.");
        var readOnly = new FilePropertiesDialogViewModel(before, null, () => { }, null);
        check(readOnly.HasUnixOwnership && !readOnly.CanEditOwnership, "User Mode can show ownership without exposing a writable control");
    }
}

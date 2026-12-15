using RelaxKonOS.UI.FileBrowser;
// 数据流移植自 Jaya ExplorerViewModel / NavigationViewModel / AddressbarViewModel / ToolbarViewModel /
// StatusbarViewModel（BSD-3），合并为单一 VM 适配 RelaxKonOS DI 约定（去 ServiceLocator/EventAggregator）。
// Copyright (c) 2020, Rubal Walia. 原始许可见 LICENSE-jaya.txt 与 THIRD_PARTY_NOTICES.md。
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.Client.Apps.Explorer.ViewModels;

public sealed partial class ExplorerViewModel
{

    private bool _operationRefreshPending;
    private bool _operationRefreshRunning;
    private bool _disposed;

    public void RefreshAfterOperation(FileOperationDto result)
    {
        if (result.Kind == FileOperationKind.CloudUpload) return;
        _listingGeneration++; _listingCache.Clear();
        // Navigation may still be loading a different directory: refresh its committed result too.
        if (!_isNavigating && !result.Items.Any(item =>
            (result.Kind != FileOperationKind.CloudDownload
             && (ExplorerPath.IsAncestorOrEqual(item.SourcePath, AddressbarPath ?? string.Empty)
                 || ExplorerPath.Equal(ExplorerPath.Parent(item.SourcePath), AddressbarPath)))
            || item.DestinationPath is { } destination &&
                (ExplorerPath.IsAncestorOrEqual(destination, AddressbarPath ?? string.Empty)
                 || ExplorerPath.Equal(ExplorerPath.Parent(destination), AddressbarPath)))) return;
        _operationRefreshPending = true;
        if (!_operationRefreshRunning) _ = DrainOperationRefreshAsync();
    }

    private async Task DrainOperationRefreshAsync()
    {
        _operationRefreshRunning = true;
        try
        {
            while (_operationRefreshPending && !_disposed)
            {
                if (IsBusy || _isNavigating || _isRenameBusy || IsBatchActive)
                {
                    await Task.Delay(50);
                    continue;
                }
                _operationRefreshPending = false;
                await ReloadCurrentDirectoryAsync();
            }
        }
        finally { _operationRefreshRunning = false; }
    }

    private async Task SubmitOperationAsync(FileOperationKind kind, IReadOnlyList<FileOperationItem> items, ArchiveCredentials? credentials = null)
    {
        var sharedClipboard = _fileClipboard;
        var clipboard = sharedClipboard.Entries;
        var clipboardOperation = sharedClipboard.Operation;
        await QueueOperationAsync!(new StartFileOperationRequest(Guid.NewGuid(), kind, items, credentials), result =>
        {
            if (kind == FileOperationKind.Move && clipboardOperation == RemoteFileClipboardOperation.Cut
                && ReferenceEquals(clipboard, sharedClipboard.Entries) && sharedClipboard.Operation == clipboardOperation)
            {
                var remaining = clipboard.Where(entry => !result.CompletedSources.Any(path =>
                    ExplorerPath.IsAncestorOrEqual(path, entry.Path))).ToArray();
                if (remaining.Length == 0) sharedClipboard.Clear();
                else sharedClipboard.Set(remaining, RemoteFileClipboardOperation.Cut);
            }
        });
        StatusText = LocalizedText.Ref("explorer.operations.submitted");
    }

    /// <summary>Whether a list entry can initiate a move drag.</summary>
    public bool CanDragEntry(FileSystemEntryDto entry)
        => !IsPickerMode && !IsBusy && entry.Type != FileSystemEntryType.Drive;

    /// <summary>Validates a move before advertising the drop target to Avalonia.</summary>
    public bool CanMoveEntryToDirectory(FileSystemEntryDto entry, string targetDirectory)
    {
        if (!CanDragEntry(entry) || string.IsNullOrWhiteSpace(targetDirectory)
            || !ExplorerPath.IsValidName(entry.Name, targetDirectory)) return false;

        var destinationPath = CombineRemotePath(targetDirectory, entry.Name);
        if (PathEquals(entry.Path, destinationPath)) return false;

        // A directory cannot be moved into itself or into one of its descendants.
        return entry.Type != FileSystemEntryType.Directory ||
               !ExplorerPath.IsAncestorOrEqual(entry.Path, targetDirectory);
    }

    public IReadOnlyList<FileSystemEntryDto> GetDragEntries(FileSystemEntryDto pressedEntry)
        => NormalizeBatchSelection(GetSelectedEntries().Any(e => PathEquals(e.Path, pressedEntry.Path))
            ? GetSelectedEntries() : [pressedEntry]);

    private static IReadOnlyList<FileSystemEntryDto> NormalizeBatchSelection(IEnumerable<FileSystemEntryDto> source)
    {
        var unique = new List<FileSystemEntryDto>();
        foreach (var entry in source)
            if (!unique.Any(e => PathEquals(e.Path, entry.Path))) unique.Add(entry);
        // Recursive directory operations already include selected descendants.
        return unique.Where(entry => !unique.Any(parent => parent.Type == FileSystemEntryType.Directory
            && !ReferenceEquals(parent, entry) && ExplorerPath.IsAncestorOrEqual(parent.Path, entry.Path))).ToArray();
    }

    public bool CanTransferEntriesToDirectory(IReadOnlyList<FileSystemEntryDto> entries, string targetDirectory, bool copy = false)
    {
        if (IsBusy || IsPickerMode || entries.Count == 0 || string.IsNullOrWhiteSpace(targetDirectory)) return false;
        var destinations = new List<string>();
        foreach (var entry in NormalizeBatchSelection(entries))
        {
            var sameDirectoryCopy = copy && CanDragEntry(entry)
                && ExplorerPath.IsValidName(entry.Name, targetDirectory)
                && PathEquals(entry.Path, CombineRemotePath(targetDirectory, entry.Name));
            if (!sameDirectoryCopy && !CanMoveEntryToDirectory(entry, targetDirectory)) return false;
            var destination = CombineRemotePath(targetDirectory, entry.Name);
            if (destinations.Any(path => PathEquals(path, destination))) return false;
            destinations.Add(destination);
        }
        return true;
    }

    public async Task<ExplorerBatchResult?> TransferEntriesToDirectoryAsync(
        IReadOnlyList<FileSystemEntryDto> entries, string targetDirectory, bool copy)
    {
        if (!CanTransferEntriesToDirectory(entries, targetDirectory, copy))
        {
            StatusText = LocalizedText.Ref("explorer.batch.invalid_target");
            return null;
        }
        var snapshot = NormalizeBatchSelection(entries);
        if (QueueOperationAsync is not null)
        {
            try
            {
                await SubmitOperationAsync(copy ? FileOperationKind.Copy : FileOperationKind.Move,
                    snapshot.Select(e => new FileOperationItem(e.Path, CombineRemotePath(targetDirectory, e.Name))).ToArray());
            }
            catch (Exception ex) { StatusText = ex.Message; }
            return null; // Completion and refresh are owned by the shared operation center.
        }
        HashSet<string>? reservedNames = null;
        return await RunBatchAsync(snapshot, copy ? "explorer.copy" : "common.move", async entry =>
        {
            var destination = CombineRemotePath(targetDirectory, entry.Name);
            if (copy && PathEquals(entry.Path, destination))
            {
                if (reservedNames is null)
                {
                    // Read the complete remote directory, including entries hidden by the current view.
                    var directory = await _client.GetDirectoryAsync(targetDirectory);
                    reservedNames = ExplorerPath.CollectCopyNames(directory, snapshot);
                }
                destination = CombineRemotePath(targetDirectory, ExplorerPath.ReserveCopyName(
                    entry.Name, entry.Type == FileSystemEntryType.Directory, reservedNames));
            }
            return await RetryWithOperationElevationAsync(async () =>
            {
                if (copy) await _client.CopyAsync(entry.Path, destination, overwrite: false);
                else await _client.MoveAsync(entry.Path, destination, overwrite: false);
            }, copy ? FileElevationCapability.Copy : FileElevationCapability.Move, ParentDirectory(entry.Path), targetDirectory);
        });
    }

    public async Task MoveEntryToDirectoryAsync(FileSystemEntryDto entry, string targetDirectory)
        => await TransferEntriesToDirectoryAsync([entry], targetDirectory, copy: false);

    [ObservableProperty] private bool _isBatchActive;
    [ObservableProperty] private bool _isBatchStopRequested;
    [ObservableProperty] private string _lastOperationDetails = string.Empty;
    public bool HasOperationDetails => !string.IsNullOrEmpty(LastOperationDetails);
    public bool CanStopBatch => IsBatchActive && !IsBatchStopRequested;
    partial void OnLastOperationDetailsChanged(string value) => OnPropertyChanged(nameof(HasOperationDetails));
    partial void OnIsBatchActiveChanged(bool value) => StopBatchCommand.NotifyCanExecuteChanged();
    partial void OnIsBatchStopRequestedChanged(bool value) => StopBatchCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanStopBatch))]
    private void StopBatch() => IsBatchStopRequested = true;

    private async Task<ExplorerBatchResult> RunBatchAsync(IReadOnlyList<FileSystemEntryDto> entries,
        string actionKey, Func<FileSystemEntryDto, Task<bool>> operation)
    {
        IsBatchActive = true;
        IsBatchStopRequested = false;
        IsBusy = true;
        LastOperationDetails = string.Empty;
        var completed = new List<FileSystemEntryDto>();
        var failures = new List<ExplorerOperationFailure>();
        var attempted = 0;
        BeginTransfer(LocalizedText.Get(actionKey), entries.Count, 0);
        try
        {
            foreach (var entry in entries)
            {
                if (IsBatchStopRequested) break;
                TransferText = LocalizedText.Format("explorer.batch.item", LocalizedText.Get(actionKey), entry.Name, attempted + 1, entries.Count);
                try
                {
                    if (await operation(entry)) completed.Add(entry);
                    else
                    {
                        failures.Add(new ExplorerOperationFailure(entry.Path, LocalizedText.Get("explorer.status.elevation_required")));
                        IsBatchStopRequested = true; // Do not repeatedly prompt after elevation was declined.
                    }
                }
                catch (Exception ex) { failures.Add(new ExplorerOperationFailure(entry.Path, ex.Message)); }
                TransferItemCompleted = ++attempted;
            }
            var result = new ExplorerBatchResult(entries.Count, completed.ToArray(), failures.ToArray(), entries.Count - attempted);
            var refreshed = await NavigateToAsyncCore(AddressbarPath, batchRefresh: true);
            string? refreshError = refreshed ? null : StatusText.Resolve();
            LastOperationDetails = string.Join(Environment.NewLine, failures.Select(f => $"{f.Path}: {f.Message}")
                .Concat(entries.Skip(attempted).Select(entry => $"{entry.Path}: {LocalizedText.Get("explorer.batch.not_started")}")));
            if (refreshError is not null)
                LastOperationDetails += (HasOperationDetails ? Environment.NewLine : string.Empty) + refreshError;
            StatusText = LocalizedText.Ref("explorer.batch.result", LocalizedText.Get(actionKey),
                result.Completed.Count, result.Failures.Count, result.NotStarted);
            return result;
        }
        finally
        {
            IsTransferActive = false;
            IsBatchActive = false;
            IsBusy = false;
        }
    }

    private static string CombineRemotePath(string directory, string name) => ExplorerPath.Combine(directory, name);
    // ---- 文件操作 ----

    [RelayCommand]
    private async Task NewFolderAsync()
    {
        if (string.IsNullOrEmpty(AddressbarPath))
        {
            StatusText = LocalizedText.Ref("explorer.status.enter_directory_first");
            return;
        }
        var directory = AddressbarPath;
        var current = CaptureMutationLocation(directory);
        var name = await (RequestTextInputAsync?.Invoke(LocalizedText.Get("explorer.new_folder"),
            LocalizedText.Get("explorer.new_folder_prompt"), LocalizedText.Get("explorer.new_folder"), LocalizedText.Get("common.create"),
            value => ExplorerPath.IsValidName(value, directory) ? null : LocalizedText.Get("explorer.status.file_name_invalid"))
            ?? Task.FromResult<string?>(null));
        if (string.IsNullOrWhiteSpace(name) || !current()) return;
        try
        {
            var target = CombineRemotePath(directory, name);
            if (!await RetryWithOperationElevationAsync(
                    async () => { await _client.CreateDirectoryAsync(target); }, FileElevationCapability.CreateDirectory, directory)) return;
            await RevealMutationAsync(directory, target, FileSystemEntryType.Directory, "explorer.status.folder_created", current);
        }
        catch (Exception ex) { StatusText = LocalizedText.Ref("explorer.status.create_failed", ex.Message); }
    }

    private Func<bool> CaptureMutationLocation(string directory)
    {
        var scope = FileListCacheScope?.Invoke();
        var tab = ActiveTab;
        return () => !_disposed && ReferenceEquals(tab, ActiveTab) &&
            scope == FileListCacheScope?.Invoke() && AddressbarPath == directory;
    }

    private async Task RevealMutationAsync(string directory, string path, FileSystemEntryType type,
        string successKey, Func<bool> current)
    {
        _listingCache.Clear();
        if (!current() || !await NavigateToAsyncCore(directory, forceRefresh: true) || !current() ||
            IsShowingCachedFiles || IsPickerMode) return;
        var result = _directoryEntries.FirstOrDefault(item => item.Type == type && PathEquals(item.Path, path));
        if (result is null) return;
        if (!Entries.Contains(result))
        {
            StatusText = LocalizedText.Ref("explorer.status.result_hidden", result.Name);
            _hiddenMutation = (result, LocalizedText.Ref(successKey, result.Name));
            return;
        }
        RestoreSelection([(result.Path, result.Type)]);
        RevealViewportAnchor?.Invoke(result);
        StatusText = LocalizedText.Ref(successKey, result.Name);
    }

    public bool CanDeleteSelection => HasSelection && !IsPickerMode
        && GetSelectedEntries().All(e => e.Type != FileSystemEntryType.Drive);
    public bool HasSingleSelection => HasSelection && SelectedEntry is not null && GetSelectedEntries().Count == 1;
    public bool HasSingleFileSelection => HasSingleSelection && SelectedEntry?.Type == FileSystemEntryType.File;
    public bool CanRenameSelection => HasSingleSelection && !IsPickerMode && !IsRenaming
        && SelectedEntry?.Type != FileSystemEntryType.Drive;

    [RelayCommand(CanExecute = nameof(CanDeleteSelection))]
    private async Task DeleteAsync()
    {
        if (!CanDeleteSelection) return;
        var entries = NormalizeBatchSelection(GetSelectedEntries());
        // Snapshot selection before the confirmation; later selection changes cannot change the scope.
        IsBusy = true;
        try
        {
            var paths = Array.AsReadOnly(entries.Select(entry => entry.Path).ToArray());
            if (paths.Count == 0 || RequestDeleteConfirmationAsync is not { } confirm || !await confirm(paths)) return;
            if (QueueOperationAsync is not null)
            {
                await SubmitOperationAsync(FileOperationKind.Delete, entries.Select(e => new FileOperationItem(e.Path)).ToArray());
                return;
            }
            await RunBatchAsync(entries, "common.delete", entry => RetryWithOperationElevationAsync(
                () => _client.DeleteAsync(entry.Path), FileElevationCapability.Delete, ParentDirectory(entry.Path)));
        }
        catch (Exception ex) { StatusText = LocalizedText.Ref("explorer.status.delete_failed", ex.Message); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanRenameSelection))]
    private Task RenameAsync()
    {
        if (!CanRenameSelection || SelectedEntry is not { } entry) return Task.CompletedTask;
        EditingEntry = entry;
        RenameDraft = entry.Name;
        RequestRenameFocus?.Invoke(entry);
        return Task.CompletedTask;
    }

    public void CancelRename()
    {
        if (EditingEntry is null) return;
        EditingEntry = null;
        RenameDraft = string.Empty;
    }

    internal async Task<bool> CanCloseWindowAsync()
    {
        if (_isRenameBusy) return false;
        if (EditingEntry is not { } entry) return true;
        var draft = RenameDraft;
        if (draft == entry.Name)
        {
            CancelRename();
            return true;
        }

        // The confirmation takes focus from the editor. Its LostFocus must not submit the draft.
        _isRenameBusy = true;
        try
        {
            var discard = RequestConfirmAsync is { } confirm && await confirm(
                LocalizedText.Get("common.discard_title"),
                LocalizedText.Format("explorer.discard_rename", entry.Name),
                LocalizedText.Get("common.discard"));
            if (!discard || !ReferenceEquals(EditingEntry, entry) || RenameDraft != draft) return false;
            CancelRename();
            return true;
        }
        finally
        {
            _isRenameBusy = false;
            if (EditingEntry is { } current) RequestRenameFocus?.Invoke(current);
        }
    }

    public async Task<bool> CommitRenameAsync()
    {
        if (_isRenameBusy || EditingEntry is not { } entry) return false;
        var newName = RenameDraft;
        if (string.IsNullOrWhiteSpace(newName) || !ExplorerPath.IsValidName(newName, entry.Path))
        {
            StatusText = LocalizedText.Ref("explorer.input_invalid");
            return false;
        }
        if (newName == entry.Name)
        {
            CancelRename();
            return true;
        }

        if (AddressbarPath is not { } directory) return false;
        var current = CaptureMutationLocation(directory);
        _isRenameBusy = true;
        IsBusy = true;
        var clipboardSnapshot = _fileClipboard.Entries;
        var clipboardOperation = _fileClipboard.Operation;
        FileSystemEntryDto? renamedEntry = null;
        try
        {
            if (!await RetryWithOperationElevationAsync(
                    async () => { renamedEntry = await _client.RenameAsync(entry.Path, newName); }, FileElevationCapability.Rename, ParentDirectory(entry.Path))) return false;
            if (renamedEntry is not null && clipboardOperation == RemoteFileClipboardOperation.Cut
                && ReferenceEquals(_fileClipboard.Entries, clipboardSnapshot)
                && _fileClipboard.Operation == clipboardOperation
                && clipboardSnapshot.Any(item => PathEquals(item.Path, entry.Path)))
            {
                _fileClipboard.Set(clipboardSnapshot.Select(item => PathEquals(item.Path, entry.Path) ? renamedEntry : item).ToArray(),
                    RemoteFileClipboardOperation.Cut);
            }
            CancelRename();
            _isRenameBusy = false;
            await RevealMutationAsync(directory, renamedEntry?.Path ?? CombineRemotePath(directory, newName),
                entry.Type, "explorer.status.renamed", current);
            return true;
        }
        catch (Exception ex)
        {
            StatusText = LocalizedText.Ref("explorer.status.rename_failed", ex.Message);
            return false;
        }
        finally
        {
            IsBusy = false;
            _isRenameBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task CopyAsync()
    {
        var entries = GetSelectedEntries();
        if (!await PublishClipboardAsync(entries)) return;
        _fileClipboard.Set(entries, RemoteFileClipboardOperation.Copy);
        PasteCommand.NotifyCanExecuteChanged();
        StatusText = LocalizedText.Ref("explorer.status.copied_to_clipboard", _fileClipboard.Entries.Count);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task CutAsync()
    {
        var entries = GetSelectedEntries();
        if (!await PublishClipboardAsync(entries)) return;
        _fileClipboard.Set(entries, RemoteFileClipboardOperation.Cut);
        PasteCommand.NotifyCanExecuteChanged();
        StatusText = LocalizedText.Ref("explorer.status.cut_to_clipboard", _fileClipboard.Entries.Count);
    }

    private async Task<bool> PublishClipboardAsync(IReadOnlyList<FileSystemEntryDto> entries)
    {
        try
        {
            if (PublishRemoteFilesAsync is not null) await PublishRemoteFilesAsync(entries);
            return true;
        }
        catch (Exception ex)
        {
            StatusText = LocalizedText.Ref("explorer.status.copy_failed", ex.Message);
            return false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanPaste))]
    private async Task PasteAsync()
    {
        if (string.IsNullOrWhiteSpace(AddressbarPath))
        {
            StatusText = LocalizedText.Ref("explorer.status.enter_target_directory_first");
            return;
        }

        var snapshot = await (ReadHostFileClipboardAsync?.Invoke()
            ?? Task.FromResult(new HostFileClipboardSnapshot(false, Array.Empty<LocalUploadSource>())));
        if (_fileClipboard.HasEntries && (snapshot.IsRemoteCopy || ReadHostFileClipboardAsync is null))
        {
            await PasteRemoteClipboardAsync(AddressbarPath);
            return;
        }

        await PasteHostClipboardAsync(snapshot);
    }

    private bool CanPaste() => !IsBusy && !string.IsNullOrWhiteSpace(AddressbarPath);

    private async Task PasteRemoteClipboardAsync(string targetDirectory)
    {
        var clipboardSnapshot = _fileClipboard.Entries;
        var operation = _fileClipboard.Operation;
        var result = await TransferEntriesToDirectoryAsync(clipboardSnapshot, targetDirectory,
            copy: operation == RemoteFileClipboardOperation.Copy);
        if (operation != RemoteFileClipboardOperation.Cut || result is null || result.Completed.Count == 0) return;
        // Another window may have changed the shared clipboard while this batch was running.
        if (!ReferenceEquals(_fileClipboard.Entries, clipboardSnapshot) || _fileClipboard.Operation != operation) return;
        var remaining = clipboardSnapshot.Where(entry => !result.Completed.Any(done => PathEquals(done.Path, entry.Path)
            || (done.Type == FileSystemEntryType.Directory && ExplorerPath.IsAncestorOrEqual(done.Path, entry.Path)))).ToArray();
        if (remaining.Length == 0) _fileClipboard.Clear();
        else _fileClipboard.Set(remaining, RemoteFileClipboardOperation.Cut);
        PasteCommand.NotifyCanExecuteChanged();
    }

    private async Task PasteHostClipboardAsync(HostFileClipboardSnapshot? snapshot = null)
    {
        if (string.IsNullOrWhiteSpace(AddressbarPath))
        {
            StatusText = LocalizedText.Ref("explorer.status.enter_target_directory_first");
            return;
        }
        snapshot ??= await (ReadHostFileClipboardAsync?.Invoke()
            ?? Task.FromResult(new HostFileClipboardSnapshot(false, Array.Empty<LocalUploadSource>())));
        var sources = snapshot.Files;
        if (sources.Count == 0)
        {
            StatusText = LocalizedText.Ref("explorer.status.clipboard_no_files");
            return;
        }
        await UploadSourcesAsync(sources, LocalizedText.Get("explorer.status.pasting_host_files"));
    }

    [RelayCommand(CanExecute = nameof(CanRenameSelection))]
    private async Task MoveAsync()
    {
        if (!CanRenameSelection) return;
        if (SelectedEntry is not { } entry) return;
        var dest = await (RequestTextInputAsync?.Invoke(LocalizedText.Get("common.move"), LocalizedText.Get("explorer.destination_path_prompt"), entry.Path, LocalizedText.Get("common.move"), null)
            ?? Task.FromResult<string?>(null));
        if (string.IsNullOrWhiteSpace(dest) || dest == entry.Path) return;
        try
        {
            if (QueueOperationAsync is not null)
            {
                var resolved = ExplorerPath.Resolve(ExplorerPath.Parent(entry.Path)!, dest);
                await SubmitOperationAsync(FileOperationKind.Move, [new FileOperationItem(entry.Path, resolved)]);
                return;
            }
            if (!await RetryWithOperationElevationAsync(
                    async () => { await _client.MoveAsync(entry.Path, dest, overwrite: false); },
                    FileElevationCapability.Move, ParentDirectory(entry.Path), ParentDirectory(dest))) return;
            StatusText = LocalizedText.Ref("explorer.status.moved_to", dest);
            await ReloadCurrentDirectoryAsync();
        }
        catch (Exception ex) { StatusText = LocalizedText.Ref("explorer.status.move_failed", ex.Message); }
    }
    /// </summary>
    public async Task<FilePropertiesDto> SetUnixOwnershipAsync(string path, string owner, string group, bool recursive)
    {
        FilePropertiesDto? properties = null;
        if (!await RetryWithOperationElevationAsync(async () =>
            properties = await _client.SetUnixOwnershipAsync(path, owner, group, recursive),
            FileElevationCapability.Write, path)) throw new OperationCanceledException();
        return properties!;
    }

    public async Task<FilePropertiesDto> SetUnixPermissionsAsync(string path, int unixMode, bool recursive)
    {
        FilePropertiesDto? properties = null;
        if (!await RetryWithOperationElevationAsync(async () =>
            properties = await _client.SetUnixPermissionsAsync(path, unixMode, recursive),
            FileElevationCapability.Write, path))
            throw new OperationCanceledException();
        return properties!;
    }

    private async Task<bool> RetryWithOperationElevationAsync(Func<Task> operation, FileElevationCapability capability, params string?[] directoryPaths)
    {
        try
        {
            await operation();
            return true;
        }
        catch (RelaxKonOsAuthException ex) when (ex.Type.EndsWith("/elevation-required", StringComparison.Ordinal))
        {
            var directories = directoryPaths.Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => path!).Aggregate(new List<string>(), (items, path) =>
                {
                    if (!items.Any(existing => ExplorerPath.Equal(existing, path))) items.Add(path);
                    return items;
                }).ToArray();
            if (directories.Length == 0 || RequestFileOperationElevationAsync is null
                || !await RequestFileOperationElevationAsync(directories, capability))
            {
                StatusText = LocalizedText.Ref("explorer.status.elevation_required");
                return false;
            }
            await operation();
            return true;
        }
    }

    private static string ParentDirectory(string path) => ExplorerPath.Parent(path) ?? path;
}

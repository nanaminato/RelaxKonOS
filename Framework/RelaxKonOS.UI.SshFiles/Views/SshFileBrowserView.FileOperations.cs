using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.UI.SshFiles.Views;

internal partial class SshFileBrowserView
{
    private async void NewFolder_Click(object? sender, RoutedEventArgs e) => await CreateDirectoryAsync();

    private async void Rename_Click(object? sender, RoutedEventArgs e) => await RenameAsync();
    private async void Delete_Click(object? sender, RoutedEventArgs e) => await DeleteAsync();
    private async void Upload_Click(object? sender, RoutedEventArgs e) => await UploadAsync();
    private async void UploadFolder_Click(object? sender, RoutedEventArgs e) => await UploadFolderAsync();
    private async void Download_Click(object? sender, RoutedEventArgs e) => await DownloadAsync();
    private async void Properties_Click(object? sender, RoutedEventArgs e) => await ShowPropertiesAsync();

    private async Task ShowPropertiesAsync()
    {
        if (EntriesGrid.SelectedItem is not SshFileEntry entry || TopLevel.GetTopLevel(this) is not Window owner) return;
        await new SshFilePropertiesDialog(entry, _language).ShowDialog(owner);
    }

    private async Task CreateDirectoryAsync()
    {
        if (_busy || IsPackagePicker || _session.Connection is not { } endpoint ||
            TopLevel.GetTopLevel(this) is not Window owner) return;
        var directory = _path;
        var tab = ActiveTab;
        bool Current() => ReferenceEquals(endpoint, _session.Connection) && ReferenceEquals(tab, ActiveTab)
            && directory == _path && ReferenceEquals(TopLevel.GetTopLevel(this), owner);

        var dialog = new SshFileNameDialog(directory, _language, async name =>
        {
            if (_busy || !Current()) throw new InvalidOperationException(T("ssh_files.target_changed", "Reopen the folder and try again."));
            _busy = true;
            UpdateControls();
            try
            {
                var created = await _session.CreateDirectoryAsync(endpoint, Child(directory, name));
                if (created)
                {
                    _listingGeneration++;
                    _listingCache.Clear();
                }
                return created;
            }
            finally { _busy = false; UpdateControls(); }
        });
        var createdName = await dialog.ShowDialog<string?>(owner);
        if (createdName is null || !Current()) return;
        await RefreshAsync();
        if (Current()) RevealChangedEntry(Child(directory, createdName), directory: true, link: false);
    }

    private void RevealChangedEntry(string path, bool directory, bool link)
    {
        if (_showingCachedFiles || _entries.FirstOrDefault(item => item.Path == path &&
            item.IsDirectory == directory && item.IsLink == link) is not { } result) return;
        if (!EntriesGrid.ItemsSource.Cast<SshFileEntry>().Contains(result))
        {
            StatusMessage = SshStatus.Key("ssh_files.result_hidden", "Hidden by current view: {0}", result.Name);
            _hiddenResult = result;
            return;
        }
        EntriesGrid.SelectedItem = result;
        _presentation.RevealViewportAnchor(result);
    }

    private ISshFileConnection? _renameConnection;

    private Task RenameAsync()
    {
        if (_busy || IsPackagePicker || Selection() is not [var selected]) return Task.CompletedTask;
        CancelRename();
        _editingEntry = selected;
        _renameConnection = _session.Connection;
        selected.RenameDraft = selected.Name;
        selected.PropertyChanged += RenameDraftChanged;
        selected.IsEditing = true;
        if (EntriesGrid.IsVisible) EntriesGrid.ScrollIntoView(selected, null);
        else _presentation.Items.ScrollIntoView(selected);
        Dispatcher.UIThread.Post(() =>
        {
            var editor = FindRenameEditor(selected);
            if (editor is null) return;
            editor.Focus();
            var extension = selected.IsDirectory ? -1 : selected.Name.LastIndexOf('.');
            if (extension > 0 && extension < selected.Name.Length - 1) { editor.SelectionStart = 0; editor.SelectionEnd = extension; }
            else editor.SelectAll();
        }, DispatcherPriority.Background);
        return Task.CompletedTask;
    }

    private TextBox? FindRenameEditor(SshFileEntry entry) => VisualExtensions.GetVisualDescendants(EntriesHost)
        .OfType<TextBox>().FirstOrDefault(editor => editor.Classes.Contains("inline-rename")
            && ReferenceEquals(editor.DataContext, entry) && editor.IsEffectivelyVisible);

    private void RenameDraftChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SshFileEntry.RenameDraft) || _renameCommitInProgress ||
            sender is not SshFileEntry entry || !ReferenceEquals(entry, _editingEntry)) return;
        StatusMessage = NameIssue(entry.RenameDraft) is { } issue ? SshStatus.Key(issue) : SshStatus.Literal("");
    }

    private void CancelRename()
    {
        var entry = _editingEntry;
        _editingEntry = null;
        _renameConnection = null;
        if (entry is not null)
        {
            entry.PropertyChanged -= RenameDraftChanged;
            entry.IsEditing = false;
            StatusMessage = "";
        }
    }

    private async void RenameBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: SshFileEntry entry } editor ||
            !ReferenceEquals(entry, _editingEntry)) return;
        if (_renameCommitInProgress)
        {
            e.Handled = e.Key is Key.Enter or Key.Escape;
            return;
        }
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true; CancelRename(); _presentation.Focus();
                break;
            case Key.Enter when e.KeyModifiers == KeyModifiers.None:
                e.Handled = true; await CommitRenameAsync(editor);
                break;
        }
    }

    private async void RenameBox_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (_renameCommitInProgress || sender is not TextBox { DataContext: SshFileEntry entry } editor ||
            !ReferenceEquals(entry, _editingEntry)) return;

        // LostFocus precedes publication of the next focus target. A caption click or
        // switching applications must not perform a remote write.
        await Task.Yield();
        if (editor.IsFocused || !ReferenceEquals(entry, _editingEntry) || !HasBrowserFocus()) return;
        await CommitRenameAsync(editor);
    }

    private bool HasBrowserFocus() =>
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control target &&
        (target == this || this.IsVisualAncestorOf(target) ||
         NavigationToolbar.IsVisualAncestorOf(target) || HeaderTabs.IsVisualAncestorOf(target));

    private void RestoreRenameFocus(SshFileEntry entry) => Dispatcher.UIThread.Post(() =>
    {
        if (ReferenceEquals(_editingEntry, entry) && HasBrowserFocus()) FindRenameEditor(entry)?.Focus();
    });

    private async Task CommitRenameAsync(TextBox editor)
    {
        if (_busy || _renameCommitInProgress || _editingEntry is not { } entry) return;
        if (!ReferenceEquals(_renameConnection, _session.Connection))
        {
            CancelRename();
            return;
        }
        if (_renameConnection is not { } endpoint) return;
        var name = entry.RenameDraft;
        if (name == entry.Name) { CancelRename(); _presentation.Focus(); return; }
        if (NameIssue(name) is { } issue)
        {
            StatusMessage = SshStatus.Key(issue);
            RestoreRenameFocus(entry);
            return;
        }
        editor.IsReadOnly = true;
        _renameCommitInProgress = true;
        StatusMessage = SshStatus.Key("ssh_files.renaming");
        _busy = true; UpdateControls();
        var target = Child(ParentPath(entry.Path), name);
        var completed = false;
        try
        {
            var renamed = await _session.RenamePathAsync(endpoint, entry.Path, target);
            if (!ReferenceEquals(_editingEntry, entry) || !ReferenceEquals(endpoint, _session.Connection)) return;
            if (!renamed)
                StatusMessage = SshStatus.Key("ssh_files.exists");
            else
            {
                CancelRename();
                completed = true;
            }
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_editingEntry, entry) && ReferenceEquals(endpoint, _session.Connection))
                StatusMessage = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_editingEntry, entry) && !ReferenceEquals(endpoint, _session.Connection)) CancelRename();
            _busy = false;
            editor.IsReadOnly = false;
            _renameCommitInProgress = false;
            UpdateControls();
        }
        if (completed)
        {
            var restoreFocus = HasBrowserFocus();
            await RefreshAsync();
            if (!ReferenceEquals(endpoint, _session.Connection)) return;
            RevealChangedEntry(target, entry.IsDirectory, entry.IsLink);
            if (restoreFocus && HasBrowserFocus()) _presentation.Focus();
        }
        else RestoreRenameFocus(entry);
    }

    internal static string? NameIssue(string? name)
    {
        if (!string.IsNullOrEmpty(name) && name != name.Trim()) return "ssh_files.name_whitespace";
        return string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.Contains('/') ||
            name.Contains('\\') || name.Contains('\0') ? "explorer.status.file_name_invalid" : null;
    }

    private async Task DeleteAsync()
    {
        if (_busy || IsPackagePicker || _session.Connection is not { } endpoint) return;
        var selected = Selection();
        if (selected.Length == 0 || TopLevel.GetTopLevel(this) is not Window owner) return;
        var tab = ActiveTab;
        var directory = _path;
        if (!await new SshFileDeleteDialog(selected, _language).ShowDialog<bool>(owner)
            || _busy || !ReferenceEquals(endpoint, _session.Connection) || !ReferenceEquals(tab, ActiveTab)
            || directory != _path || !ReferenceEquals(TopLevel.GetTopLevel(this), owner)
            || !selected.ToHashSet().SetEquals(Selection())) return;
        await ChangeAsync(() => _session.DeletePathsAsync(endpoint,
            selected.Select(entry => (entry.Path, entry.IsDirectory && !entry.IsLink)).ToArray()));
    }

    private async Task UploadAsync()
    {
        if (_busy || IsPackagePicker || _session.Connection is not { } endpoint) return;
        var directory = _path;
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var picked = await _transferPicker.PickUploadFilesAsync(storage);
        if (picked.Count == 0 || _busy || !ReferenceEquals(endpoint, _session.Connection)) return;
        using var progress = new SshTransferProgressWindow(this, _language, uploading: true);
        _busy = true; UpdateControls();
        var uploaded = 0;
        try
        {
            foreach (var file in picked)
            {
                progress.Cancellation.ThrowIfCancellationRequested();
                StatusMessage = SshStatus.Key("ssh_files.uploading", "Uploading {0} of {1}: {2}", uploaded + 1, picked.Count, file.Name);
                await using var input = await file.OpenReadAsync();
                long? length = input.CanSeek ? input.Length : null;
                progress.Report(file.Name, 0, length);
                if (!await _session.UploadFileAsync(endpoint, input, Child(directory, file.Name),
                    bytes => progress.Report(file.Name, (long)bytes, length)))
                    throw new IOException($"{T("ssh_files.exists", "Destination already exists")}: {file.Name}");
                uploaded++;
            }
        }
        catch (Exception ex) { StatusMessage = SshStatus.Join(": ", [SshStatus.Key("ssh_files.upload_failed", "Upload failed"), SshStatus.Literal(ex.Message)]); }
        finally { _busy = false; UpdateControls(); }
        var message = StatusMessage;
        await NavigateAsync(_path, false);
        if (uploaded == picked.Count) StatusMessage = SshStatus.Key("ssh_files.uploaded", "Uploaded {0} files", uploaded);
        else StatusMessage = message;
    }

    private async Task UploadFolderAsync()
    {
        if (_busy || IsPackagePicker || _session.Connection is not { } endpoint) return;
        var directory = _path;
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage || _busy) return;
        var localPath = await _transferPicker.PickUploadFolderAsync(storage);
        if (localPath is null || _busy || !ReferenceEquals(endpoint, _session.Connection)) return;
        var folder = new DirectoryInfo(localPath);
        using var progress = new SshTransferProgressWindow(this, _language, uploading: true);
        _busy = true; UpdateControls();
        try
        {
            StatusMessage = SshStatus.Key("ssh_files.uploading_folder", "Uploading folder {0}", folder.Name);
            if (!await _session.UploadDirectoryAsync(endpoint, folder, Child(directory, folder.Name), progress.Report, progress.Cancellation))
                throw new IOException($"{T("ssh_files.exists", "Destination already exists")}: {folder.Name}");
            StatusMessage = SshStatus.Key("ssh_files.uploaded_folder", "Uploaded folder {0}", folder.Name);
        }
        catch (Exception ex) { StatusMessage = SshStatus.Join(": ", [SshStatus.Key("ssh_files.upload_failed", "Upload failed"), SshStatus.Literal(ex.Message)]); }
        finally { _busy = false; UpdateControls(); }
        var message = StatusMessage;
        await NavigateAsync(_path, false);
        if (message.Resolve(_language).Length != 0) StatusMessage = message;
    }

    private async Task DownloadAsync()
    {
        if (_busy || IsPackagePicker || _session.Connection is not { } endpoint) return;
        var selected = Selection();
        if (selected.Length == 0 || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage || _busy) return;
        if (selected.FirstOrDefault(file => file.IsLink) is { } link)
        {
            StatusMessage = SshStatus.Join(": ", [SshStatus.Literal(link.Path), SshStatus.Key("ssh_files.link_unsupported", "Symbolic link transfer is unsupported")]);
            return;
        }
        if (selected.Length == 1 && !selected[0].IsDirectory)
        {
            var file = await _transferPicker.PickDownloadFileAsync(storage, selected[0].Name);
            if (file is null || _busy || !ReferenceEquals(endpoint, _session.Connection)) return;
            await RunDownloadAsync(endpoint, selected[0], file);
            return;
        }
        var folder = await _transferPicker.PickDownloadFolderAsync(storage);
        if (folder is null || _busy || !ReferenceEquals(endpoint, _session.Connection)) return;
        using var progress = new SshTransferProgressWindow(this, _language, uploading: false);
        _busy = true; UpdateControls();
        try
        {
            StatusMessage = SshStatus.Key("ssh_files.downloading", "Downloading {0}", string.Join(", ", selected.Select(file => file.Name)));
            await _session.DownloadPathsAsync(endpoint, folder,
                selected.Select(entry => (entry.Path, entry.Name, entry.IsDirectory)).ToArray(),
                progress.Report, progress.Cancellation);
            StatusMessage = SshStatus.Key("ssh_files.downloaded", "Downloaded: {0}", selected.Length);
        }
        catch (Exception ex) { StatusMessage = SshStatus.Join(": ", [SshStatus.Key("ssh_files.download_failed", "Download failed"), SshStatus.Literal(ex.Message)]); }
        finally { _busy = false; UpdateControls(); }
    }

    private async Task RunDownloadAsync(ISshFileConnection endpoint, SshFileEntry entry, IStorageFile file)
    {
        using var progress = new SshTransferProgressWindow(this, _language, uploading: false);
        progress.Report(entry.Name, 0, entry.Size);
        _busy = true; UpdateControls();
        try
        {
            await using var output = await file.OpenWriteAsync();
            await _session.DownloadFileAsync(endpoint, entry.Path, output,
                downloaded => progress.Report(entry.Name, (long)downloaded, entry.Size));
            StatusMessage = SshStatus.Key("ssh_files.downloaded", "Downloaded: {0}", 1);
        }
        catch (Exception ex) { StatusMessage = SshStatus.Join(": ", [SshStatus.Key("ssh_files.download_failed", "Download failed"), SshStatus.Literal(ex.Message)]); }
        finally { _busy = false; UpdateControls(); }
    }

    private async Task<bool> ChangeAsync(Func<Task> action)
    {
        if (_busy) return false;
        _listingGeneration++; _listingCache.Clear();
        _busy = true; UpdateControls();
        var completed = false;
        try
        {
            await action();
            StatusMessage = "";
            completed = true;
        }
        catch (Exception ex) { StatusMessage = ex.Message; }
        finally { _busy = false; UpdateControls(); }
        var message = StatusMessage;
        await RefreshAsync();
        if (message.Resolve(_language).Length != 0) StatusMessage = message;
        return completed;
    }
}

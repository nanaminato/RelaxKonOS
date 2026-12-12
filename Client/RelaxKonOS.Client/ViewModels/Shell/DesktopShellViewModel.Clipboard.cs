using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.Client.Localization;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.Client.ViewModels.Shell;

public partial class DesktopShellViewModel
{
    [RelayCommand]
    private async Task CopyDesktopEntryAsync(DesktopFileEntryViewModel? item)
    {
        if (item is null) return;
        var entries = GetDesktopClipboardEntries(item);
        if (entries.Length == 0) return;
        if (!await PublishDesktopClipboardAsync(entries, "common.copy")) return;
        _fileClipboard.Set(entries, RemoteFileClipboardOperation.Copy);
        RecordDesktopFileMenuDiagnostic($"copy stored in desktop clipboard: entry={item.DisplayName}.");
    }

    [RelayCommand]
    private async Task CutDesktopEntryAsync(DesktopFileEntryViewModel? item)
    {
        if (item is null) return;
        var entries = GetDesktopClipboardEntries(item);
        if (entries.Length == 0) return;
        if (!await PublishDesktopClipboardAsync(entries, "common.cut")) return;
        _fileClipboard.Set(entries, RemoteFileClipboardOperation.Cut);
        RecordDesktopFileMenuDiagnostic($"cut stored in desktop clipboard: entry={item.DisplayName}.");
    }

    private FileSystemEntryDto[] GetDesktopClipboardEntries(DesktopFileEntryViewModel item) =>
        item.IsDesktopSelected
            ? DesktopSelectionFor(item).All(value => value is DesktopFileEntryViewModel)
                ? DesktopFiles.Where(file => file.IsDesktopSelected).Select(file => file.Entry).ToArray() : []
            : [item.Entry];

    private async Task<bool> PublishDesktopClipboardAsync(IReadOnlyList<FileSystemEntryDto> entries, string titleKey)
    {
        try
        {
            if (PublishRemoteFilesAsync is not null) await PublishRemoteFilesAsync(entries);
            return true;
        }
        catch (Exception ex)
        {
            RecordDesktopFileMenuDiagnostic($"desktop clipboard publication failed: {ex.Message}");
            if (ex is not OperationCanceledException)
                await ReportDesktopFileErrorAsync(titleKey, "shell.desktop.clipboard_failed");
            return false;
        }
    }

    [RelayCommand]
    private Task PasteDesktopAsync(DesktopFileEntryViewModel? item = null) => PasteDesktopEntryAsync(item);

    private async Task PasteDesktopEntryAsync(DesktopFileEntryViewModel? item)
    {
        if (_sshDesktop.IsConnected) return;
        var targetDirectory = item is { IsDirectory: true } ? item.Entry.Path : _desktopPath;
        if (string.IsNullOrWhiteSpace(targetDirectory))
        {
            RecordDesktopFileMenuDiagnostic("desktop paste stopped: target directory unavailable.");
            return;
        }

        try
        {
            var entries = _fileClipboard.Entries;
            var operation = _fileClipboard.Operation;
            var snapshot = await (ReadHostFileClipboardAsync?.Invoke()
                ?? Task.FromResult(new HostFileClipboardSnapshot(false, Array.Empty<LocalUploadSource>())));
            if (!ReferenceEquals(entries, _fileClipboard.Entries) || operation != _fileClipboard.Operation)
                return;
            if (snapshot.Files.Count > 0 && !snapshot.IsRemoteCopy)
            {
                await PasteHostFilesToDesktopAsync(targetDirectory, snapshot.Files);
                return;
            }
            if (entries.Count == 0 || (!snapshot.IsRemoteCopy && ReadHostFileClipboardAsync is not null))
            {
                RecordDesktopFileMenuDiagnostic("desktop paste stopped: clipboard has no files.");
                return;
            }
            await PasteRemoteDesktopEntryAsync(targetDirectory, entries, operation);
        }
        catch (Exception ex)
        {
            RecordDesktopFileMenuDiagnostic($"desktop paste failed: {ex.GetType().Name}: {ex.Message}");
            if (ex is not OperationCanceledException)
                await ReportDesktopFileErrorAsync("common.paste", "shell.desktop.paste_failed");
        }
    }

    private async Task PasteRemoteDesktopEntryAsync(string targetDirectory,
        IReadOnlyList<FileSystemEntryDto> entries, RemoteFileClipboardOperation operation)
    {
        RecordDesktopFileMenuDiagnostic($"desktop paste started: clipboardItems={entries.Count}, operation={operation}.");
        var cut = operation == RemoteFileClipboardOperation.Cut;
        var completed = 0;
        var changed = false;
        try
        {
            foreach (var entry in entries)
            {
                var destination = CombineRemotePath(targetDirectory, entry.Name);
                if (PathEquals(entry.Path, destination))
                {
                    if (cut)
                    {
                        completed++;
                        continue;
                    }
                    destination = await GetAvailableDesktopCopyPathAsync(targetDirectory, entry.Name);
                }
                if (cut)
                    await _files.MoveAsync(entry.Path, destination, overwrite: false);
                else
                    await _files.CopyAsync(entry.Path, destination, overwrite: false);
                completed++;
                changed = true;
            }
        }
        finally
        {
            // Consume only confirmed moves from the original selection, even if a later move failed.
            if (cut && completed > 0 && ReferenceEquals(entries, _fileClipboard.Entries) && operation == _fileClipboard.Operation)
            {
                if (completed == entries.Count) _fileClipboard.Clear();
                else _fileClipboard.Set(entries.Skip(completed).ToArray(), operation);
            }
            if (changed) await LoadDesktopFilesAsync();
        }
        RecordDesktopFileMenuDiagnostic("desktop paste completed.");
    }

    private async Task PasteHostFilesToDesktopAsync(string targetDirectory, IReadOnlyList<LocalUploadSource> sources)
    {
        if (PasteHostFilesAsync is null) throw new InvalidOperationException("Desktop file transfer is unavailable.");
        await PasteHostFilesAsync(targetDirectory, sources);
    }

    private static string CombineRemotePath(string directory, string name)
    {
        var separator = directory.Contains('\\') ? '\\' : '/';
        var trimmed = directory.TrimEnd('\\', '/');
        return trimmed.Length == 0 ? separator + name : trimmed + separator + name;
    }

    private static bool PathEquals(string first, string second) => string.Equals(
        first.TrimEnd('\\', '/'), second.TrimEnd('\\', '/'),
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private async Task<string> GetAvailableDesktopCopyPathAsync(string directory, string name)
    {
        var baseName = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (var index = 1; ; index++)
        {
            var candidateName = $"{baseName} ({index}){extension}";
            var candidatePath = CombineRemotePath(directory, candidateName);
            if (await _files.GetInfoAsync(candidatePath) is null)
                return candidatePath;
        }
    }
}

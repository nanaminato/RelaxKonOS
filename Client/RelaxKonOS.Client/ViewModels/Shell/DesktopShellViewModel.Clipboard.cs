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
        if (!await PublishDesktopClipboardAsync(entries)) return;
        _fileClipboard.Set(entries, RemoteFileClipboardOperation.Copy);
        RecordDesktopFileMenuDiagnostic($"copy stored in desktop clipboard: entry={item.DisplayName}.");
    }

    [RelayCommand]
    private async Task CutDesktopEntryAsync(DesktopFileEntryViewModel? item)
    {
        if (item is null) return;
        var entries = GetDesktopClipboardEntries(item);
        if (entries.Length == 0) return;
        if (!await PublishDesktopClipboardAsync(entries)) return;
        _fileClipboard.Set(entries, RemoteFileClipboardOperation.Cut);
        RecordDesktopFileMenuDiagnostic($"cut stored in desktop clipboard: entry={item.DisplayName}.");
    }

    private FileSystemEntryDto[] GetDesktopClipboardEntries(DesktopFileEntryViewModel item) =>
        item.IsDesktopSelected
            ? DesktopSelectionFor(item).All(value => value is DesktopFileEntryViewModel)
                ? DesktopFiles.Where(file => file.IsDesktopSelected).Select(file => file.Entry).ToArray() : []
            : [item.Entry];

    private async Task<bool> PublishDesktopClipboardAsync(IReadOnlyList<FileSystemEntryDto> entries)
    {
        try
        {
            if (PublishRemoteFilesAsync is not null) await PublishRemoteFilesAsync(entries);
            return true;
        }
        catch (Exception ex)
        {
            RecordDesktopFileMenuDiagnostic($"desktop clipboard publication failed: {ex.Message}");
            if (ShowDesktopPasteErrorAsync is not null)
                await ShowDesktopPasteErrorAsync(LocalizedText.Format("explorer.status.copy_failed", ex.Message));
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
            var snapshot = await (ReadHostFileClipboardAsync?.Invoke()
                ?? Task.FromResult(new HostFileClipboardSnapshot(false, Array.Empty<LocalUploadSource>())));
            if (snapshot.Files.Count > 0 && !snapshot.IsRemoteCopy)
            {
                await PasteHostFilesToDesktopAsync(targetDirectory, snapshot.Files);
                return;
            }
            if (!_fileClipboard.HasEntries || (!snapshot.IsRemoteCopy && ReadHostFileClipboardAsync is not null))
            {
                RecordDesktopFileMenuDiagnostic("desktop paste stopped: clipboard has no files.");
                return;
            }
            await PasteRemoteDesktopEntryAsync(targetDirectory);
        }
        catch (Exception ex)
        {
            RecordDesktopFileMenuDiagnostic($"desktop paste failed: {ex.GetType().Name}: {ex.Message}");
            if (ShowDesktopPasteErrorAsync is not null)
                await ShowDesktopPasteErrorAsync(LocalizedText.Format("explorer.status.upload_failed", ex.Message));
        }
    }

    private async Task PasteRemoteDesktopEntryAsync(string targetDirectory)
    {
        RecordDesktopFileMenuDiagnostic($"desktop paste started: clipboardItems={_fileClipboard.Entries.Count}, operation={_fileClipboard.Operation}.");

        try
        {
            foreach (var entry in _fileClipboard.Entries)
            {
                var destination = CombineRemotePath(targetDirectory, entry.Name);
                if (PathEquals(entry.Path, destination))
                {
                    // Copying to the same Desktop should behave like a desktop file manager,
                    // producing a sibling copy instead of silently doing nothing.
                    if (_fileClipboard.Operation == RemoteFileClipboardOperation.Cut)
                        continue;
                    destination = await GetAvailableDesktopCopyPathAsync(targetDirectory, entry.Name);
                }
                if (_fileClipboard.Operation == RemoteFileClipboardOperation.Cut)
                    await _files.MoveAsync(entry.Path, destination, overwrite: false);
                else
                    await _files.CopyAsync(entry.Path, destination, overwrite: false);
            }

            if (_fileClipboard.Operation == RemoteFileClipboardOperation.Cut)
                _fileClipboard.Clear();
            RefreshDesktop();
            RecordDesktopFileMenuDiagnostic("desktop paste completed and refresh requested.");
        }
        catch (Exception ex)
        {
            RecordDesktopFileMenuDiagnostic($"desktop paste failed: {ex.GetType().Name}: {ex.Message}");
        }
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

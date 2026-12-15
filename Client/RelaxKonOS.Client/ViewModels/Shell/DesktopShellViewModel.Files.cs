using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.Workspace;

namespace RelaxKonOS.Client.ViewModels.Shell;

public partial class DesktopShellViewModel
{
    // The shell supplies these UI callbacks. Keeping prompts and picker controls out of this
    // view-model lets the actual filesystem operations be shared by desktop context-menu items.
    public Func<string, string, string, Task<bool>>? RequestDesktopConfirmAsync { get; set; }
    public Func<string, Task<string?>>? RequestDesktopFolderNameAsync { get; set; }
    public Func<FileSystemEntryDto, Task<string?>>? RequestDesktopRenameAsync { get; set; }
    public Func<IReadOnlyList<ApplicationInfo>, string, Task<OpenWithChoice?>>? RequestDesktopOpenWithAsync { get; set; }
    public Func<FilePropertiesDto, Task>? ShowDesktopPropertiesAsync { get; set; }
    public Func<Task<HostFileClipboardSnapshot>>? ReadHostFileClipboardAsync { get; set; }
    public Func<IReadOnlyList<FileSystemEntryDto>, Task>? PublishRemoteFilesAsync { get; set; }
    public Func<string, IReadOnlyList<LocalUploadSource>, Task>? PasteHostFilesAsync { get; set; }
    public Func<string, string, Task>? ShowDesktopFileErrorAsync { get; set; }

    private Task ReportDesktopFileErrorAsync(string titleKey, string messageKey) =>
        ShowDesktopFileErrorAsync?.Invoke(LocalizedText.Get(titleKey), LocalizedText.Get(messageKey)) ?? Task.CompletedTask;

    [RelayCommand]
    private void OpenDesktopFolder()
    {
        if (!string.IsNullOrWhiteSpace(_desktopPath))
            _applications.Activate(new AppActivationRequest(RelaxKonOsActivationUris.ExplorerPath(_desktopPath)));
    }

    private bool IsCurrentFileDesktop(DesktopOwner owner) =>
        !owner.Ssh && _session.State == AuthSessionState.Authenticated &&
        owner == CurrentDesktopOwner && (_desktopOwner is null || _desktopOwner == owner);

    [RelayCommand]
    private async Task DeleteDesktopItemsAsync(object? item)
    {
        var selected = item is null ? DesktopItems.Where(IsDesktopItemSelected).ToArray() : DesktopSelectionFor(item);
        if (selected.Length == 0) return;
        var files = selected.OfType<DesktopFileEntryViewModel>().ToArray();
        var owner = CurrentDesktopOwner;
        if (files.Length > 0)
        {
            if (RequestDesktopConfirmAsync is null || !IsCurrentFileDesktop(owner)) return;
            var names = string.Join("\n", files.Select(file => file.DisplayName));
            var shortcuts = selected.Select(value => value switch
            {
                AppEntryViewModel app => app.DisplayName,
                ShortcutEntryViewModel shortcut => shortcut.DisplayName,
                _ => null,
            }).OfType<string>().ToArray();
            var message = shortcuts.Length == 0
                ? LocalizedText.Format("shell.desktop.delete_selection", names)
                : LocalizedText.Format("shell.desktop.delete_mixed", names, string.Join("\n", shortcuts));
            var delete = T("common.delete", "Delete");
            if (!await RequestDesktopConfirmAsync(delete, message, delete)) return;
        }
        try
        {
            foreach (var file in files)
            {
                if (!IsCurrentFileDesktop(owner) || !DesktopFiles.Contains(file)) return;
                await _files.DeleteAsync(file.Entry.Path);
                if (!IsCurrentFileDesktop(owner)) return;
                DesktopFiles.Remove(file);
            }
            if (selected.Any(value => value is ShortcutEntryViewModel)) ++_shortcutLoadGeneration;
            foreach (var shortcut in selected.OfType<ShortcutEntryViewModel>())
            {
                _shortcuts.Delete(shortcut.Shortcut.Id);
                foreach (var existing in DesktopShortcuts.Where(value => value.Shortcut.Id == shortcut.Shortcut.Id).ToArray()) DesktopShortcuts.Remove(existing);
            }
            var appIds = selected.OfType<AppEntryViewModel>().Select(app => app.Id.Value).ToHashSet(StringComparer.Ordinal);
            if (appIds.Count > 0)
            {
                var remaining = (_settings.VisibleAppIds.Count == 0 ? _allApplications.Select(app => app.Id.Value) : _settings.VisibleAppIds)
                    .Where(id => !appIds.Contains(id)).ToList();
                _settings.VisibleAppIds = remaining;
                if (remaining.Count == 0) _settings.ShowBuiltInApps = false;
                foreach (var app in DesktopIcons.Where(app => appIds.Contains(app.Id.Value)).ToArray()) DesktopIcons.Remove(app);
                await SavePreferencesFireAndForgetAsync();
            }
            if (files.Length > 0 && !IsCurrentFileDesktop(owner)) return;
            if (files.Length > 0) await LoadDesktopFilesAsync();
            RefreshDesktopItems();
        }
        catch (Exception exception)
        {
            // Reconcile a partially completed file batch; never retry an uncertain delete.
            if (files.Length > 0)
            {
                if (!IsCurrentFileDesktop(owner)) return;
                await LoadDesktopFilesAsync();
                if (!IsCurrentFileDesktop(owner)) return;
            }
            if (exception is not OperationCanceledException)
                await ReportDesktopFileErrorAsync("common.delete", "shell.desktop.delete_failed");
        }
    }

    [RelayCommand]
    private async Task OpenDesktopEntryAsync(DesktopFileEntryViewModel? item)
    {
        if (item is null)
        {
            RecordDesktopFileMenuDiagnostic("open command ignored: entry was null.");
            return;
        }

        if (item.IsDirectory)
        {
            var folderResult = _applications.Activate(new AppActivationRequest(RelaxKonOsActivationUris.ExplorerPath(item.Entry.Path)));
            RecordDesktopFileMenuDiagnostic($"folder open result: entry={item.DisplayName}, result={folderResult.Status}, target={folderResult.TargetAppId?.Value ?? "<none>"}.");
            return;
        }

        var extension = Path.GetExtension(item.Entry.Name);
        var defaultAppId = string.IsNullOrEmpty(extension) ? null : _defaultApps.Resolve(extension);
        AppId? defaultAppIdTyped = defaultAppId is null ? null : new AppId(defaultAppId);
        var opener = defaultAppId is not null && _applications.SupportsFile(new AppId(defaultAppId), item.Entry.Path)
            ? new AppId(defaultAppId)
            : _applications.FileOpenersForPath(item.Entry.Path).FirstOrDefault()?.Id;

        // 用户显式绑定（设置页自由添加的未知扩展名）但应用未声明支持时：若该应用 SupportsTextFiles
        // 且文件经 MIME/字节判定是文本，则用 OpenFileAsText 绕过 Manifest 校验——保持绑定的权威性。
        AppActivationResult? userBoundResult = null;
        if (opener is null && defaultAppIdTyped.HasValue)
        {
            var boundAppId = defaultAppIdTyped.Value;
            if (_applications.GetManifest(boundAppId) is { SupportsTextFiles: true })
            {
                var isTextBound = _textSniffer.IsTextByMimeType(item.Entry.MimeType);
                RecordDesktopFileMenuDiagnostic($"user-bound text sniff (mimeType fast path): entry={item.DisplayName}, bound={boundAppId.Value}, mime={item.Entry.MimeType ?? "<null>"}, isText={isTextBound}.");
                if (!isTextBound)
                {
                    isTextBound = await _textSniffer.IsTextFileAsync(item.Entry.Path);
                    RecordDesktopFileMenuDiagnostic($"user-bound text sniff (byte fallback): entry={item.DisplayName}, bound={boundAppId.Value}, isText={isTextBound}.");
                }
                if (isTextBound)
                {
                    userBoundResult = _applications.OpenFileAsText(boundAppId, item.Entry.Path)
                        ? new AppActivationResult(AppActivationStatus.Activated, boundAppId)
                        : new AppActivationResult(AppActivationStatus.Unavailable, boundAppId);
                }
            }
        }

        var userBoundTextFallback = userBoundResult is not null;
        RecordDesktopFileMenuDiagnostic(
            $"file open requested: entry={item.DisplayName}, extension={extension}, default={defaultAppId ?? "<none>"}, selected={opener?.Value ?? "<none>"}, userBoundTextFallback={userBoundTextFallback}.");
        if (userBoundResult is { } userBoundActivationResult)
        {
            RecordDesktopFileMenuDiagnostic($"user-bound text fallback open result: entry={item.DisplayName}, result={userBoundActivationResult.Status}, target={userBoundActivationResult.TargetAppId?.Value ?? "<none>"}.");
            return;
        }
        if (opener is not null)
        {
            var result = _applications.Activate(new AppActivationRequest(RelaxKonOsActivationUris.OpenFile(opener.Value, item.Entry.Path)));
            RecordDesktopFileMenuDiagnostic($"file open result: entry={item.DisplayName}, result={result.Status}, target={result.TargetAppId?.Value ?? "<none>"}.");
            return;
        }

        // 没有任何应用显式声明支持该扩展名：先尝试服务端已返回的 MIME 快速判断，
        // 无法判断时再退化读字节嗅探；是文本就用默认文本编辑器（首个 SupportsTextFiles 应用）兜底打开。
        // 双击路径不弹"打开方式"对话框以避免打断流。
        if (_applications.TextFileOpeners.Count == 0)
        {
            RecordDesktopFileMenuDiagnostic("file open stopped: no compatible opener and no text-capable fallback registered.");
            return;
        }
        var isText = _textSniffer.IsTextByMimeType(item.Entry.MimeType);
        RecordDesktopFileMenuDiagnostic($"text sniff (mimeType fast path): entry={item.DisplayName}, mime={item.Entry.MimeType ?? "<null>"}, isText={isText}.");
        if (!isText)
        {
            isText = await _textSniffer.IsTextFileAsync(item.Entry.Path);
            RecordDesktopFileMenuDiagnostic($"text sniff (byte fallback): entry={item.DisplayName}, isText={isText}.");
        }
        if (!isText)
        {
            RecordDesktopFileMenuDiagnostic("file open stopped: no compatible opener and content sniff rejected text fallback.");
            return;
        }
        var textOpener = _applications.TextFileOpeners[0].Id;
        var textResult = _applications.OpenFileAsText(textOpener, item.Entry.Path)
            ? new AppActivationResult(AppActivationStatus.Activated, textOpener)
            : new AppActivationResult(AppActivationStatus.Unavailable, textOpener);
        RecordDesktopFileMenuDiagnostic($"text fallback open result: entry={item.DisplayName}, result={textResult.Status}, target={textResult.TargetAppId?.Value ?? "<none>"}.");
    }

    [RelayCommand]
    private async Task OpenDesktopEntryWithAsync(DesktopFileEntryViewModel? item)
    {
        if (item is null)
        {
            RecordDesktopFileMenuDiagnostic("open-with command ignored: entry was null.");
            return;
        }
        if (item.IsDirectory)
        {
            await OpenDesktopEntryAsync(item);
            return;
        }

        var openers = _applications.FileOpenersForPath(item.Entry.Path);
        RecordDesktopFileMenuDiagnostic($"open-with requested: entry={item.DisplayName}, candidates={openers.Count}, dialogAvailable={RequestDesktopOpenWithAsync is not null}.");

        // 没有任何应用显式声明支持时：先 MIME 快速判断，无法判断再退化嗅探字节；
        // 是文本就把 SupportsTextFiles 应用（Notepad/CodeEditor）作为 fallback 候选加入"打开方式"列表。
        if (openers.Count == 0 && _applications.TextFileOpeners.Count > 0)
        {
            var isText = _textSniffer.IsTextByMimeType(item.Entry.MimeType);
            RecordDesktopFileMenuDiagnostic($"open-with text sniff (mimeType fast path): entry={item.DisplayName}, mime={item.Entry.MimeType ?? "<null>"}, isText={isText}.");
            if (!isText)
            {
                isText = await _textSniffer.IsTextFileAsync(item.Entry.Path);
                RecordDesktopFileMenuDiagnostic($"open-with text sniff (byte fallback): entry={item.DisplayName}, isText={isText}.");
            }
            if (isText)
                openers = _applications.TextFileOpeners;
        }

        if (openers.Count == 0 || RequestDesktopOpenWithAsync is null)
        {
            RecordDesktopFileMenuDiagnostic("open-with stopped: no compatible opener or no dialog callback.");
            return;
        }

        var choice = await RequestDesktopOpenWithAsync(openers, Path.GetExtension(item.Entry.Name));
        if (choice is null)
        {
            RecordDesktopFileMenuDiagnostic("open-with cancelled.");
            return;
        }

        var selectedApplication = choice.ApplicationId;
        var extension = Path.GetExtension(item.Entry.Name);
        if (choice.SetAsDefault && !string.IsNullOrWhiteSpace(extension))
            await SaveDesktopDefaultAppAsync(extension, selectedApplication);

        // 用户选中的可能是 SupportsTextFiles 应用但未声明该扩展名（如 .enabled → Notepad）。
        // 若走 relaxkonos://file/open 路由会被 ApplicationManager.OpenFile 的 SupportsFile 校验拦截，
        // 这里分流：选中的应用是 TextFileOpeners 之一时用 OpenFileAsText 绕过校验。
        var appId = new AppId(selectedApplication);
        var isTextFallbackChoice = _applications.TextFileOpeners.Any(o => o.Id == appId)
            && !_applications.SupportsFile(appId, item.Entry.Path);
        var result = isTextFallbackChoice
            ? (_applications.OpenFileAsText(appId, item.Entry.Path)
                ? new AppActivationResult(AppActivationStatus.Activated, appId)
                : new AppActivationResult(AppActivationStatus.Unavailable, appId))
            : _applications.Activate(new AppActivationRequest(
                RelaxKonOsActivationUris.OpenFile(appId, item.Entry.Path)));
        RecordDesktopFileMenuDiagnostic($"open-with result: entry={item.DisplayName}, app={selectedApplication}, textFallback={isTextFallbackChoice}, result={result.Status}.");
    }

    [RelayCommand]
    private async Task CreateDesktopFolderAsync()
    {
        var directory = _desktopPath;
        var owner = CurrentDesktopOwner;
        bool Current() => IsCurrentFileDesktop(owner) && directory == _desktopPath;
        if (!Current() || RequestDesktopFolderNameAsync is null) return;
        if (string.IsNullOrWhiteSpace(directory))
        {
            await ReportDesktopFileErrorAsync("explorer.new_folder", "shell.desktop.create_folder_failed");
            return;
        }

        var name = await RequestDesktopFolderNameAsync(directory);
        if (!Current() || string.IsNullOrWhiteSpace(name) || !ExplorerPath.IsValidName(name, directory)) return;
        try
        {
            await _files.CreateDirectoryAsync(ExplorerPath.Combine(directory, name));
            if (Current()) await LoadDesktopFilesAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            RecordDesktopFileMenuDiagnostic($"create folder failed: {ex.GetType().Name}");
            if (Current()) await ReportDesktopFileErrorAsync("explorer.new_folder", "shell.desktop.create_folder_failed");
        }
    }

    [RelayCommand]
    private async Task RenameDesktopEntryAsync(DesktopFileEntryViewModel? item)
    {
        if (item is null || RequestDesktopRenameAsync is null) return;

        var owner = CurrentDesktopOwner;
        if (!IsCurrentFileDesktop(owner) || !DesktopFiles.Contains(item)) return;
        var newName = await RequestDesktopRenameAsync(item.Entry);
        if (!IsCurrentFileDesktop(owner) || !DesktopFiles.Contains(item) ||
            string.IsNullOrWhiteSpace(newName) || !ExplorerPath.IsValidName(newName, item.Entry.Path) ||
            string.Equals(newName, item.Entry.Name, StringComparison.Ordinal))
            return;

        try
        {
            await _files.RenameAsync(item.Entry.Path, newName);
            if (IsCurrentFileDesktop(owner)) await LoadDesktopFilesAsync();
            RecordDesktopFileMenuDiagnostic($"rename completed: entry={item.DisplayName}, newName={newName}.");
        }
        catch (Exception ex)
        {
            RecordDesktopFileMenuDiagnostic($"rename failed: entry={item.DisplayName}, error={ex.GetType().Name}: {ex.Message}");
            if (ex is not OperationCanceledException && IsCurrentFileDesktop(owner))
                await ReportDesktopFileErrorAsync("common.rename", "shell.desktop.rename_failed");
        }
    }

    [RelayCommand]
    private async Task ShowDesktopEntryPropertiesAsync(DesktopFileEntryViewModel? item)
    {
        if (item is null || ShowDesktopPropertiesAsync is null)
        {
            RecordDesktopFileMenuDiagnostic($"properties stopped: entryAvailable={item is not null}, dialogAvailable={ShowDesktopPropertiesAsync is not null}.");
            return;
        }
        RecordDesktopFileMenuDiagnostic($"properties requested: entry={item.DisplayName}.");
        try
        {
            var properties = await _files.GetPropertiesAsync(item.Entry.Path);
            if (properties is not null)
            {
                RecordDesktopFileMenuDiagnostic("properties loaded; showing dialog.");
                await ShowDesktopPropertiesAsync(properties);
            }
            else
            {
                RecordDesktopFileMenuDiagnostic("properties stopped: entry no longer exists.");
                await ReportDesktopFileErrorAsync("explorer.properties", "shell.desktop.missing");
            }
        }
        catch (Exception ex)
        {
            RecordDesktopFileMenuDiagnostic($"properties failed: entry={item.DisplayName}, error={ex.GetType().Name}: {ex.Message}");
            if (ex is not OperationCanceledException)
                await ReportDesktopFileErrorAsync("explorer.properties", "shell.desktop.properties_failed");
        }
    }

    public void RecordDesktopFileMenuDiagnostic(string message) =>
        _activationDiagnostics.Record($"Desktop file context: {message}");

    /// <summary>Used by the desktop-owned properties window to persist POSIX permission edits.</summary>
    public Task<FilePropertiesDto> SetDesktopUnixPermissionsAsync(string path, int unixMode, bool recursive) =>
        _files.SetUnixPermissionsAsync(path, unixMode, recursive);

    [RelayCommand]
    private void ShowDesktopEntryInExplorer(DesktopFileEntryViewModel? item)
    {
        if (item is null) return;
        var path = item.IsDirectory ? item.Entry.Path : Path.GetDirectoryName(item.Entry.Path);
        if (!string.IsNullOrWhiteSpace(path))
            _applications.Activate(new AppActivationRequest(RelaxKonOsActivationUris.ExplorerPath(path)));
    }

    private string? _desktopPath;
    private readonly record struct DesktopOwner(string? Service, Guid? Workspace, Guid? Login, bool Ssh);
    private DesktopOwner CurrentDesktopOwner => new(_session.ServiceId, _session.CurrentWorkspace?.Id, _session.CurrentSession?.Id, _sshDesktop.IsConnected);
    private DesktopOwner? _desktopOwner;

    private bool ResetDesktopOwner(DesktopOwner owner)
    {
        if (_desktopOwner == owner) return false;
        _desktopOwner = owner;
        _desktopPath = null;
        DesktopFiles.Clear();
        DesktopShortcuts.Clear();
        return true;
    }

    private async Task LoadDesktopFilesAsync()
    {
        var generation = ++_desktopFileLoadGeneration;
        var owner = CurrentDesktopOwner;
        if (ResetDesktopOwner(owner)) RefreshDesktopItems();
        bool Current() => generation == _desktopFileLoadGeneration && owner == CurrentDesktopOwner &&
            !_sshDesktop.IsConnected && _session.State == AuthSessionState.Authenticated;
        if (_sshDesktop.IsConnected || _session.State != AuthSessionState.Authenticated)
        {
            _desktopPath = null;
            DesktopFiles.Clear();
            RefreshDesktopItems();
            return;
        }

        try
        {
            var locations = await _files.GetSpecialLocationsAsync();
            var desktop = locations.FirstOrDefault(location => location.Kind == SpecialFolderKind.Desktop);
            if (!Current()) return;

            _desktopPath = desktop?.Path;
            if (desktop is null)
            {
                DesktopFiles.Clear();
                RefreshDesktopItems();
                return;
            }

            var directory = await _files.GetDirectoryAsync(desktop.Path);
            if (!Current()) return;

            var showFiles = _settings.ShowServerDesktopFiles;
            var showShortcuts = _settings.ShowServerDesktopShortcuts;

            // Only identical entries in this login can keep their controls and selection.
            var retained = DesktopFiles.DistinctBy(file => file.Entry).ToDictionary(file => file.Entry);
            var entries = directory.Directories
                .Concat(directory.Files.Select(file => new FileSystemEntryDto(
                    file.Path, file.Name, file.Size, FileSystemEntryType.File, file.Created, file.Modified,
                    file.Accessed, file.IsHidden, file.IsSystem, file.MimeType)))
                .Where(entry => !entry.IsHidden)
                // ── 根据桌面显示配置过滤服务器桌面文件 ──
                .Where(entry =>
                {
                    var isShortcut = entry.Type == FileSystemEntryType.File
                                     && ShellSettings.IsShortcutFile(entry.Name);
                    if (isShortcut) return showShortcuts;
                    return showFiles;
                })
                .OrderByDescending(entry => entry.Type is FileSystemEntryType.Directory or FileSystemEntryType.Drive)
                .ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(entry => retained.TryGetValue(entry, out var existing) ? existing : new DesktopFileEntryViewModel(entry))
                .ToList();

            if (DesktopFiles.SequenceEqual(entries)) return;
            DesktopFiles.Clear();
            foreach (var entry in entries) DesktopFiles.Add(entry);
            RefreshDesktopItems();
        }
        catch
        {
            // The app launcher remains usable if a server has no Desktop directory or does not
            // permit it. A later refresh retries the request without surfacing a shell-level error.
            if (Current())
            {
                _desktopPath = null;
                DesktopFiles.Clear();
                RefreshDesktopItems();
            }
        }
    }

    private async Task SaveDesktopDefaultAppAsync(string extension, string applicationId)
    {
        var mappings = _defaultApps.Snapshot
            .Where(mapping => !mapping.Scheme.Equals(extension, StringComparison.OrdinalIgnoreCase))
            .Append(new DefaultAppMappingDto(extension, applicationId))
            .ToArray();
        _defaultApps.SetMappings(mappings);

        if (_session is not { State: AuthSessionState.Authenticated, EffectiveBaseUrl: { } url, Tokens: { } tokens, CurrentWorkspace: { } workspace })
            return;
        await _settingsClient.SaveAsync(url, tokens.AccessToken, workspace.Id, _settings.ToPreferences(mappings));
    }
}

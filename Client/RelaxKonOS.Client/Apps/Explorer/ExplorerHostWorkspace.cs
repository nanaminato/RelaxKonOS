using RelaxKonOS.UI.FileBrowser;
using RelaxKonOS.Client.Services.WorkspaceSettings;
using System.Text.Json;
using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.Client.Services.AppSettings;
using RelaxKonOS.Protocol.AppSettings;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using RelaxKonOS.Client.Apps.Explorer.ViewModels;
using RelaxKonOS.Client.Apps.Explorer.Views;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Apps.Settings;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.UserExecution;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.Primitives;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Runtime;
using RelaxKonOS.WindowManager;
using AppContext = RelaxKonOS.AppSDK.AppContext;
using Rect = RelaxKonOS.Core.Primitives.Rect;
using Size = RelaxKonOS.Core.Primitives.Size;

namespace RelaxKonOS.Client.Apps.Explorer;

/// <summary>Composes Explorer with the authenticated desktop file services.</summary>
internal sealed partial class ExplorerHostWorkspace
{
    private readonly Dictionary<ManagedWindow, ExplorerViewModel> _windows = [];
    private sealed record AdministratorCredentials(string Username, string Password);
    // Activation is dispatched after Activate creates a multi-window app. Keep the startup
    // task so an activation path cannot be overtaken by the default "Computer" navigation.
    private readonly Dictionary<ManagedWindow, Task> _initializations = [];
    internal bool TryNavigate(ManagedWindow? window, string path)
    {
        if (window is null || !_windows.TryGetValue(window, out var model)) return false;
        _ = NavigateAfterInitializationAsync(model, _initializations.GetValueOrDefault(window), path);
        return true;
    }

    internal ManagedWindow? Open(AppContext context, string? initialPath,
        ExplorerPackageViews views, Func<string, IExplorerWindowPresentation, ManagedWindow> showWindow)
    {
        var session = context.Services.GetService(typeof(IAuthSession)) as IAuthSession;
        var client = context.Services.GetService(typeof(IExplorerClient)) as IExplorerClient;

        if (session is null || client is null || session.State != AuthSessionState.Authenticated)
            return null;

        var clipboard = context.Services.GetService(typeof(IRemoteFileClipboard)) as IRemoteFileClipboard;
        var windowTabs = views.CreateTabs(ExplorerBreadcrumb.IsRoot);
        var viewModel = new ExplorerViewModel(client, fileClipboard: clipboard, windowTabs: windowTabs)
        {
            FileListCacheScope = () => session.State == AuthSessionState.Authenticated
                ? $"{session.ServiceId}\n{session.CurrentUser?.Id}\n{session.CurrentWorkspace?.Id}\n{session.CurrentSession?.Id}" : null,
        };
        void InvalidateSessionCache(object? sender, AuthSessionStateChangedEventArgs change) =>
            Dispatcher.UIThread.Post(viewModel.InvalidateFileListCache);
        session.StateChanged += InvalidateSessionCache;
        // 大文件走分块上传会话；未注册时全部退回单发路由（仍可传，只是传不了大文件）。
        viewModel.LargeFileUploader = context.Services.GetService(typeof(Uploads.ILargeFileUploader)) as Uploads.ILargeFileUploader;
        WireDialogs(context, viewModel, client, views);
        var operations = context.Services.GetService(typeof(ExplorerOperationCenter)) as ExplorerOperationCenter;
        if (operations is not null)
        {
            ConfigureOperationsWindow(context.WindowManager, operations);
            viewModel.QueueOperationAsync = operations.SubmitAsync;
            operations.RequestArchivePasswordAsync = (invalid, ct) => RequestArchivePasswordAsync(context, null, invalid, ct);
            viewModel.QueueUpload = operations.QueueUpload;
            viewModel.QueueDownload = operations.QueueDownload;
            viewModel.ShowFileOperations = operations.Show;
            operations.ElevateAsync = (issue, kind) => RequestOperationElevationAsync(context, client,
                new[] { ExplorerPath.Parent(issue.SourcePath), issue.DestinationPath is null ? null : ExplorerPath.Parent(issue.DestinationPath) }
                    .OfType<string>().Distinct().ToArray(),
                kind == FileOperationKind.Copy ? FileElevationCapability.Copy : kind == FileOperationKind.Move ? FileElevationCapability.Move : FileElevationCapability.Delete);
            _ = operations.RestoreAsync();
        }
        var view = views.CreateBrowser(viewModel);
        var window = showWindow(LocalizedText.Get("application.relaxkonos.explorer.display_name"),
            new ExplorerWindowPresentation(view, viewModel));
        window.CanCloseAsync = viewModel.CanCloseWindowAsync;
        var cloudBrowser = views.CreateCloudBrowser(CloudProtocolText.Name, FileTransferMetrics.FormatBytes);
        var cloudConfigurations = new Dictionary<Guid, (ManagedWindow Window, CloudConnectionView Form)>();
        var cloudDiscovery = new CancellationTokenSource();
        var cloudClient = client as ExplorerClient;
        IUsageMemoryScope? cloudScope = null;
        if (cloudClient is not null)
        {
            view.SetCloudBrowser(cloudBrowser.Content, connection =>
            {
                cloudScope = UsageMemoryStore.Capture(context);
                return cloudBrowser.OpenAsync(new ExplorerCloudSource(cloudClient, cloudScope), connection);
            });
            cloudBrowser.CloseRequested += (_, _) => view.CloseCloudStorage();
            cloudBrowser.ConnectionsChanged += view.SetCloudAccounts;
            cloudBrowser.RequestConfirmAsync = (title, message, label) =>
                viewModel.RequestConfirmAsync?.Invoke(title, message, label) ?? Task.FromResult(false);
        }
        async Task DiscoverCloudStorageAsync(CancellationToken ct)
        {
            if (cloudClient is null || session.State != AuthSessionState.Authenticated) return;
            try
            {
                var sources = await cloudClient.CloudConnectionsAsync(ct);
                if (!ct.IsCancellationRequested) view.SetCloudAccounts(sources);
            }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException
                or RelaxKonOsAuthException or JsonException or OperationCanceledException)
            {
                if (!ct.IsCancellationRequested) view.SetCloudAccounts(null);
            }
        }
        void RefreshCloudSession(object? sender, AuthSessionStateChangedEventArgs change) =>
            Dispatcher.UIThread.Post(() =>
            {
                if (cloudDiscovery.IsCancellationRequested) return;
                cloudDiscovery.Cancel();
                cloudDiscovery.Dispose();
                cloudDiscovery = new CancellationTokenSource();
                CloseCloudConfigurations();
                cloudBrowser.Reset();
                cloudScope = null;
                view.SetCloudAccounts(null);
                view.CloseCloudStorage();
                _ = DiscoverCloudStorageAsync(cloudDiscovery.Token);
            });
        session.StateChanged += RefreshCloudSession;
        _ = DiscoverCloudStorageAsync(cloudDiscovery.Token);
        void CloseCloudConfigurations()
        {
            foreach (var configuration in cloudConfigurations.Values.ToArray())
                context.WindowManager.ForceClose(configuration.Window);
        }
        cloudBrowser.ConfigurationRequested += (source, rejected) =>
        {
            if (cloudClient is null) return;
            var key = source?.Id ?? Guid.Empty;
            if (cloudConfigurations.TryGetValue(key, out var existing))
            {
                if (rejected) existing.Form.ShowCredentialWarning();
                else context.WindowManager.Focus(existing.Window);
                return;
            }
            var form = new CloudConnectionView();
            form.Initialize(cloudClient, source, rejected);
            var title = source is null ? LocalizedText.Get("explorer.cloud.add")
                : LocalizedText.Format("explorer.cloud.edit_named", source.Name);
            var configuration = context.ShowWindow(title,
                form, bounds: new Rect(0, 0, 560, 620), canMaximize: false);
            cloudConfigurations.Add(key, (configuration, form));
            form.CloseRequested += () => context.WindowManager.Close(configuration);
            form.Saved += id =>
            {
                context.WindowManager.Close(configuration);
                if (view.IsCloudStorageOpen) _ = cloudBrowser.ConnectionSavedAsync(id);
                else
                {
                    cloudBrowser.InvalidateConnection(id);
                    _ = DiscoverCloudStorageAsync(cloudDiscovery.Token);
                }
            };
            void ConfigurationClosed(object? sender, ManagedWindow closedWindow)
            {
                if (!ReferenceEquals(closedWindow, configuration)) return;
                context.WindowManager.WindowClosed -= ConfigurationClosed;
                cloudConfigurations.Remove(key);
                form.Stop();
            }
            context.WindowManager.WindowClosed += ConfigurationClosed;
        };
        if (operations is not null)
        {
            cloudBrowser.SubmitTransfer = (request, completed, authorizationRejected) =>
            {
                if (cloudScope?.IsCurrent != true) throw new OperationCanceledException();
                if (request.Cloud is null || request.Kind is not (FileOperationKind.CloudUpload or FileOperationKind.CloudDownload))
                    throw new InvalidOperationException("The cloud browser can queue only cloud transfers.");
                return operations.SubmitAsync(request, completed, authorizationRejected);
            };
            cloudBrowser.PickHostFiles = options => cloudScope?.IsCurrent != true
                ? Task.FromResult<string[]?>(null)
                : context.ShowDialogAsync<string[]>(window,
                LocalizedText.Get(options.Mode == ServerFilePickerMode.SaveFile
                    ? "explorer.cloud.save_on_server" : "explorer.cloud.select_server_files"), dialog =>
                {
                    var mode = options.Mode switch
                    {
                        ServerFilePickerMode.OpenFile => ExplorerPickerMode.OpenFile,
                        ServerFilePickerMode.SaveFile => ExplorerPickerMode.SaveFile,
                        ServerFilePickerMode.SelectFolder => ExplorerPickerMode.SelectFolder,
                        _ => throw new ArgumentOutOfRangeException(nameof(options)),
                    };
                    var picker = new ExplorerViewModel(client,
                        new ExplorerPickerOptions(mode, options.AllowMultiple, DefaultFileName: options.SuggestedFileName),
                        paths => dialog.Close(paths.ToArray()),
                        usageMemory: UsageMemoryStore.Capture(context), memoryPurpose: "Explorer.cloud-transfer")
                    {
                        CancelAction = dialog.Cancel,
                    };
                    _ = picker.LoadRootAsync();
                    return ServerFilePickerView.ForDialog(picker, dialog.Result);
                }, new Size(740, 490));
        }
        _windows[window] = viewModel;
        void RefreshAfterOperation(FileOperationDto result)
        {
            viewModel.RefreshAfterOperation(result);
        }
        if (operations is not null) operations.Completed += RefreshAfterOperation;
        EventHandler<ManagedWindow>? closed = null;
        closed = (_, item) =>
        {
            if (!ReferenceEquals(item, window)) return;
            context.WindowManager.WindowClosed -= closed;
            if (operations is not null) operations.Completed -= RefreshAfterOperation;
            session.StateChanged -= InvalidateSessionCache;
            session.StateChanged -= RefreshCloudSession;
            CloseCloudConfigurations();
            cloudBrowser.Reset();
            cloudDiscovery.Cancel();
            cloudDiscovery.Dispose();
            viewModel.Dispose();
            _windows.Remove(window);
            _initializations.Remove(window);
        };
        context.WindowManager.WindowClosed += closed;
        viewModel.CloseAction = () => Dispatcher.UIThread.Post(() => context.WindowManager.Close(window));

        // 窗口打开后异步加载根；内部路由指定位置时直接导航到该目录。
        var settings = context.Services.GetService(typeof(IAppSettingsClient)) as IAppSettingsClient;
        // 登录响应已经声明本身份能否执行普通操作。不合格时不再让用户从第一次 503 里推断原因：
        // 打开的这一刻就把本地化后的原因与出路显示出来（服务端仍会拒绝，这里只是提前说清楚）。
        var eligibilityNotice = session.ExecutionEligibility is { Available: false, PrivilegedFilesAvailable: false } eligibility
            ? UserExecutionProblemText.ForReason(eligibility.Reason)
            : null;
        _initializations[window] = OpenInitialLocationAsync(viewModel, initialPath, settings, eligibilityNotice);
        return window;
    }

    private static async Task NavigateAfterInitializationAsync(ExplorerViewModel viewModel, Task? initialization, string? path)
    {
        if (initialization is not null)
            await initialization;
        await viewModel.NavigateToAsync(path);
    }

    internal static async Task<bool> RequestOperationElevationAsync(AppContext context, IExplorerClient client,
        IReadOnlyList<string> paths, FileElevationCapability capability)
    {
        try
        {
            await client.ElevateFileOperationAsync(paths, capability);
            return true;
        }
        catch (RelaxKonOsAuthException ex) when (ex.Type.EndsWith("/elevation-password-required", StringComparison.Ordinal))
        {
            var credentials = await RequestAdministratorCredentialsAsync(context,
                LocalizedText.Get("explorer.operations.elevation_title"),
                LocalizedText.Get("explorer.operations.elevation_prompt"));
            if (credentials is null) return false;
            try
            {
                await client.ElevateFileOperationAsync(paths, capability, credentials.Password, credentials.Username);
                return true;
            }
            catch (RelaxKonOsAuthException retry)
            {
                if (!await ReportElevationRefusalAsync(context, retry)) throw;
                return false;
            }
        }
    }

    private static async Task<bool> ReportElevationRefusalAsync(AppContext context, RelaxKonOsAuthException exception)
    {
        var messageKey = exception.Type switch
        {
            var type when type.EndsWith("/elevation-account-not-administrator", StringComparison.Ordinal)
                => "explorer.operations.elevation_not_administrator",
            var type when type.EndsWith("/elevation-password-invalid", StringComparison.Ordinal)
                => "explorer.operations.elevation_failed",
            _ => null,
        };
        if (messageKey is null) return false;
        await context.WindowManager.ShowSystemDialogAsync<bool>(LocalizedText.Get("explorer.operations.elevation_title"), dialog =>
        {
            var confirm = new Button { Content = LocalizedText.Get("common.ok"), Classes = { "primary" } };
            confirm.Click += (_, _) => dialog.Close(true);
            return new StackPanel
            {
                Margin = new Thickness(20), Spacing = 12,
                Children =
                {
                    new TextBlock { Text = LocalizedText.Get(messageKey), TextWrapping = TextWrapping.Wrap },
                    new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Children = { confirm } },
                },
            };
        }, new Size(420, 180));
        return true;
    }

    private static Task<AdministratorCredentials?> RequestAdministratorCredentialsAsync(AppContext context, string title, string prompt)
    {
        var session = context.Services.GetService(typeof(IAuthSession)) as IAuthSession;
        var usageMemory = UsageMemoryStore.Capture(context);
        var defaultAccount = usageMemory.Administrator ?? string.Empty;
        return context.WindowManager.ShowSystemDialogAsync<AdministratorCredentials?>(title, dialog =>
        {
            var account = new TextBox
            {
                Text = defaultAccount ?? string.Empty,
                PlaceholderText = LocalizedText.Get("explorer.operations.elevation_account"),
            };
            var password = new TextBox { PasswordChar = '•', PlaceholderText = LocalizedText.Get("explorer.operations.elevation_password") };
            var cancel = new Button { Content = LocalizedText.Get("common.cancel") };
            cancel.Click += (_, _) => dialog.Cancel();
            var confirm = new Button { Content = LocalizedText.Get("common.ok"), Classes = { "primary" } };
            confirm.Click += (_, _) =>
            {
                if (!usageMemory.IsCurrent) { password.Text = string.Empty; dialog.Cancel(); return; }
                // Administrator credentials belong to the selected host account, not a platform default.
                var typed = account.Text?.Trim();
                dialog.Close(new AdministratorCredentials(
                    string.IsNullOrEmpty(typed) ? defaultAccount ?? string.Empty : typed,
                    password.Text ?? string.Empty));
            };
            password.AttachedToVisualTree += (_, _) => { if (!string.IsNullOrEmpty(defaultAccount)) password.Focus(); };
            var content = new StackPanel
            {
                Margin = new Thickness(20), Spacing = 12,
                Children = { new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap } },
            };
            content.Children.Add(account);
            content.Children.Add(password);
            content.Children.Add(new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Children = { cancel, confirm } });
            return content;
        }, new Size(420, 230));
    }

    internal static void ConfigureOperationsWindow(IWindowManager windows, ExplorerOperationCenter center)
    {
        if (center.ShowRequested is not null) return;
        ManagedWindow? progressWindow = null;
        center.CloseRequested = () =>
        {
            if (progressWindow is not null && windows.Windows.Contains(progressWindow))
                windows.Close(progressWindow);
            progressWindow = null;
        };
        center.ShowRequested = () =>
        {
            if (progressWindow is not null && windows.Windows.Contains(progressWindow))
            {
                windows.Restore(progressWindow);
                windows.Focus(progressWindow);
                return;
            }
            progressWindow = windows.Create(new WindowCreateOptions(new AppId("relaxkonos.explorer"),
                LocalizedText.Get("explorer.operations.title"), new ExplorerOperationsView { DataContext = center },
                Bounds: new Rect(180, 90, 520, 400), IconGlyph: "📁"));
        };
    }

    private static async Task OpenInitialLocationAsync(ExplorerViewModel viewModel, string? initialPath,
        IAppSettingsClient? settings, string? eligibilityNotice = null)
    {
        const string appId = "relaxkonos.explorer";
        const string key = "view";
        long? revision = null;
        string? settingsError = null;
        if (settings is not null)
        {
            // Defaults are opt-in: changing a window view does not silently overwrite other windows.
            viewModel.SaveViewPreferencesAsync = async preferences =>
            {
                if (revision is null)
                {
                    var latest = await settings.GetAsync(appId, AppSettingsScope.Workspace, key);
                    if (latest is { SchemaVersion: not 3 }) throw new InvalidOperationException(LocalizedText.Get("explorer.view_version_unsupported"));
                    revision = latest?.Revision ?? 0;
                }
                var saved = await settings.SaveAsync(appId, AppSettingsScope.Workspace, key,
                    JsonSerializer.SerializeToElement(preferences), schemaVersion: 3, expectedRevision: revision);
                revision = saved.Revision;
            };
            viewModel.IsBusy = true;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var stored = await settings.GetAsync(appId, AppSettingsScope.Workspace, key, timeout.Token);
                if (stored is { SchemaVersion: not 3 }) throw new InvalidOperationException(LocalizedText.Get("explorer.view_version_unsupported"));
                revision = stored?.Revision ?? 0;
                if (stored is not null && stored.Value.Deserialize<ExplorerViewPreferences>() is { } preferences)
                    viewModel.ApplyViewPreferences(preferences);
            }
            catch (Exception ex) { settingsError = LocalizedText.Format("explorer.view_load_failed", ex.Message); }
            finally { viewModel.IsBusy = false; }
        }
        await viewModel.LoadRootAsync();
        await viewModel.NavigateToAsync(string.IsNullOrWhiteSpace(initialPath) ? null : initialPath);
        if (settingsError is not null) viewModel.StatusText = settingsError;
        else if (eligibilityNotice is not null) viewModel.StatusText = eligibilityNotice;
    }

    /// <summary>将对话框回调注入 VM：文本输入 / 确认 / 本地文件选择（上传/下载） / 消息 / 关闭。</summary>
    private void WireDialogs(AppContext context, ExplorerViewModel vm, IExplorerClient client, ExplorerPackageViews views)
    {
        vm.RequestArchivePasswordAsync = (format, invalid, ct) => RequestArchivePasswordAsync(context, format, invalid, ct);
        vm.RequestExtractionFolderAsync = async initialPath =>
        {
            var owner = FindOwnerWindow(vm);
            if (owner is null) return null;
            return await context.ShowDialogAsync<string>(owner, LocalizedText.Get("explorer.archive.extract_to"), dialog =>
            {
                var picker = new ExplorerViewModel(client, new ExplorerPickerOptions(ExplorerPickerMode.SelectFolder),
                    paths => dialog.Close(paths[0]), initialDirectory: initialPath) { CancelAction = dialog.Cancel };
                _ = picker.LoadRootAsync();
                return ServerFilePickerView.ForDialog(picker, dialog.Result);
            });
        };
        vm.RequestTextInputAsync = async (title, prompt, defaultValue, confirmLabel, validate) =>
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var owner = FindOwnerWindow(vm);
                if (owner is null) return null;
                return await context.ShowDialogAsync<string?>(owner, title, dialog => new TextInputDialogView
                {
                    DataContext = new TextInputDialogViewModel(prompt, defaultValue, dialog.Close, confirmLabel, validate)
                });
            });

        vm.RequestDeleteConfirmationAsync = async paths =>
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var owner = FindOwnerWindow(vm);
                if (owner is null) return false;
                return await context.ShowDialogAsync<bool?>(owner, LocalizedText.Get("common.delete"),
                    dialog => new DeleteConfirmationView(paths, accepted => dialog.Close(accepted)),
                    new Size(560, 360)) == true;
            });

        vm.RequestConfirmAsync = async (title, message, confirmLabel) =>
        {
            var result = false;
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var owner = FindOwnerWindow(vm);
                if (owner is null) return;
                await context.ShowDialogAsync<bool?>(owner, title, dialog =>
                {
                    var dvm = new ConfirmDialogViewModel(message, r =>
                    {
                        result = r;
                        dialog.Close(r);
                    }, confirmLabel);
                    return new ConfirmDialogView { DataContext = dvm };
                });
            });
            return result;
        };

        vm.ShowMessageAsync = async (title, message) =>
        {
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var owner = FindOwnerWindow(vm);
                if (owner is null) return;
                await context.ShowDialogAsync<bool?>(owner, title, dialog =>
                {
                    var dvm = new ConfirmDialogViewModel(message, _ => dialog.Close(true), LocalizedText.Get("common.close"), showCancel: false);
                    return new ConfirmDialogView { DataContext = dvm };
                });
            });
        };

        vm.ReadHostFileClipboardAsync = () => HostFileClipboard.ReadAsync(GetTopLevel(context, vm)?.Clipboard);
        vm.PublishRemoteFilesAsync = entries =>
        {
            var center = context.Services.GetService(typeof(ExplorerOperationCenter)) as ExplorerOperationCenter
                ?? throw new InvalidOperationException("File operation center is unavailable.");
            // Native file promises may be requested after this browser window has closed.
            // Capture process services rather than retaining the view model in the promise.
            return HostFileClipboard.PublishAsync(GetTopLevel(context, vm)?.Clipboard, client, entries,
                () => center.SessionKey?.Invoke(),
                (path, size) => center.BeginClipboardDownload(path, size, action => Dispatcher.UIThread.Post(action)));
        };

        vm.RequestFileElevationAsync = async (path, capability) =>
        {
            try
            {
                await client.ElevateFileAccessAsync(path, capability);
                return true;
            }
            catch (RelaxKonOsAuthException ex) when (ex.Type.EndsWith("/elevation-password-required", StringComparison.Ordinal))
            {
                var credentials = await RequestAdministratorCredentialsAsync(context,
                    LocalizedText.Get("explorer.operations.elevation_title"),
                    LocalizedText.Get("explorer.operations.elevation_access_prompt"));
                if (credentials is null) return false;
                try
                {
                    await client.ElevateFileAccessAsync(path, capability, credentials.Password, credentials.Username);
                    return true;
                }
                catch (RelaxKonOsAuthException retry)
                {
                    if (!await ReportElevationRefusalAsync(context, retry)) throw;
                    return false;
                }
            }
        };

        vm.RequestFileOperationElevationAsync = (paths, capability) =>
            RequestOperationElevationAsync(context, client, paths, capability);

        var applications = context.Services.GetService(typeof(ApplicationManager)) as ApplicationManager;
        var defaults = context.Services.GetService(typeof(DefaultAppRegistry)) as DefaultAppRegistry;
        var textSniffer = context.Services.GetService(typeof(ITextFileSniffer)) as ITextFileSniffer;
        vm.OpenTerminalAtPathAsync = path =>
        {
            if (applications?.OpenTerminal(path) == true)
                return Task.CompletedTask;
            return vm.ShowMessageAsync?.Invoke(LocalizedText.Get("explorer.open_terminal"),
                LocalizedText.Get("explorer.terminal_unavailable")) ?? Task.CompletedTask;
        };
        vm.OpenFileAsync = async entry =>
        {
            if (!vm.IsPickerMode && client is IArchiveClient archives && FileArchiveFormats.Detect(entry.Name) is not null)
            {
                OpenArchiveWindow(context, archives, entry.Path, entry.Name, views.CreateArchiveBrowser);
                return;
            }
            var extension = FileName.Extension(entry.Name);
            var defaultApplicationId = string.IsNullOrEmpty(extension) ? null : defaults?.Resolve(extension);
            var applicationId = defaultApplicationId is not null && applications?.SupportsFile(new AppId(defaultApplicationId), entry.Path) == true
                ? defaultApplicationId
                : applications?.FileOpenersForPath(entry.Path).FirstOrDefault()?.Id.Value;
            AppActivationResult result;
            if (applicationId is not null)
            {
                result = context.Activations.Activate(RelaxKonOsActivationUris.OpenFile(new AppId(applicationId), entry.Path));
            }
            // 用户显式绑定（设置页自由添加的未知扩展名）但应用未声明支持时：若该应用 SupportsTextFiles
            // 且文件确认为文本 → OpenFileAsText 绕过 Manifest 校验，保持绑定权威性。
            else if (defaultApplicationId is not null && entry.Type == FileSystemEntryType.File
                     && applications?.GetManifest(new AppId(defaultApplicationId)) is { SupportsTextFiles: true })
            {
                var isText = textSniffer is not null && textSniffer.IsTextByMimeType(entry.MimeType);
                if (!isText && textSniffer is not null)
                    isText = await textSniffer.IsTextFileAsync(entry.Path);
                var boundId = new AppId(defaultApplicationId);
                result = isText && applications.OpenFileAsText(boundId, entry.Path)
                    ? new AppActivationResult(AppActivationStatus.Activated, boundId)
                    : new AppActivationResult(AppActivationStatus.Unavailable, boundId);
            }
            else if (entry.Type == FileSystemEntryType.File && applications?.TextFileOpeners.Count > 0)
            {
                // 无应用显式声明支持 + 无用户绑定 → 先用服务端 MIME 快速判断；若未知再退化读字节嗅探
                var isText = textSniffer is not null && textSniffer.IsTextByMimeType(entry.MimeType);
                if (!isText && textSniffer is not null)
                    isText = await textSniffer.IsTextFileAsync(entry.Path);
                if (isText)
                {
                    var opener = applications.TextFileOpeners[0].Id;
                    result = applications.OpenFileAsText(opener, entry.Path)
                        ? new AppActivationResult(AppActivationStatus.Activated, opener)
                        : new AppActivationResult(AppActivationStatus.Unavailable, opener);
                }
                else
                    result = new AppActivationResult(AppActivationStatus.Unavailable);
            }
            else
                result = new AppActivationResult(AppActivationStatus.Unavailable);
            if (!result.IsAccepted)
                await (vm.ShowMessageAsync?.Invoke(LocalizedText.Get("explorer.open_file"), LocalizedText.Get("explorer.no_file_opener")) ?? Task.CompletedTask);
        };

        vm.RequestOpenWithAsync = async entry =>
        {
            var owner = FindOwnerWindow(vm);
            var extension = FileName.Extension(entry.Name);
            var openers = applications?.FileOpenersForPath(entry.Path) ?? Array.Empty<ApplicationInfo>();
            // 候选为空 + 文件条目 + 有文本编辑器 → 先 MIME 快速判断；不确定再退化嗅探字节
            if (openers.Count == 0 && entry.Type == FileSystemEntryType.File && applications?.TextFileOpeners.Count > 0)
            {
                var isText = textSniffer is not null && textSniffer.IsTextByMimeType(entry.MimeType);
                if (!isText && textSniffer is not null)
                    isText = await textSniffer.IsTextFileAsync(entry.Path);
                if (isText) openers = applications.TextFileOpeners;
            }
            if (owner is null || openers.Count == 0)
            {
                await (vm.ShowMessageAsync?.Invoke(LocalizedText.Get("explorer.open_with"), LocalizedText.Get("explorer.no_open_with_app")) ?? Task.CompletedTask);
                return;
            }
            var choice = await context.ShowDialogAsync<OpenWithChoice>(owner, LocalizedText.Get("explorer.open_with"), dialog =>
                new OpenWithDialogView
                {
                    DataContext = new OpenWithDialogViewModel(openers, extension, result =>
                    {
                        if (result is null) dialog.Cancel();
                        else dialog.Close(result);
                    }),
                });
            if (choice is null) return;

            if (choice.SetAsDefault && !string.IsNullOrWhiteSpace(extension))
                await SaveDefaultAppAsync(context, defaults, extension, choice.ApplicationId);

            var appId = new AppId(choice.ApplicationId);
            // 用户选中 SupportsTextFiles 应用但未声明该扩展名时，走 OpenFileAsText 绕过 Manifest 校验
            var isTextFallback = applications?.TextFileOpeners.Any(o => o.Id == appId) == true
                && !applications.SupportsFile(appId, entry.Path);
            var opened = isTextFallback
                ? applications?.OpenFileAsText(appId, entry.Path) == true
                : context.Activations.Activate(RelaxKonOsActivationUris.OpenFile(appId, entry.Path)).IsAccepted;
            if (!opened)
                await (vm.ShowMessageAsync?.Invoke(LocalizedText.Get("explorer.open_file"), LocalizedText.Get("explorer.selected_app_unavailable")) ?? Task.CompletedTask);
        };

        vm.ShowPropertiesAsync = async properties =>
        {
            var owner = FindOwnerWindow(vm);
            if (owner is null) return;
            var ownershipAvailable = (context.Services.GetService(typeof(IAuthSession)) as IAuthSession)
                ?.CurrentServer?.Host?.Mode == ServerMode.System;
            await context.ShowDialogAsync<bool>(owner, LocalizedText.Get("explorer.properties"), dialog => FilePropertiesDialogView.Create(dialog,
                new FilePropertiesDialogViewModel(
                    properties,
                    (unixMode, recursive) => vm.SetUnixPermissionsAsync(properties.Path, unixMode, recursive),
                    dialog.Cancel,
                    ownershipAvailable ? (owner, group, recursive) => vm.SetUnixOwnershipAsync(properties.Path, owner, group, recursive) : null)), new RelaxKonOS.Core.Primitives.Size(720, 620));
        };
    }

    private static async Task SaveDefaultAppAsync(AppContext context, DefaultAppRegistry? defaults, string extension, string applicationId)
    {
        if (defaults is null) return;
        var mappings = defaults.Snapshot.Where(m => !m.Scheme.Equals(extension, StringComparison.OrdinalIgnoreCase))
            .Append(new DefaultAppMappingDto(extension, applicationId)).ToArray();
        defaults.SetMappings(mappings);

        var session = context.Services.GetService(typeof(IAuthSession)) as IAuthSession;
        var settings = context.Services.GetService(typeof(ShellSettings)) as ShellSettings;
        var settingsClient = context.Services.GetService(typeof(IWorkspaceSettingsService)) as IWorkspaceSettingsService;
        if (session is not { State: AuthSessionState.Authenticated, EffectiveBaseUrl: { } url, Tokens: { } tokens, CurrentWorkspace: { } workspace }
            || settings is null || settingsClient is null)
            return;

        await settingsClient.SaveAsync(url, tokens.AccessToken, workspace.Id, settings.ToPreferences(mappings));
    }

    private ManagedWindow? FindOwnerWindow(ExplorerViewModel vm) =>
        _windows.FirstOrDefault(pair => ReferenceEquals(pair.Value, vm)).Key;

    /// <summary>获取宿主 Avalonia TopLevel（MainWindow）用于 StorageProvider 文件选择器。
    /// ManagedWindow/RemoteWindow 不是 TopLevel（它们是桌面外壳 Canvas 内的 TemplatedControl），
    /// 故取应用主窗口作为 StorageProvider 根。</summary>
    private static TopLevel? GetTopLevel(AppContext context, ExplorerViewModel vm)
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            return desktop.MainWindow;
        return null;
    }
}

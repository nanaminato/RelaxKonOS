using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Automation;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.Client.Apps.Explorer.Uploads;
using RelaxKonOS.Client.Apps.Explorer.ViewModels;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.WindowManager;
using RelaxKonOS.Client.Services.WindowLayout;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.Diagnostics;
using RelaxKonOS.Client.Services.SystemUi;
using RelaxKonOS.Client.ViewModels.Shell;
using Microsoft.Extensions.DependencyInjection;

namespace RelaxKonOS.Client.Views;

public partial class MainWindow : Window
{
    public event EventHandler? DesktopReady;
    private readonly DispatcherTimer _hideBarTimer;
    private bool _isPinned;
    private bool _keyboardOnBar;
    private WeakReference<Control>? _barReturnFocus;
    private readonly DesktopDevicePreferences _devicePreferences;
    private readonly DesktopNotificationService _notifications;
    private bool _isFullScreen;
    private bool _isDraggingConnectionBar;
    private Point _connectionDragStart;
    private double _connectionBarOffset;
    private WindowState _windowStateBeforeFullScreen = WindowState.Maximized;
    private readonly LocalizationService _localization;
    private SystemUiCoordinator? _systemUi;
    private readonly ShellRuntime? _runtime;
    private DesktopShellViewModel? _attachedShell;
    private int _desktopLoadGeneration;
    private bool _isDisconnecting;
    private bool _checkingHostClose;
    private bool _closeKeyHeld;
    private bool _overviewDeleteHeld;
    private Key? _overviewActivationKey;
    private readonly DoubleTransition _disconnectOverlayFade = new() { Property = OpacityProperty };
    private readonly CancellationTokenSource _desktopLifetime = new();

    public MainWindow()
    {
        InitializeComponent();
        ConnectionInfo.DataContextChanged += (_, _) => ResetCopyStatus();
        ConnectionInfo.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty) ResetCopyStatus();
        };
        foreach (var copy in new[] { CopyConnectionServer, CopyConnectionUser, CopyConnectionWorkspace })
            copy.PropertyChanged += (_, change) =>
            {
                if (change.Property == TagProperty || change.Property == IsEnabledProperty)
                    ResetCopyStatus();
            };
        _localization = App.Services.GetRequiredService<LocalizationService>();
        _localization.LanguageChanged += OnLanguageChanged;
        _devicePreferences = App.Services.GetRequiredService<DesktopDevicePreferences>();
        _devicePreferences.Changed += OnDevicePreferencesChanged;
        _isPinned = _devicePreferences.Value.KeepConnectionBarVisible;
        _notifications = App.Services.GetRequiredService<DesktopNotificationService>();
        NotificationTitle.PropertyChanged += ResetNotificationScroll;
        NotificationMessage.PropertyChanged += ResetNotificationScroll;
        NotificationBanner.DataContext = _notifications;
        HostSurface.AddHandler(InputElement.LostFocusEvent, (_, e) =>
        {
            if (_notifications.HasNotification && e.Source is Control previous &&
                !NotificationBanner.IsVisualAncestorOf(previous))
                _notificationReturnFocus = new(previous);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        NotificationBanner.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsPointerOverProperty || change.Property == IsKeyboardFocusWithinProperty)
                _notifications.SetReading(NotificationBanner.IsPointerOver || NotificationBanner.IsKeyboardFocusWithin);
        };
        _runtime = App.Services.GetService<ShellRuntime>();
        if (_runtime is not null)
        {
            _runtime.ShellActivationFailed += OnShellActivationFailed;
            _runtime.ShellChanged += OnShellChanged;
        }
        RefreshLocalizedText();
        DisconnectingOverlay.Transitions = new Transitions { _disconnectOverlayFade };
        _hideBarTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _hideBarTimer.Tick += (_, _) => HideConnectionBar();
        SizeChanged += (_, _) => ApplyConnectionBarOffset();
        HostIcon.SizeChanged += (_, _) => ApplyConnectionBarOffset();
        CaptionActions.SizeChanged += (_, _) => ApplyConnectionBarOffset();
        ShellHost.GotFocus += (_, e) =>
        {
            if (e.Source is Control control) _barReturnFocus = new(control);
        };
        ConnectionBar.GotFocus += (_, e) =>
        {
            _keyboardOnBar = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
        };
        ConnectionBar.LostFocus += (_, _) =>
        {
            _keyboardOnBar = false;
            ScheduleConnectionBarHide();
        };
        ConnectionBar.SizeChanged += (_, _) => ApplyConnectionBarOffset();
        DataContextChanged += async (_, _) => await AttachShellAsync();
        Opened += async (_, _) => await AttachShellAsync();
        Closing += OnHostClosing;
        Closed += OnClosed;
        // System shortcuts must run before a managed application's own key handler.  They own
        // desktop-wide navigation, whereas application shortcuts are only meaningful inside the
        // active window.  The existing XAML KeyDown hook remains the bubbling fallback for the
        // host-only keys below.
        HostSurface.AddHandler(InputElement.KeyDownEvent, PreviewSystemKey, RoutingStrategies.Tunnel);
        AddHandler(InputElement.KeyUpEvent, (_, e) =>
        {
            if (e.Key == Key.F4) _closeKeyHeld = false;
            if (e.Key == Key.Delete) _overviewDeleteHeld = false;
            if (e.Key == _overviewActivationKey)
            {
                _overviewActivationKey = null;
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) =>
        {
            _closeKeyHeld = _overviewDeleteHeld = false;
            _overviewActivationKey = null;
        };
        HostSurface.AddHandler(InputElement.PointerPressedEvent, DismissConnectionInfo, RoutingStrategies.Tunnel);
        var overlays = new MultiBinding { Converter = BoolConverters.Or };
        foreach (var overlay in new Control[] { ConnectionInfo, WindowOverview, DesktopLoadingOverlay, DisconnectingOverlay })
            overlays.Bindings.Add(new Binding(nameof(IsVisible)) { Source = overlay });
        this.Bind(RelaxKonOS.UI.NativeSurfaceLayer.HostOverlayOpenProperty, overlays);
        AttachSystemUi();
        // The host opens maximized (see the markup), so the caption has to start in its restore form
        // rather than waiting for the first click to correct itself.
        SyncCaptionWindowState();
    }

    /// <summary>
    /// Connects the host's system UI layer. The overview view is fed by the coordinator and its
    /// visibility is mirrored here, so the overlay is only hit-testable while it is actually open.
    /// </summary>
    private void AttachSystemUi()
    {
        _systemUi = App.Services.GetRequiredService<SystemUiCoordinator>();
        WindowOverview.DataContext = _systemUi;
        _systemUi.Changed += OnSystemUiChanged;
    }

    private void OnLanguageChanged(object? sender, RelaxKonOS.AppSDK.SystemLanguageChangedEventArgs e)
    {
        ResetCopyStatus();
        RefreshLocalizedText();
    }
    private void OnSystemUiChanged(object? sender, EventArgs e) => WindowOverview.IsVisible = _systemUi!.IsOverviewVisible;

    private void OnHostClosing(object? sender, WindowClosingEventArgs e)
    {
        // Session replacement and OS teardown must not wait on an interactive prompt.
        if (e.Cancel || e.IsProgrammatic || e.CloseReason != WindowCloseReason.WindowClosing || _systemUi is null) return;
        e.Cancel = true;
        if (_checkingHostClose || _isDisconnecting) return;
        // Leave the native Closing callback before a synchronous approval can call Close again.
        Dispatcher.UIThread.Post(async () =>
        {
            if (await CanEndDesktopAsync()) Close();
        });
    }

    private async Task<bool> CanEndDesktopAsync()
    {
        if (_checkingHostClose || _isDisconnecting || !IsVisible || _systemUi is null) return false;
        _checkingHostClose = true;
        try
        {
            TryCloseDesktopMenus();
            ConnectionInfo.IsVisible = false;
            return await _systemUi.CanCloseHostAsync() && IsVisible && !_isDisconnecting;
        }
        finally { _checkingHostClose = false; }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _devicePreferences.Changed -= OnDevicePreferencesChanged;
        _notifications.DismissCommand.Execute(null);
        ++_desktopLoadGeneration;
        _desktopLifetime.Cancel();
        _desktopLifetime.Dispose();
        _hideBarTimer.Stop();
        _localization.LanguageChanged -= OnLanguageChanged;
        if (_systemUi is not null) _systemUi.Changed -= OnSystemUiChanged;
        if (_attachedShell is { } shell)
        {
            if (shell.RequestToggleHostFullScreen?.Target == this) shell.RequestToggleHostFullScreen = null;
            if (shell.ReadHostFileClipboardAsync?.Target == this) shell.ReadHostFileClipboardAsync = null;
            if (shell.PublishRemoteFilesAsync?.Target == this) shell.PublishRemoteFilesAsync = null;
            if (shell.PasteHostFilesAsync?.Target == this) shell.PasteHostFilesAsync = null;
            App.Services.GetRequiredService<ExplorerOperationCenter>().Completed -= OnDesktopFileOperationCompleted;
        }
        _attachedShell = null;
        if (_runtime is not null)
        {
            _runtime.ShellActivationFailed -= OnShellActivationFailed;
            _runtime.ShellChanged -= OnShellChanged;
            _ = _runtime.DetachHostAsync(ShellHost);
        }
    }

    private void OnShellActivationFailed(object? sender, string diagnostic) => ShellFailure.IsVisible = true;
    private void OnShellChanged(object? sender, string id)
    {
        if (_runtime?.FailedShellId is null) ShellFailure.IsVisible = false;
    }

    private async void RetryShell(object? sender, RoutedEventArgs e)
    {
        if (!RetryShellButton.IsEnabled || _runtime?.FailedShellId is not { } id) return;
        RetryShellButton.IsEnabled = false;
        try { await _runtime.SelectDesktopStyleAsync(id); }
        finally { RetryShellButton.IsEnabled = true; }
    }

    private void DismissShellFailure(object? sender, RoutedEventArgs e) => ShellFailure.IsVisible = false;

    private Task PublishDesktopFilesAsync(IReadOnlyList<FileSystemEntryDto> entries)
    {
        var center = App.Services.GetRequiredService<ExplorerOperationCenter>();
        return HostFileClipboard.PublishAsync(Clipboard, App.Services.GetRequiredService<IExplorerClient>(), entries,
            () => center.SessionKey?.Invoke(),
            (path, size) => center.BeginClipboardDownload(path, size, action => Dispatcher.UIThread.Post(action)));
    }

    private async Task PasteDesktopHostFilesAsync(string targetDirectory, IReadOnlyList<LocalUploadSource> sources)
    {
        // The queued transfer captures its own destination and dependencies; it does not
        // need a visible browser window or a directory listing to start copying.
        var client = App.Services.GetRequiredService<IExplorerClient>();
        var context = new RelaxKonOS.AppSDK.AppContext(new RelaxKonOS.Core.Applications.AppId("relaxkonos.explorer"),
            App.Services.GetRequiredService<IWindowManager>(), App.Services);
        using var transfer = new ExplorerViewModel(client)
        {
            QueueUpload = App.Services.GetRequiredService<ExplorerOperationCenter>().QueueUpload,
            LargeFileUploader = App.Services.GetRequiredService<ILargeFileUploader>(),
            RequestFileOperationElevationAsync = (paths, capability) => ExplorerHostWorkspace.RequestOperationElevationAsync(context, client, paths, capability),
        };
        await transfer.PasteHostFilesAsync(targetDirectory, sources);
    }

    private void OnDesktopFileOperationCompleted(FileOperationDto result) => _attachedShell?.RefreshDesktopCommand.Execute(null);

    private async Task AttachShellAsync()
    {
        // DataContext is assigned before Show(). Wait for Opened so initialization cannot
        // delay the first logo frame or run twice during the login-to-desktop hand-off.
        if (!IsVisible || DataContext is not DesktopShellViewModel shell) return;
        var cancellationToken = _desktopLifetime.Token;

        var generation = ++_desktopLoadGeneration;
        var started = DateTime.UtcNow;
        DesktopLoadingOverlay.IsVisible = true;
        // Let the initial layout/render run before shell construction and state restoration.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (generation != _desktopLoadGeneration) return;
        _attachedShell = shell;
        shell.RequestToggleHostFullScreen = () => SetFullScreen(!_isFullScreen);
        shell.ReadHostFileClipboardAsync = () => HostFileClipboard.ReadAsync(Clipboard);
        shell.PublishRemoteFilesAsync = PublishDesktopFilesAsync;
        shell.PasteHostFilesAsync = PasteDesktopHostFilesAsync;
        var fileOperations = App.Services.GetRequiredService<ExplorerOperationCenter>();
        ExplorerHostWorkspace.ConfigureOperationsWindow(App.Services.GetRequiredService<IWindowManager>(), fileOperations);
        fileOperations.Completed -= OnDesktopFileOperationCompleted;
        fileOperations.Completed += OnDesktopFileOperationCompleted;
        shell.IsHostFullScreen = _isFullScreen;
        try
        {
            await App.Services.GetRequiredService<ShellRuntime>().AttachAsync(ShellHost, shell, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }

        // A tiny minimum keeps a cached shell from flashing a blank frame between Login and Desktop.
        var remaining = TimeSpan.FromMilliseconds(420) - (DateTime.UtcNow - started);
        if (remaining > TimeSpan.Zero) await Task.Delay(remaining);
        if (generation == _desktopLoadGeneration)
        {
            DesktopLoadingOverlay.IsVisible = false;
            // First-time setup shows a modal dialog. It must run only after the loading
            // overlay is hidden, otherwise the dialog is unreachable behind it.
            await shell.TryTriggerFirstTimeSetupAsync();
            DesktopReady?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ConnectionInfo_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (ConnectionInfo.IsVisible)
        {
            CloseConnectionDetails();
            return;
        }
        _hideBarTimer.Stop();
        ConnectionInfoScroll.Offset = default;
        ConnectionInfo.IsVisible = true;
        CloseConnectionInfo.Focus(NavigationMethod.Tab);
    }

    private int _copyVersion;

    private void ResetCopyStatus()
    {
        ++_copyVersion;
        ConnectionCopyStatus.IsVisible = false;
        ConnectionCopyStatus.Text = null;
    }

    private async void CopyConnectionValue(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string value, IsEffectivelyEnabled: true, IsEffectivelyVisible: true } ||
            string.IsNullOrWhiteSpace(value)) return;
        ResetCopyStatus();
        var version = _copyVersion;
        var copied = false;
        try
        {
            if (Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(value);
                copied = true;
            }
        }
        catch (Exception)
        {
            // Clipboard access can fail while another application owns the clipboard.
        }
        if (version != _copyVersion || !ConnectionInfo.IsVisible) return;
        ConnectionCopyStatus.Text = !copied
            ? _localization.Get("shell.connection.copy_failed", "Couldn’t copy. Select the text and try again.")
            : sender == CopyConnectionServer
                ? _localization.Get("shell.connection.copied_server", "Server address copied")
                : sender == CopyConnectionUser
                    ? _localization.Get("shell.connection.copied_user", "Username copied")
                    : _localization.Get("shell.connection.copied_workspace", "Workspace name copied");
        ConnectionCopyStatus.IsVisible = true;
    }

    private void CloseConnectionInfo_OnClick(object? sender, RoutedEventArgs e) => CloseConnectionDetails();

    private void CloseConnectionDetails()
    {
        if (!ConnectionInfo.IsVisible) return;
        ConnectionInfo.IsVisible = false;
        InfoButton.Focus(NavigationMethod.Tab);
        ScheduleConnectionBarHide();
    }

    private void DismissConnectionInfo(object? sender, PointerPressedEventArgs e)
    {
        if (!ConnectionInfo.IsVisible || e.Source is not Visual source ||
            source == ConnectionInfo || ConnectionInfo.IsVisualAncestorOf(source) ||
            source == InfoButton || InfoButton.IsVisualAncestorOf(source)) return;
        ConnectionInfo.IsVisible = false;
        ScheduleConnectionBarHide();
    }

    private void OnDevicePreferencesChanged(object? sender, EventArgs e)
    {
        if (NotificationBanner.IsKeyboardFocusWithin &&
            _devicePreferences.Value is { NotificationsEnabled: false } or { DoNotDisturb: true })
            RestoreNotificationFocus();
        if (_isPinned == _devicePreferences.Value.KeepConnectionBarVisible) return;
        _isPinned = _devicePreferences.Value.KeepConnectionBarVisible;
        RefreshLocalizedText();
        if (_isPinned) { _hideBarTimer.Stop(); ConnectionBar.IsVisible = true; }
        else if (_isFullScreen) _hideBarTimer.Start();
    }

    private void Pin_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _isPinned = !_isPinned;
        _devicePreferences.Update(p => p with { KeepConnectionBarVisible = _isPinned });
        RefreshLocalizedText();
        if (_isPinned)
        {
            _hideBarTimer.Stop();
            ConnectionBar.IsVisible = true;
        }
        else ScheduleConnectionBarHide();
    }

    private void FullScreen_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        SetFullScreen(!_isFullScreen);
    }

    private void SetFullScreen(bool fullScreen)
    {
        if (fullScreen != _isFullScreen)
            WindowState = fullScreen ? WindowState.FullScreen : _windowStateBeforeFullScreen;
    }

    private void SyncFullScreen(WindowState previous)
    {
        if (Root is null || WindowState == WindowState.Minimized) return;
        var fullScreen = WindowState == WindowState.FullScreen;
        if (fullScreen == _isFullScreen) return;
        if (fullScreen && previous is WindowState.Normal or WindowState.Maximized)
            _windowStateBeforeFullScreen = previous;

        _isFullScreen = fullScreen;
        if (DataContext is DesktopShellViewModel shell)
            shell.IsHostFullScreen = fullScreen;
        RefreshLocalizedText();
        ConnectionInfo.IsVisible = false;
        WindowTitleBar.IsVisible = !_isFullScreen;
        Root.Classes.Set("host-full-screen", _isFullScreen);
        ApplyConnectionBarOffset();

        if (_isFullScreen && !_isPinned)
            ScheduleConnectionBarHide();
        else
            ConnectionBar.IsVisible = true;
    }

    /// <summary>
    /// Keeps the host caption in step with the window, whatever moved the window: entering or leaving
    /// full screen runs through here too, so the caption cannot be left mid-way.
    /// </summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty)
        {
            SyncCaptionWindowState();
            if (change.OldValue is WindowState previous) SyncFullScreen(previous);
        }
    }

    /// <summary>
    /// Puts the host caption into its maximize or restore form. A maximized window's caption offers
    /// "restore", so the mark, the accessible name and the tooltip all move together; the class is
    /// what the markup keys the rest of the pair off.
    /// </summary>
    private void SyncCaptionWindowState()
    {
        // The markup assigns WindowState while the caption still does not exist, so this can be
        // reached with no button yet; the constructor calls it again once the tree is complete.
        if (MaximizeButton is not null)
            MaximizeButton.Classes.Set("maximized", WindowState == WindowState.Maximized);
    }

    private async void Disconnect_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await DisconnectAsync();
    }

    private void DismissDesktopPopups()
    {
        // A menu may have opened while another window was confirming the disconnect.
        TryCloseDesktopMenus();
        ShellHost.IsEnabled = false;
    }

    private void TryCloseDesktopMenus()
    {
        try { CloseDesktopMenus(); }
        catch (Exception error)
        {
            // A package's popup callbacks must not prevent sign-out.
            System.Diagnostics.Trace.TraceWarning("Desktop dismissal failed: {0}", error.GetType().Name);
        }
    }

    private void CloseDesktopMenus()
    {
        // Popup roots can still accept input after their placement target is disabled.
        // Closing one can rebuild its owner, so snapshot the open targets first.
        var targets = HostSurface.GetVisualDescendants().OfType<Control>()
            .Where(control => control.ContextMenu?.IsOpen == true || control.ContextFlyout?.IsOpen == true ||
                control is Button { Flyout.IsOpen: true })
            .ToArray();
        foreach (var target in targets)
        {
            target.ContextMenu?.Close();
            target.ContextFlyout?.Hide();
            if (target is Button button) button.Flyout?.Hide();
        }
    }

    private async Task DisconnectAsync()
    {
        if (!await CanEndDesktopAsync()) return;
        _isDisconnecting = true;
        _systemUi?.DismissOverviewForSessionEnd();
        DismissDesktopPopups();
        var sshDesktop = App.Services.GetRequiredService<SshDesktopSession>();
        if (sshDesktop.IsConnected)
        {
            // SSH has no server workspace to persist. Do not let an old workspace's
            // layout request (or a disconnect notification failure) prevent closing.
            try { sshDesktop.Disconnect(); }
            catch
            {
                // Disconnect clears the SSH identity before notifying subscribers.
            }
            finally { Close(); }
            return;
        }

        DisconnectStatus.Text = _localization.Get("shell.connection.disconnecting.saving", "Saving desktop layout…");
        ShowDisconnectingOverlay();
        try
        {
            using var saveTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await App.Services.GetRequiredService<WindowLayoutStore>().FlushAsync(saveTimeout.Token);
        }
        catch
        {
            // Layout persistence is best effort. A failed or timed-out save must
            // still allow the user to end the session.
        }

        DisconnectStatus.Text = _localization.Get("shell.connection.disconnecting.signout", "Signing out…");
        try
        {
            // The application-level session handler replaces this window with the login window
            // after LogoutAsync raises UserSignedOut. Closing here would instead trigger the
            // main-window shutdown handler before that replacement can run.
            await App.Services.GetRequiredService<IAuthSession>().LogoutAsync();
        }
        catch
        {
            // LogoutAsync always clears the local session, even when the server-side revoke
            // request fails. Its state change still takes the user back to the login window.
        }
    }

    /// <summary>
    /// Shows feedback before the final layout sync and sign-out request yield control.  Without this,
    /// a slow network makes the desktop look unresponsive until the window disappears.
    /// </summary>
    private void ShowDisconnectingOverlay()
    {
        _disconnectOverlayFade.Duration = this.TryFindResource("TransitionFast", out var value) && value is TimeSpan span
            ? span
            : TimeSpan.FromMilliseconds(120);
        DisconnectingOverlay.Opacity = 0;
        DisconnectingOverlay.IsVisible = true;
        DisconnectingOverlay.Focus();
        // Sign-out replaces this host. Keep focus and automation actions off the old desktop.
        foreach (var surface in HostSurface.Children)
            if (surface != DisconnectingOverlay)
                surface.SetCurrentValue(IsEnabledProperty, false);
        Dispatcher.UIThread.Post(() =>
        {
            if (_isDisconnecting)
                DisconnectingOverlay.Opacity = 1;
        }, DispatcherPriority.Render);
    }

    private void Minimize_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    // The host caption's mark, its accessible name and its tooltip all follow WindowState rather
    // than this click: the platform can maximize the host on its own (a snap layout, Win+Up, the
    // taskbar's system menu), and a caption that only updated itself on a click would then be
    // advertising the wrong action. OnPropertyChanged is the single place that translates the
    // window's state into the caption's appearance.
    private void Maximize_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void TitleBar_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && WindowState == WindowState.Normal)
            BeginMoveDrag(e);
    }

    private void Resize_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (WindowState != WindowState.Normal || sender is not Control { Tag: string edgeName })
            return;

        if (Enum.TryParse<WindowEdge>(edgeName, out var edge))
            BeginResizeDrag(edge, e);
    }

    private void Root_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_isFullScreen && !_isPinned && e.GetPosition(this).Y <= 6)
        {
            _hideBarTimer.Stop();
            ConnectionBar.IsVisible = true;
        }
    }

    private WeakReference<Control>? _notificationReturnFocus;

    private void ResetNotificationScroll(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != TextBlock.TextProperty) return;
        NotificationMessage.ClearSelection();
        NotificationScroll.ScrollToHome();
    }

    private void NotificationAction_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || NotificationScroll.Extent.Height <= NotificationScroll.Viewport.Height) return;
        switch (e.Key)
        {
            case Key.Home: NotificationScroll.ScrollToHome(); break;
            case Key.End: NotificationScroll.ScrollToEnd(); break;
            case Key.PageUp: NotificationScroll.PageUp(); break;
            case Key.PageDown: NotificationScroll.PageDown(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void DismissNotification(object? sender, RoutedEventArgs e)
    {
        var restore = NotificationBanner.IsKeyboardFocusWithin;
        _notifications.DismissCommand.Execute(null);
        if (restore) RestoreNotificationFocus();
        else _notificationReturnFocus = null;
        e.Handled = true;
    }

    private void RestoreNotificationFocus()
    {
        if (_notificationReturnFocus?.TryGetTarget(out var previous) == true &&
            HostSurface.IsVisualAncestorOf(previous) && previous.IsEffectivelyVisible && previous.IsEffectivelyEnabled)
            previous.Focus(NavigationMethod.Tab);
        _notificationReturnFocus = null;
    }

    private void PreviewSystemKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        // A close can synchronously transfer focus to a dialog or another app.
        // Consume repeats at the host until the original physical key is released.
        var close = e.Key == Key.F4 && e.KeyModifiers == KeyModifiers.Alt;
        if (_isDisconnecting || e.Key == _overviewActivationKey || (close && _closeKeyHeld) || (e.Key == Key.Delete && _overviewDeleteHeld))
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && NotificationBanner.IsKeyboardFocusWithin)
        {
            DismissNotification(sender, e);
            return;
        }
        if (ConnectionInfo.IsVisible && (close || e.Key == Key.Escape))
        {
            if (close) _closeKeyHeld = true;
            CloseConnectionDetails();
            e.Handled = true;
            return;
        }
        // Popup key events can tunnel through the host before the menu handles them.
        if (WindowOverview.IsQueryMenuOpen)
        {
            if (e.Key is Key.Enter or Key.Space or Key.Escape) _overviewActivationKey = e.Key;
            return;
        }
        // Closing the final card can expose an editor before Delete is released.
        if (e.Key == Key.Delete && _systemUi?.IsOverviewVisible == true)
            _overviewDeleteHeld = true;
        var activating = e.Key is Key.Enter or Key.Space && _systemUi?.IsOverviewVisible == true;
        var replacingQuery = e.Key == Key.Space && _systemUi?.IsQuerySelected == true;
        if (_systemUi?.HandleKey(e.Key, e.KeyModifiers) == true)
        {
            // Releasing a modifier before the action key must not turn a repeat into activation.
            // Plain Space may still repeat inside a title query.
            if (activating && (replacingQuery || e.KeyModifiers != KeyModifiers.None || !_systemUi.IsOverviewVisible))
                _overviewActivationKey = e.Key;
            if (close) _closeKeyHeld = true;
            e.Handled = true;
        }
    }

    private bool ReturnFromConnectionBar()
    {
        if (_barReturnFocus?.TryGetTarget(out var previous) == true &&
            ShellHost.IsVisualAncestorOf(previous) && previous.IsEffectivelyEnabled && previous.IsEffectivelyVisible &&
            previous.Focus(NavigationMethod.Tab)) return true;

        // A refresh or window close may have removed the original control.
        var content = App.Services.GetService<IWindowManager>()?.ActiveWindow?.View.Content as Control;
        var root = content is not null && ShellHost.IsVisualAncestorOf(content) ? content : ShellHost;
        return root.GetVisualDescendants().OfType<Control>().Prepend(root)
            .Any(control => control.Focusable && control.IsTabStop && control.IsEffectivelyEnabled &&
                control.IsEffectivelyVisible && control is not ScrollViewer && control.Focus(NavigationMethod.Tab));
    }

    private void Root_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        // This is the final host-level fallback in the routed keyboard chain. A managed
        // application window gets the same key first and can consume it to leave only its
        // own full-screen mode.
        if (e.Key == Key.Escape && _isFullScreen)
        {
            SetFullScreen(false);
            e.Handled = true;
            return;
        }

        // Let applications consume F6 first. Only switch between the desktop and host chrome.
        if (e.Key == Key.F6 && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift && !ConnectionInfo.IsVisible &&
            _systemUi?.IsOverviewVisible != true && App.Services.GetService<IWindowManager>()?.IsSystemModalOpen != true)
        {
            if (ConnectionBar.IsKeyboardFocusWithin)
            {
                e.Handled = ReturnFromConnectionBar();
            }
            else if (ShellHost.IsKeyboardFocusWithin)
            {
                ConnectionBar.IsVisible = true;
                e.Handled = InfoButton.Focus(NavigationMethod.Tab);
            }
            return;
        }

        if (e.Key != Key.I || e.KeyModifiers != (KeyModifiers.Control | KeyModifiers.Shift))
            return;

        e.Handled = true;
        App.Services.GetRequiredService<NetworkInspectorWindowService>().Open();
    }

    private void ConnectionBar_OnPointerEntered(object? sender, PointerEventArgs e) => _hideBarTimer.Stop();

    private void ConnectionBar_OnPointerExited(object? sender, PointerEventArgs e) => ScheduleConnectionBarHide();

    private void ConnectionDragHandle_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_isDraggingConnectionBar || e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Left: _connectionBarOffset -= 16; break;
            case Key.Right: _connectionBarOffset += 16; break;
            case Key.Home: _connectionBarOffset = -Bounds.Width; break;
            case Key.End: _connectionBarOffset = Bounds.Width; break;
            case Key.Space: _connectionBarOffset = 0; break;
            default: return;
        }
        ApplyConnectionBarOffset();
        e.Handled = true;
    }

    private void ConnectionDragHandle_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || sender is not Control handle)
            return;

        _isDraggingConnectionBar = true;
        _connectionDragStart = e.GetPosition(this);
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    private void ConnectionDragHandle_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDraggingConnectionBar || sender is not Control handle || e.Pointer.Captured != handle)
            return;

        var current = e.GetPosition(this);
        _connectionBarOffset += current.X - _connectionDragStart.X;
        _connectionDragStart = current;
        ApplyConnectionBarOffset();
        e.Handled = true;
    }

    private void ConnectionDragHandle_OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDraggingConnectionBar || sender is not Control handle)
            return;

        _isDraggingConnectionBar = false;
        if (e.Pointer.Captured == handle)
            e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void ApplyConnectionBarOffset()
    {
        // The bar is centred by layout, so retain only a bounded horizontal translation.
        var left = (Bounds.Width - ConnectionBar.Bounds.Width) / 2;
        if (left <= 0) return;
        // Reserve the icon and its margins only while the native caption is visible.
        var iconSpace = _isFullScreen ? 0 : HostIcon.Margin.Left + HostIcon.Width + HostIcon.Margin.Right;
        var minimum = iconSpace + 8 - left;
        var maximum = left - 8 - (_isFullScreen ? 0 : CaptionActions.Bounds.Width);
        _connectionBarOffset = Math.Clamp(_connectionBarOffset, minimum, Math.Max(minimum, maximum));
        HostTitle.MaxWidth = Math.Max(0, left + _connectionBarOffset - iconSpace - 8);
        ConnectionBar.RenderTransform = new TranslateTransform(_connectionBarOffset, 0);
        // Both surfaces are centred. Align their leading edges so the panel follows the server button.
        ConnectionInfo.RenderTransform = new TranslateTransform(
            _connectionBarOffset + (ConnectionInfo.Width - ConnectionBar.Bounds.Width) / 2, 0);
    }

    private void ScheduleConnectionBarHide()
    {
        if (_isFullScreen && !_isPinned)
        {
            _hideBarTimer.Stop();
            _hideBarTimer.Start();
        }
    }

    private void HideConnectionBar()
    {
        _hideBarTimer.Stop();
        if (_isFullScreen && !_isPinned && !ConnectionInfo.IsVisible && !_keyboardOnBar && !ConnectionBar.IsPointerOver)
            ConnectionBar.IsVisible = false;
    }

    private void RefreshLocalizedText()
    {
        PinMark.Classes.Set("pinned", _isPinned);
        SetActionLabel(PinButton, _isPinned
            ? T("shell.connection_bar.unpin_tooltip", "Unpin connection bar")
            : T("shell.connection_bar.pin_tooltip", "Pin connection bar"));
        EnterMark.IsVisible = !_isFullScreen;
        ExitMark.IsVisible = _isFullScreen;
        SetActionLabel(FullScreenButton, _isFullScreen
            ? T("shell.full_screen.exit", "Exit full screen")
            : T("shell.full_screen.enter_tooltip", "Enter full screen"));
    }

    private static void SetActionLabel(Button button, string label)
    {
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
    }

    private string T(string key, string englishFallback) => _localization.Get(key, englishFallback);
}

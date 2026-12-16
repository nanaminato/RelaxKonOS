using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.ViewModels.Login;
using RelaxKonOS.Client.ViewModels.Shell;
using RelaxKonOS.Client.Views;
using RelaxKonOS.Client.Views.Login;
using Microsoft.Extensions.DependencyInjection;

namespace RelaxKonOS.Client;

public partial class App : Application
{
    /// <summary>Root DI container for the RelaxKonOS client shell.</summary>
    public static IServiceProvider Services { get; private set; } = default!;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override async void OnFrameworkInitializationCompleted()
    {
        // The catalog repair writes descriptor files asynchronously.  Keep the UI thread free
        // while it runs; synchronously waiting here deadlocks its continuation before the login
        // window can be created.
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime startupDesktop)
        {
            startupDesktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            // Recovery runs before DI and disk-backed preferences. Install an in-memory
            // default palette so its controls render before the normal appearance service exists.
            using var startupAppearance = new Services.Theming.AppearanceService(this,
                new Services.Theming.SystemStyleRegistry());
            var preparation = await Views.StartupDataDirectoryWindow.PrepareAsync();
            if (!preparation.Ready)
            {
                startupDesktop.Shutdown();
                return;
            }
            startupDesktop.Exit += (_, _) => preparation.Profile?.Dispose();
        }

        Services = await Bootstrapper.BuildAsync(this);
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime exitDesktop)
        {
            var forwards = Services.GetRequiredService<Apps.PortForwarding.PortForwardingHost>();
            exitDesktop.Exit += (_, _) => forwards.Dispose();
        }
        // Install the sole palette + system-style source before the first (login) window is created.
        _ = Services.GetRequiredService<RelaxKonOS.Client.Services.Theming.AppearanceService>();

        // The caption marks are geometry with no text in them, and the window manager owns the chrome
        // but has no resource table - so the words for the three actions come from here, and follow the
        // display language the same way every other string does.
        var localization = Services.GetRequiredService<LocalizationService>();
        void ApplyCaptionLabels() => RelaxKonOS.WindowManager.WindowCaptionLabels.Current.Apply(
            localization.Get("common.minimize", "Minimize"),
            localization.Get("common.maximize", "Maximize"),
            localization.Get("common.restore", "Restore"),
            localization.Get("common.close", "Close"),
            localization.Get("common.snapLeft", "Snap left"),
            localization.Get("common.snapRight", "Snap right"));
        ApplyCaptionLabels();
        localization.LanguageChanged += (_, _) => ApplyCaptionLabels();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // 启动分叉（mstsc 风格）：先弹独立登录窗，登录成功后再进入桌面。
            // OnExplicitShutdown 防止登录窗→桌面切换时进程提前退出。
            var session = Services.GetRequiredService<IAuthSession>();
            var notificationPreferences = Services.GetRequiredService<LoginNotificationPreferenceStore>();
            var loginViewModel = Services.GetRequiredService<LoginViewModel>();
            MainWindow? mainWindow = null;
            var replacingMainWindow = false;
            var shutdownRequested = false;
            LoginWindow CreateLoginWindow()
            {
                loginViewModel.BeginWindowSession();
                var window = new LoginWindow { DataContext = loginViewModel };
                window.Closed += (_, _) =>
                {
                    // ShutdownMode is explicit so the login-to-desktop window swap can complete.
                    // A login window closed by the user must still end the application.
                    if (mainWindow is not null || shutdownRequested) return;
                    shutdownRequested = true;
                    desktop.Shutdown();
                };
                return window;
            }
            var loginWindow = CreateLoginWindow();
            desktop.MainWindow = loginWindow;
            loginWindow.Show();

            session.StateChanged += (_, e) =>
            {
                // 切换到桌面必须在 UI 线程执行。
                Dispatcher.UIThread.Post(async () =>
                {
                    if (shutdownRequested) return;

                    if (e.State == AuthSessionState.Unauthenticated
                        && session.State == AuthSessionState.Unauthenticated
                        && e.EndReason is AuthSessionEndReason.RefreshTokenInvalid or AuthSessionEndReason.UserSignedOut
                        && mainWindow is not null)
                    {
                        replacingMainWindow = true;
                        // The singleton window manager survives the shell window. End the old
                        // workspace before another Server or SSH session can attach to it.
                        Services.GetRequiredService<RelaxKonOS.Client.Services.SystemUi.SystemUiCoordinator>().DismissOverviewForSessionEnd();
                        var windows = Services.GetRequiredService<RelaxKonOS.WindowManager.IWindowManager>();
                        foreach (var window in windows.Windows.ToArray())
                            windows.ForceClose(window);
                        mainWindow.Close();
                        mainWindow = null;
                        loginWindow = CreateLoginWindow();
                        desktop.MainWindow = loginWindow;
                        loginWindow.Show();
                        await loginViewModel.LoadSavedProfilesAsync();
                        if (e.EndReason == AuthSessionEndReason.RefreshTokenInvalid)
                            loginViewModel.ShowSessionExpiredMessage();
                        replacingMainWindow = false;
                        return;
                    }

                    if (e.State != AuthSessionState.Authenticated || session.State != AuthSessionState.Authenticated || mainWindow is not null)
                        return;
                    if (e.RememberedProfileSaveResult is { } saveResult
                        && saveResult != RememberedProfileSaveResult.Saved
                        && !notificationPreferences.IsPasswordSaveWarningDismissed())
                        await ShowRememberedProfileSaveWarningAsync(loginWindow, saveResult, notificationPreferences);

                    if (shutdownRequested || session.State != AuthSessionState.Authenticated || mainWindow is not null) return;

                    var shell = Services.GetRequiredService<DesktopShellViewModel>();
                    mainWindow = new MainWindow { DataContext = shell };
                    desktop.MainWindow = mainWindow;
                    mainWindow.Show();
                    loginWindow.CloseForDesktop();
                    mainWindow.Closed += (_, _) =>
                    {
                        if (!replacingMainWindow)
                            desktop.Shutdown();
                    };
                });
            };

            Services.GetRequiredService<SshDesktopSession>().Connected += (_, _) =>
                Dispatcher.UIThread.Post(() =>
                {
                    if (shutdownRequested || mainWindow is not null || !Services.GetRequiredService<SshDesktopSession>().IsConnected) return;
                    var shell = Services.GetRequiredService<DesktopShellViewModel>();
                    shell.PopulateDesktop();
                    mainWindow = new MainWindow { DataContext = shell };
                    mainWindow.DesktopReady += (_, _) =>
                    {
                        var ssh = Services.GetRequiredService<SshDesktopSession>();
                        if (ssh.IsConnected && ssh.DevicePreferences.Value.OpenTerminalOnSshLogin)
                            shell.OpenTerminalCommand.Execute(null);
                    };
                    desktop.MainWindow = mainWindow;
                    mainWindow.Show();
                    loginWindow.CloseForDesktop();
                    mainWindow.Closed += (_, _) => desktop.Shutdown();
                });

            // Keep the login window visible so the user can choose one of several remembered servers.
            // Selecting an entry with a saved password logs in without asking for it.
            _ = loginViewModel.LoadSavedProfilesAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static async Task ShowRememberedProfileSaveWarningAsync(
        Window owner, RememberedProfileSaveResult saveResult,
        LoginNotificationPreferenceStore notificationPreferences)
    {
        var localization = Services.GetRequiredService<LoginLocalizationService>();
        var messageKey = saveResult == RememberedProfileSaveResult.SecureStorageUnavailable
            ? "login.password_save.secure_storage_unavailable"
            : "login.password_save.local_storage_failed";
        var fallback = saveResult == RememberedProfileSaveResult.SecureStorageUnavailable
            ? "You signed in, but the password could not be saved securely. The server and username were saved. " +
              "On Linux, start or unlock a Secret Service provider such as GNOME Keyring or KWallet, then sign in again."
            : "You signed in, but RelaxKonOS could not save this remembered connection. Check that the system credential store and local data directory are available, then sign in again.";

        var dialog = new Window
        {
            Title = localization.Get("login.password_save.title", "Password not saved"),
            Width = 500,
            MinHeight = 190,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var acknowledge = new Button
        {
            Content = localization.Get("common.ok", "OK"),
            MinWidth = 88,
            Padding = new Thickness(16, 6),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var doNotShowAgain = new CheckBox
        {
            Content = localization.Get("login.password_save.do_not_show_again", "Don't show this again"),
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        acknowledge.Click += (_, _) =>
        {
            if (doNotShowAgain.IsChecked == true)
                notificationPreferences.DismissPasswordSaveWarning();
            dialog.Close();
        };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 18,
            Children =
            {
                new TextBlock
                {
                    Text = localization.Get(messageKey, fallback),
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 13,
                },
                doNotShowAgain,
                acknowledge,
            },
        };
        await dialog.ShowDialog(owner);
    }
}

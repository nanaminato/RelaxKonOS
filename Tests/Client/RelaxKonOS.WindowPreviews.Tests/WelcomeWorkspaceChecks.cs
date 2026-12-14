using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Media.Imaging;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RelaxKonOS.App.Welcome;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Runtime;
using RelaxKonOS.Protocol.Desktop;

internal static class WelcomeWorkspaceChecks
{
    public static void Run(ShellSettings settings, ISystemLanguage language, IServiceProvider services)
    {
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        windows.Attach(new Canvas { Width = 1200, Height = 800 });
        var manager = new ApplicationManager(windows, services);
        var notebook = new LaunchProbe("relaxkonos.notepad");
        var installer = new LaunchProbe("relaxkonos.appinstaller");
        var app = new WelcomeApp();
        var context = DispatchProxy.Create<IExternalAppContext, ImageViewerPackageFixture>();
        var fixture = (ImageViewerPackageFixture)(object)context;
        fixture.Initialize(windows, language, app.Manifest.Id);
        var activation = new ActivationProbe(manager, app.Manifest.Id);
        fixture.Activations = activation;

        settings.Language = "zh-CN";
        app.ActivateAsync(context).GetAwaiter().GetResult();
        var window = windows.Windows.Single();
        var view = (WelcomeView)window.View.Content!;
        var button = view.FindControl<Button>("OpenNotebookButton")!;
        window.View.Content = null;
        var narrow = new Window { Width = 320, Height = 360, Content = view };
        narrow.Show();
        var appearance = settings.Appearance;
        try
        {
            foreach (var mode in new[] { ThemeKind.Light, ThemeKind.Dark })
            foreach (var (width, height) in new[] { (320, 360), (720, 480) })
            foreach (var culture in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.Appearance = appearance with { Mode = mode };
                narrow.Width = width;
                narrow.Height = height;
                settings.Language = culture;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                narrow.UpdateLayout();
                var recovery = view.FindControl<Button>("RecoveryButton")!;
                Check(recovery.Classes.Contains("primary") &&
                    view.GetVisualDescendants().OfType<Button>().Count(b => b.Classes.Contains("primary")) == 1,
                    culture + " only the recovery action has primary emphasis.");
                Check(recovery.IsFocused, culture + " failed launch focuses recovery.");
                foreach (var (name, kind) in new[] { ("OpenExplorerButton", "Folder"), ("OpenNotebookButton", "Edit"), ("OpenSettingsButton", "Settings") })
                {
                    var launch = view.FindControl<Button>(name)!;
                    var icon = launch.GetVisualDescendants().OfType<RelaxKonOS.UI.Imaging.WorkspaceIcon>().Single();
                    var label = launch.GetVisualDescendants().OfType<TextBlock>().Single();
                    Check(icon.Kind == kind && icon.Bounds.Width == 20 && label.Text == launch.Content as string &&
                        label.Bounds.Height <= launch.Bounds.Height && label.TextLayout.TextLines.All(line => !line.HasCollapsed),
                        culture + " visible launcher icon and full label: " + name);
                }
                foreach (var name in new[] { "OpenExplorerButton", "OpenNotebookButton", "OpenSettingsButton", "RecoveryButton", "DismissNotice" })
                {
                    var action = view.FindControl<Button>(name)!;
                    Check(action.Bounds.Width > 0 && action.Bounds.Width <= width - 40 && action.Focus(), $"{culture} {width} keyboard access: " + name);
                }
                Dispatcher.UIThread.RunJobs();
                narrow.UpdateLayout();
                var dismiss = view.FindControl<Button>("DismissNotice")!;
                var corner = dismiss.TranslatePoint(new Point(dismiss.Bounds.Width, dismiss.Bounds.Height), narrow);
                Check(corner is { } edge && edge.X <= width && edge.Y <= height, culture + " dismiss stays inside the viewport.");
                var output = Directory.CreateDirectory(Path.Combine(System.AppContext.BaseDirectory, "preview-qa"));
                using var frame = narrow.CaptureRenderedFrame() ?? throw new Exception("Missing Welcome preview.");
                var suffix = mode == ThemeKind.Light && width == 320 ? "" : $"-{mode}-{width}";
                frame.Save(Path.Combine(output.FullName, $"welcome-{culture}{suffix}.png"), new PngBitmapEncoderOptions());
                narrow.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                narrow.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Check(button.IsFocused && !recovery.IsEffectivelyVisible, culture + " Escape returns to the original action.");
                Dispatcher.UIThread.RunJobs();
                narrow.UpdateLayout();
                using var homeFrame = narrow.CaptureRenderedFrame() ?? throw new Exception("Missing Welcome home preview.");
                homeFrame.Save(Path.Combine(output.FullName, $"welcome-home-{culture}{suffix}.png"), new PngBitmapEncoderOptions());
                var files = view.FindControl<Button>("OpenExplorerButton")!;
                files.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                recovery.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                view.FindControl<Button>("DismissNotice")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(files.IsFocused && !recovery.IsEffectivelyVisible, culture + " dismiss restores the latest failed launch.");
            }
        }
        finally { settings.Appearance = appearance; narrow.Content = null; narrow.Close(); window.View.Content = view; }

        foreach (var (culture, title, label) in new[]
        {
            ("zh-CN", "欢迎", "记事本"),
            ("en-US", "Welcome", "Notebook"),
            ("ja-JP", "ようこそ", "メモ帳"),
        })
        {
            settings.Language = culture;
            Dispatcher.UIThread.RunJobs();
            Check(window.Title == title && Equals(button.Content, label) && Avalonia.Automation.AutomationProperties.GetName(button) == label, $"Welcome did not localize to {culture}.");
        }

        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var notice = view.FindControl<Border>("LaunchNotice")!;
        var error = view.FindControl<TextBlock>("LaunchError")!;
        var install = view.FindControl<Button>("RecoveryButton")!;
        Check(notice.IsVisible && error.Text == "メモ帳を開けません。" && install.IsVisible, "Missing Notebook offers installation.");
        settings.Language = "zh-CN";
        Dispatcher.UIThread.RunJobs();
        Check(error.Text == "无法打开记事本。", "Visible errors follow language changes.");
        install.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(install.IsVisible && Equals(install.Content, "重试") && error.Text == "无法打开应用安装器。", "Installer failure offers direct retry.");
        settings.Language = "en-US";
        Dispatcher.UIThread.RunJobs();
        Check(Equals(install.Content, "Retry") && installer.Launches == 0, "Changing language keeps retry without launching.");
        manager.Register(installer);
        install.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(installer.Launches == 1 && !notice.IsVisible, "Explicit installer launch dismisses the notice.");
        settings.Language = "ja-JP";
        Dispatcher.UIThread.RunJobs();
        manager.Register(notebook);
        activation.NextStatus = AppActivationStatus.Unavailable;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(notice.IsVisible && Equals(install.Content, "再試行") && notebook.Launches == 0,
            "An unavailable registered application offers retry without opening the installer.");
        settings.Language = "zh-CN";
        Dispatcher.UIThread.RunJobs();
        Check(Equals(install.Content, "重试") && error.Text == "无法打开记事本。", "Retry retains the original target across languages.");
        install.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!notice.IsVisible && notebook.Launches == 1 && installer.Launches == 1, "Retry only opens the original application.");
        settings.Language = "ja-JP";
        Dispatcher.UIThread.RunJobs();
        activation.NextStatus = AppActivationStatus.AvailabilityCheckPending;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!notice.IsVisible && notebook.Launches == 1 && installer.Launches == 1, "A pending availability check needs no recovery action.");
        var explorer = new LaunchProbe("relaxkonos.explorer");
        var preferences = new LaunchProbe("relaxkonos.settings");
        manager.Register(explorer);
        manager.Register(preferences);
        view.FindControl<Button>("OpenExplorerButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        view.FindControl<Button>("OpenSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(explorer.Launches == 1 && preferences.Launches == 1, "Welcome launches the requested files or settings workspace.");
        var invalid = manager.Activate(new(new Uri("relaxkonos://applications/relaxkonos.notepad?other=1")));
        Check(invalid.Status == AppActivationStatus.InvalidUri && notebook.Launches == 1, "A launch route cannot carry query parameters.");

        windows.Close(window);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(notebook.Launches == 1, "Closed Welcome cannot launch applications.");
        settings.Language = "en-US";
        Dispatcher.UIThread.RunJobs();
        Check(window.Title == "ようこそ", "The closed Welcome window must stop following language changes.");
        Console.WriteLine("PASS: external Welcome uses three languages, releases its language subscription and opens Notebook or App Installer.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class LaunchProbe(string id) : RemoteApplicationBase
    {
        public int Launches { get; private set; }
        public override ApplicationManifest Manifest { get; } = new(new AppId(id), id);
        public override void Activate(RelaxKonOS.AppSDK.AppContext context) => Launches++;
    }

    private sealed class ActivationProbe(ApplicationManager manager, AppId source) : IAppActivation
    {
        public AppActivationStatus? NextStatus { get; set; }
        public AppActivationResult Activate(Uri uri, bool userInitiated = true, string? correlationId = null)
        {
            if (NextStatus is not { } status) return manager.Activate(new(uri, source, userInitiated, correlationId));
            NextStatus = null;
            return new AppActivationResult(status);
        }
    }
}

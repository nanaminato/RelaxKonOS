using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Threading;
using RelaxKonOS.App.CodeEditor;
using RelaxKonOS.App.Explorer;
using RelaxKonOS.App.ImageViewer;
using RelaxKonOS.App.Notepad;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.Client.Apps.Explorer.Views;
using RelaxKonOS.Client.Apps.Explorer.ViewModels;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.WindowManager;
using Rect = RelaxKonOS.Core.Primitives.Rect;
using WindowManager = RelaxKonOS.WindowManager.WindowManager;

internal static partial class NotepadWorkspaceChecks
{
    public class DesktopFileAuth : NotepadAuthFixture
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_ServiceId" => "linux-file-session",
            "add_StateChanged" or "remove_StateChanged" => null,
            _ => base.Invoke(method, args),
        };
    }

    // Only a closed set of read requests may cross the pipe. PAM and issued tokens stay on Linux.
    private sealed class FileSessionHandler(string folder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            var path = Uri.UnescapeDataString(uri.Query);
            var action = uri.AbsolutePath switch
            {
                FileApiRoutes.List when path == "?path=" + folder => "list",
                FileApiRoutes.Download when path == "?path=" + folder + "/sample.svg" => "image",
                FileApiRoutes.Content when path == "?path=" + folder + "/note.txt" => "text",
                _ => throw new InvalidDataException("Unexpected desktop test resource.")
            };
            if (request.Method != HttpMethod.Get) throw new InvalidOperationException("Unexpected write.");
            Console.WriteLine("READ " + action);
            var line = Console.ReadLine();
            if (line is not { Length: > 0 and < 65536 }) throw new InvalidDataException("No fixture response.");
            var content = new ByteArrayContent(Convert.FromBase64String(line));
            if (action == "image") content.Headers.ContentDisposition = new("attachment") { FileName = "sample.svg" };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    internal static void RunLinuxFileSession(ShellSettings settings, LocalizationService language)
    {
        var folder = Console.ReadLine() ?? "";
        if (!Regex.IsMatch(folder, @"^/var/tmp/rk-user-check\.[A-Za-z0-9]{8}/home/native$")) throw new InvalidDataException();
        var current = Console.ReadLine() switch { "first" => false, "fresh" => true, _ => throw new InvalidDataException() };
        var expected = current ? "second revision" : "first revision";
        using var http = new HttpClient(new FileSessionHandler(folder));
        var memory = new UsageMemoryStore(Path.Combine(AppContext.BaseDirectory, "preview-qa", "linux-file-session.json"));
        var auth = DispatchProxy.Create<IAuthSession, DesktopFileAuth>();
        var files = new ExplorerClient(http, auth, memory);
        var manager = new WindowManager();
        var canvas = new Canvas { Width = 1100, Height = 800 };
        var host = new Window { Width = 1100, Height = 800, Content = canvas, ShowInTaskbar = false, ShowActivated = false };
        using var explorer = new ExplorerViewModel(files,
            windowTabs: new ExplorerTabs(LocalizedText.Get, ExplorerBreadcrumb.IsRoot));
        try
        {
            host.Show();
            manager.Attach(canvas);
            manager.SetHostBounds(new Rect(0, 0, 1100, 800));
            Wait(explorer.NavigateToAsync(folder));
            var listing = new ExplorerMainView { DataContext = explorer };
            var browser = manager.Create(new WindowCreateOptions(new AppId("test.explorer"), "Explorer", listing, new Rect(10, 10, 960, 640)));
            listing.AttachWindowHeader(browser);
            Dispatcher.UIThread.RunJobs();
            Check(explorer.Entries.Select(entry => entry.Name).Order().SequenceEqual(
                new[] { current ? "fresh.txt" : "first.txt", "note.txt", "sample.svg" }), "Stale directory listing.");
            manager.ForceClose(browser);
            var preferences = new WorkspacePreferencesFixture();
            var defaults = new DefaultAppRegistry();
            var grants = new PermissionFixture();
            var factory = new RelaxKonOS.Client.Services.AppPermissions.ExternalAppContextFactory(grants, grants,
                language, settings, preferences, auth, defaults, manager, null!, files,
                new RelaxKonOS.Client.Services.ServerCenter.SshDesktopSession(null!, settings), null!, null!, null!, null!, null!, memory,
                new TextEditorEncodingSettings(settings, preferences, auth, defaults), null!, null!, null!);
            var image = new ImageViewerApp();
            Wait(image.OpenFileAsync(factory.Create(image.Manifest), folder + "/sample.svg"));
            var window = manager.Windows.Single();
            var viewer = (ImageViewerViewModel)((Control)window.View.Content!).DataContext!;
            Check(viewer.HasImage && viewer.PixelWidth == (current ? 180 : 120) && viewer.PixelHeight == 60, "Stale image.");
            manager.ForceClose(window);
            Check(!viewer.HasImage, "Closed viewer retained decoded image.");
            var text = new NotepadApp();
            Wait(text.OpenFileAsync(factory.Create(text.Manifest), folder + "/note.txt"));
            window = manager.Windows.Single();
            var note = (NotepadViewModel)((Control)window.View.Content!).DataContext!;
            Check(note.Text == expected && !note.IsDirty, "Stale Notepad content.");
            manager.ForceClose(window);
            var code = new CodeEditorPackageApp();
            Wait(code.OpenFileAsync(factory.Create(code.Manifest), folder + "/note.txt"));
            window = manager.Windows.Single();
            var editor = (CodeEditorViewModel)((Control)window.View.Content!).DataContext!;
            Check(editor.Text == expected && !editor.IsDirty, "Stale Code Editor content.");
            manager.ForceClose(window);
            Console.WriteLine("PASS native file session");
        }
        finally
        {
            foreach (var window in manager.Windows.ToArray()) manager.ForceClose(window);
            host.Close();
        }
    }
}

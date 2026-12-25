using Rect = RelaxKonOS.Core.Primitives.Rect;
using RelaxKonOS.Client.Localization;
using System.Reflection;
using Avalonia.Controls;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.TextEditor;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.WorkspaceSettings;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Runtime;
using WindowManager = RelaxKonOS.WindowManager.WindowManager;
using System.Runtime.Loader;

internal static partial class NotepadWorkspaceChecks
{
    internal sealed record LoopbackTarget(int Port, string Secret, string Path, bool? FirstWriter);

    private sealed class LoopbackHandler(LoopbackTarget target) : DelegatingHandler(
        new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    {
        public int LastWriteStatus { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath is not (RelaxKonOS.Protocol.Files.FileApiRoutes.Content or RelaxKonOS.Protocol.Files.FileApiRoutes.ConditionalContent))
                throw new InvalidOperationException("Unexpected file request.");
            request.RequestUri = new UriBuilder("http", "127.0.0.1", target.Port, uri.AbsolutePath) { Query = uri.Query }.Uri;
            request.Headers.Add("X-Test", target.Secret);
            var response = await base.SendAsync(request, ct);
            if (request.Method == HttpMethod.Put) LastWriteStatus = (int)response.StatusCode;
            return response;
        }
    }

    internal sealed class InstalledEditorFixture : IDisposable
    {
        private readonly Dictionary<string, byte[]> _files = [];
        private readonly FileTransport _transport;
        private readonly HttpClient _http;

        private readonly LoopbackTarget? _loopback;
        private readonly LoopbackHandler? _handler;

        public InstalledEditorFixture(LoopbackTarget? loopback)
        {
            _loopback = loopback;
            _transport = new FileTransport { CapacityFiles = _files };
            _handler = loopback is null ? null : new LoopbackHandler(loopback);
            _http = new HttpClient(_handler is null ? _transport : _handler);
        }

        public ExternalAppContextFactory CreateContext(WindowManager manager, ShellSettings settings,
            ISystemLanguage language, UsageMemoryStore memory)
        {
            var auth = DispatchProxy.Create<IAuthSession, NotepadAuthFixture>();
            var permission = new PermissionFixture { Write = AppPermissionStatus.Undecided };
            var preferences = new WorkspacePreferencesFixture();
            var defaults = new DefaultAppRegistry();
            var encoding = new TextEditorEncodingSettings(settings, preferences, auth, defaults);
            return new ExternalAppContextFactory(permission, permission, language, settings, preferences, auth, defaults,
                manager, null!, new ExplorerClient(_http, auth, memory), new SshDesktopSession(null!, settings),
                null!, null!, null!, null!, null!, memory, encoding, null!, null!, null!);
        }

        public async Task CheckAsync(ApplicationManager apps, WindowManager windows, AppId id, string path, ShellSettings settings)
        {
            var original = (settings.NotepadDefaultEncoding, settings.CodeEditorDefaultEncoding);
            try
            {
                settings.NotepadDefaultEncoding = settings.CodeEditorDefaultEncoding = "UTF-8";
                windows.Attach(new Canvas { Width = 1100, Height = 800 });
                windows.SetHostBounds(new Rect(0, 0, 1100, 800));
                if (_loopback is null) _files[path] = "base"u8.ToArray();
                else path = _loopback.Path;
                Check(apps.OpenFile(id, path), "Installed application declined the fixture file.");
                for (var i = 0; i < 200 && windows.Windows.Count == 0; i++) await Task.Delay(20);
                var window = windows.Windows.Single();
                var model = ((Control)window.View.Content!).DataContext!;
                await CheckSaveAsync(model, path);
                windows.ForceClose(window);
                if (_loopback is { FirstWriter: null })
                {
                    // Discard only this test's conflicting draft. The next window must bind the external revision.
                    Check(apps.OpenFile(id, path), "The installed editor declined to reopen the same path.");
                    for (var i = 0; i < 200 && windows.Windows.Count == 0; i++) await Task.Delay(20);
                    var reopened = windows.Windows.Single();
                    var current = ((Control)reopened.View.Content!).DataContext!;
                    var text = current.GetType().GetProperty("Text")!;
                    var dirty = current.GetType().GetProperty("IsDirty")!;
                    for (var i = 0; i < 200 && !Equals(text.GetValue(current), "external"); i++) await Task.Delay(20);
                    Check(!ReferenceEquals(model, current) && Equals(text.GetValue(current), "external") &&
                          Equals(dirty.GetValue(current), false) && Equals(current.GetType().GetProperty("CurrentPath")!.GetValue(current), path),
                          "The reopened editor inherited a stale draft or missed the external write.");
                    text.SetValue(current, "reopened");
                    await SubmitAsync(current);
                    Check(_handler!.LastWriteStatus == 200 && Equals(dirty.GetValue(current), false),
                        "Reopened editor did not save against the external revision.");
                    windows.ForceClose(reopened);
                    Console.WriteLine($"PASS: {id.Value} new window reopened external content and saved with its revision.");
                }
                if (_loopback?.FirstWriter is null)
                    Console.WriteLine($"PASS: {id.Value} installed package conditional save and external conflict.");
            }
            finally { (settings.NotepadDefaultEncoding, settings.CodeEditorDefaultEncoding) = original; }
        }

        public HttpClient FileClient => _http;

        public async Task CheckGitAsync(Control workspace)
        {
            var path = _loopback?.Path ?? "/files/embedded.cs";
            if (_loopback is null) _files[path] = "base"u8.ToArray();
            var model = workspace.FindControl<Control>("EditorPane")?.DataContext
                ?? throw new InvalidOperationException("Installed Git workspace has no editor.");
            var type = model.GetType();
            Task Open(bool reload, bool discard) => (Task)type.GetMethod("OpenPathAsync")!
                .Invoke(model, [path, reload, discard, "UTF-8"])!;
            await Open(false, false);
            Check(Equals(type.GetProperty("IsProjectWorkspace")!.GetValue(model), true),
                "The installed Git editor must enforce the project byte limit.");
            await CheckSaveAsync(model, path);
            var text = type.GetProperty("Text")!;
            var dirty = type.GetProperty("IsDirty")!;
            await Open(true, false);
            Check(Equals(text.GetValue(model), "draft") && Equals(dirty.GetValue(model), true),
                "An unconfirmed refresh discarded the conflicting project draft.");
            await Open(true, true);
            Check(Equals(text.GetValue(model), "external") && Equals(dirty.GetValue(model), false),
                "Explicit discard must reload the external bytes before another edit.");

            if (_loopback is not null) return;
            var limit = GitTextFileWrite.MaximumBytes;
            var exact = new string('汉', limit / 3) + new string('x', limit % 3);
            text.SetValue(model, exact + "x");
            await SubmitAsync(model);
            Check(Equals(dirty.GetValue(model), true) && _files[path].AsSpan().SequenceEqual("external"u8)
                && _transport.PlainRequests == 0 && _transport.ConditionalRequests == 2,
                "An oversized project draft must not reach the file transport.");
            text.SetValue(model, exact);
            await SubmitAsync(model);
            Check(Equals(dirty.GetValue(model), false) && _files[path].Length == limit
                && _files[path].AsSpan().SequenceEqual(System.Text.Encoding.UTF8.GetBytes(exact))
                && _transport.LastCondition == (path, GitTextFileWrite.Version("external"u8.ToArray()))
                && _transport.PlainRequests == 0 && _transport.ConditionalRequests == 3,
                "An exact-limit project save must use the explicitly refreshed baseline.");
            Console.WriteLine("PASS: installed Git embedded editor conditional save, conflict, discard and UTF-8 limit.");
        }

        private static Task SubmitAsync(object model)
        {
            var save = model.GetType().GetProperty("SaveCommand")!.GetValue(model)!;
            return (Task)save.GetType().GetMethod("ExecuteAsync", [typeof(object)])!.Invoke(save, [null])!;
        }

        private async Task CheckSaveAsync(object model, string path)
        {
            var type = model.GetType();
            Check(AssemblyLoadContext.GetLoadContext(type.Assembly) != AssemblyLoadContext.Default,
                "The editor must run from the installed package, outside the test host assembly context.");
            var text = type.GetProperty("Text")!;
            var dirty = type.GetProperty("IsDirty")!;
            var initial = _loopback?.FirstWriter is null ? "base" : "原文\r\nbase";
            for (var i = 0; i < 200 && !Equals(text.GetValue(model), initial); i++) await Task.Delay(20);
            Check(Equals(text.GetValue(model), initial) && Equals(type.GetProperty("CurrentPath")!.GetValue(model), path),
                "Installed editor did not load the requested bytes.");
            if (_loopback?.FirstWriter is bool first)
            {
                Check(Equals(type.GetProperty("EncodingName")!.GetValue(model), "UTF-8 BOM"),
                    "The installed editor ignored the file BOM under the plain UTF-8 default.");
                var draft = first ? "保存\r\nwinner" : "草稿\r\npending";
                text.SetValue(model, draft);
                await SubmitAsync(model);
                Check(Equals(dirty.GetValue(model), !first) && Equals(text.GetValue(model), draft)
                    && Equals(type.GetProperty("CurrentPath")!.GetValue(model), path),
                    "Shared file save lost the submitted text, path or conflict state.");

                var destination = path + ".copy.txt";
                var copy = first ? "副本 A" : "副本 B";
                text.SetValue(model, copy);
                type.GetProperty("RequestSavePathAsync")!.SetValue(model,
                    new Func<string, Task<string?>>(_ => Task.FromResult<string?>(destination)));
                var saveAs = type.GetProperty("SaveAsCommand")!.GetValue(model)!;
                _handler!.LastWriteStatus = 0;
                await (Task)saveAs.GetType().GetMethod("ExecuteAsync", [typeof(object)])!.Invoke(saveAs, [null])!;
                var created = _handler.LastWriteStatus == 200;
                Check(_handler.LastWriteStatus is 200 or 409 && Equals(dirty.GetValue(model), !created)
                    && Equals(text.GetValue(model), copy)
                    && Equals(type.GetProperty("CurrentPath")!.GetValue(model), created ? destination : path),
                    $"Shared Save As lost the submitted text, path or dirty state (HTTP {_handler.LastWriteStatus}).");
                return;
            }
            text.SetValue(model, "first");
            await SubmitAsync(model);
            if (_loopback is not null)
            {
                Check(Equals(dirty.GetValue(model), false), "Loopback save did not complete.");
                async Task CheckInterruptedAsync(string submitted, bool matches)
                {
                    text.SetValue(model, submitted);
                    await SubmitAsync(model);
                    Check(Equals(dirty.GetValue(model), !matches) && Equals(text.GetValue(model), submitted)
                        && Equals(type.GetProperty("CurrentPath")!.GetValue(model), path),
                        "Interrupted write must preserve the draft unless a read confirms the submitted bytes.");
                }
                await CheckInterruptedAsync("fails", false);
                await CheckInterruptedAsync("saved", true);
                await CheckInterruptedAsync("split", false);
                text.SetValue(model, "draft");
                await SubmitAsync(model);
                Check(Equals(dirty.GetValue(model), true) && Equals(text.GetValue(model), "draft"),
                    "Loopback conflict did not preserve the draft.");
                return;
            }
            Check(Equals(dirty.GetValue(model), false) && _files[path].AsSpan().SequenceEqual("first"u8)
                && _transport.LastCondition == (path, GitTextFileWrite.Version("base"u8.ToArray()))
                && _transport.PlainRequests == 0 && _transport.ConditionalRequests == 1,
                "Installed editor did not issue exactly one conditional save.");
            text.SetValue(model, "draft");
            _files[path] = "external"u8.ToArray();
            await SubmitAsync(model);
            Check(Equals(dirty.GetValue(model), true) && Equals(text.GetValue(model), "draft")
                && _files[path].AsSpan().SequenceEqual("external"u8) && _transport.PlainRequests == 0
                && _transport.LastCondition == (path, GitTextFileWrite.Version("first"u8.ToArray()))
                && _transport.ConditionalRequests == 2, "Installed editor replayed or lost a conflicting draft.");
        }

        public void Dispose() => _http.Dispose();
    }
}

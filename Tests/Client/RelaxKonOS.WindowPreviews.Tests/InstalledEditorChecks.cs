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
    internal sealed class InstalledEditorFixture : IDisposable
    {
        private readonly Dictionary<string, byte[]> _files = [];
        private readonly FileTransport _transport;
        private readonly HttpClient _http;

        public InstalledEditorFixture()
        {
            _transport = new FileTransport { CapacityFiles = _files };
            _http = new HttpClient(_transport);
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
                _files[path] = "base"u8.ToArray();
                Check(apps.OpenFile(id, path), "Installed application declined the fixture file.");
                for (var i = 0; i < 200 && windows.Windows.Count == 0; i++) await Task.Delay(20);
                var window = windows.Windows.Single();
                var model = ((Control)window.View.Content!).DataContext!;
                var type = model.GetType();
                Check(AssemblyLoadContext.GetLoadContext(type.Assembly) != AssemblyLoadContext.Default,
                    "The editor must run from the installed package, outside the test host assembly context.");
                var text = type.GetProperty("Text")!;
                var dirty = type.GetProperty("IsDirty")!;
                for (var i = 0; i < 200 && !Equals(text.GetValue(model), "base"); i++) await Task.Delay(20);
                Check(Equals(text.GetValue(model), "base") && Equals(type.GetProperty("CurrentPath")!.GetValue(model), path),
                    "Installed editor did not load the requested bytes.");
                var save = type.GetProperty("SaveCommand")!.GetValue(model)!;
                Task Submit() => (Task)save.GetType().GetMethod("ExecuteAsync", [typeof(object)])!.Invoke(save, [null])!;
                text.SetValue(model, "first");
                await Submit();
                Check(Equals(dirty.GetValue(model), false) && _files[path].AsSpan().SequenceEqual("first"u8)
                    && _transport.LastCondition == (path, GitTextFileWrite.Version("base"u8.ToArray()))
                    && _transport.PlainRequests == 0 && _transport.ConditionalRequests == 1,
                    "Installed editor did not issue exactly one conditional save.");
                text.SetValue(model, "draft");
                _files[path] = "external"u8.ToArray();
                await Submit();
                Check(Equals(dirty.GetValue(model), true) && Equals(text.GetValue(model), "draft")
                    && _files[path].AsSpan().SequenceEqual("external"u8) && _transport.PlainRequests == 0
                    && _transport.LastCondition == (path, GitTextFileWrite.Version("first"u8.ToArray()))
                    && _transport.ConditionalRequests == 2, "Installed editor replayed or lost a conflicting draft.");
                windows.ForceClose(window);
                Console.WriteLine($"PASS: {id.Value} installed package conditional save and external conflict.");
            }
            finally { (settings.NotepadDefaultEncoding, settings.CodeEditorDefaultEncoding) = original; }
        }

        public void Dispose() => _http.Dispose();
    }
}

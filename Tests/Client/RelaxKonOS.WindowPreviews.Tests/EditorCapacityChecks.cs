using RelaxKonOS.UI.TextEditing;
using Rect = RelaxKonOS.Core.Primitives.Rect;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.App.CodeEditor;
using System.Reflection;
using Avalonia.Controls;
using RelaxKonOS.App.Notepad;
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
using WindowManager = RelaxKonOS.WindowManager.WindowManager;

internal static partial class NotepadWorkspaceChecks
{
    // Exercise the actual package, grant checks, encoding and HTTP client. No host files are touched.
    public static void MeasureCapacity(ShellSettings settings, ISystemLanguage language)
    {
        var manager = new WindowManager();
        manager.Attach(new Canvas { Width = 1100, Height = 800 });
        manager.SetHostBounds(new Rect(0, 0, 1100, 800));
        var auth = DispatchProxy.Create<IAuthSession, NotepadAuthFixture>();
        var permission = new PermissionFixture { Write = AppPermissionStatus.Undecided };
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "capacity-memory.json"));
        var data = new Dictionary<string, byte[]>();
        var transport = new FileTransport { CapacityFiles = data };
        using var http = new HttpClient(transport);
        var files = new ExplorerClient(http, auth, memory);
        var preferences = new WorkspacePreferencesFixture();
        var encoding = new TextEditorEncodingSettings(settings, preferences, auth, new DefaultAppRegistry());
        var factory = new ExternalAppContextFactory(permission, permission, language, settings, preferences, auth, new DefaultAppRegistry(),
            manager, null!, files, new SshDesktopSession(null!, settings), null!, null!, null!, null!, null!, memory, encoding, null!, null!, null!);
        var previous = (settings.NotepadDefaultEncoding, settings.CodeEditorDefaultEncoding);
        var count = 0;
        try
        {
            Console.WriteLine("app,format,bytes,reads,plain,conditional,inputSha256,savedSha256");
            foreach (var code in new[] { false, true })
            foreach (var size in new[] { 0, 1, 262143, 262144, 262145, 524288, 1048576 })
            foreach (var format in size < 3 ? new[] { "ascii" } : new[] { "ascii", "chinese", "bom", "crlf" })
            {
                var charset = format == "bom" ? "UTF-8 BOM" : "UTF-8";
                settings.NotepadDefaultEncoding = settings.CodeEditorDefaultEncoding = charset;
                var original = Sample(size, format, false);
                var changed = Sample(size, format, true);
                var input = TextFileEncodings.Encode(original, charset);
                var output = TextFileEncodings.Encode(changed, charset);
                const string path = "/remote/sample.txt", copy = "/remote/copy.txt";
                data.Clear();
                data.Add(path, input);
                var reads = transport.Reads;
                var plain = transport.PlainRequests;
                var conditional = transport.ConditionalRequests;
                var name = code ? "A03" : "A02";
                void Require(bool ok, string step)
                {
                    if (!ok) throw new InvalidOperationException($"{name} {format} {size} failed at {step}");
                }
                Require(input.Length == size && output.Length == size, "fixture");
                Open(path, original, true);
                Require(data[path].AsSpan().SequenceEqual(output), "overwrite bytes");
                Require(data.TryGetValue(copy, out var bytes) && bytes.AsSpan().SequenceEqual(output), "save as bytes");
                Open(path, changed, false);
                Open(copy, changed, false);
                var writes = transport.PlainRequests - plain;
                var matched = transport.ConditionalRequests - conditional;
                Require(writes == 0 && matched == 2
                    && transport.Reads - reads == 3, "request counts");
                Console.WriteLine($"{name},{format},{size},{transport.Reads - reads},{writes},{matched},{GitTextFileWrite.Version(input)},{GitTextFileWrite.Version(data[path])}");
                count++;

                void Open(string target, string expected, bool edit)
                {
                    if (code)
                    {
                        var app = new CodeEditorPackageApp();
                        Wait(app.OpenFileAsync(factory.Create(app.Manifest), target));
                        var model = (CodeEditorViewModel)((CodeEditorView)manager.Windows.Single().View.Content!).DataContext!;
                        Require(model.CurrentPath == target && model.Text == expected && !model.IsDirty, "open");
                        if (edit)
                        {
                            model.Text = changed;
                            Wait(model.SaveCommand.ExecuteAsync(null));
                            Require(!model.IsDirty && data[path].AsSpan().SequenceEqual(output), "save");
                            model.RequestSavePathAsync = _ => Task.FromResult<string?>(copy);
                            Wait(model.SaveAsCommand.ExecuteAsync(null));
                            Require(model.CurrentPath == copy && !model.IsDirty, "save as");
                        }
                    }
                    else
                    {
                        var app = new NotepadApp();
                        Wait(app.OpenFileAsync(factory.Create(app.Manifest), target));
                        var model = (NotepadViewModel)((NotepadView)manager.Windows.Single().View.Content!).DataContext!;
                        Require(model.CurrentPath == target && model.Text == expected && !model.IsDirty, "open");
                        if (edit)
                        {
                            model.Text = changed;
                            Wait(model.SaveCommand.ExecuteAsync(null));
                            Require(!model.IsDirty && data[path].AsSpan().SequenceEqual(output), "save");
                            model.RequestSavePathAsync = _ => Task.FromResult<string?>(copy);
                            Wait(model.SaveAsCommand.ExecuteAsync(null));
                            Require(model.CurrentPath == copy && !model.IsDirty, "save as");
                        }
                    }
                    manager.Close(manager.Windows.Single());
                    Pump(() => manager.Windows.Count == 0);
                }
            }
            settings.NotepadDefaultEncoding = settings.CodeEditorDefaultEncoding = "UTF-8";
            foreach (var firstCode in new[] { false, true })
            foreach (var secondCode in new[] { false, true })
            {
                const string target = "/remote/concurrent.txt";
                data[target] = "base"u8.ToArray();
                (Action<string> Edit, Func<Task> Save, Func<bool> Dirty, Func<bool> Preserved, Func<Task> SaveAs) OpenWindow(bool code)
                {
                    var before = manager.Windows.ToArray();
                    if (code)
                    {
                        var app = new CodeEditorPackageApp();
                        Wait(app.OpenFileAsync(factory.Create(app.Manifest), target));
                        var model = (CodeEditorViewModel)((CodeEditorView)manager.Windows.Except(before).Single().View.Content!).DataContext!;
                        Check(model.Text == "base", "Both code editor windows read the initial bytes.");
                        model.RequestSavePathAsync = _ => Task.FromResult<string?>("/remote/existing.txt");
                        return (text => model.Text = text, () => model.SaveCommand.ExecuteAsync(null),
                            () => model.IsDirty, () => model.IsDirty && model.Text == "second" && model.CurrentPath == target,
                            () => model.SaveAsCommand.ExecuteAsync(null));
                    }
                    else
                    {
                        var app = new NotepadApp();
                        Wait(app.OpenFileAsync(factory.Create(app.Manifest), target));
                        var model = (NotepadViewModel)((NotepadView)manager.Windows.Except(before).Single().View.Content!).DataContext!;
                        Check(model.Text == "base", "Both notepad windows read the initial bytes.");
                        model.RequestSavePathAsync = _ => Task.FromResult<string?>("/remote/existing.txt");
                        return (text => model.Text = text, () => model.SaveCommand.ExecuteAsync(null),
                            () => model.IsDirty, () => model.IsDirty && model.Text == "second" && model.CurrentPath == target,
                            () => model.SaveAsCommand.ExecuteAsync(null));
                    }
                }
                var first = OpenWindow(firstCode);
                var second = OpenWindow(secondCode);
                first.Edit("first");
                second.Edit("second");
                Wait(first.Save());
                Check(!first.Dirty() && data[target].AsSpan().SequenceEqual("first"u8), "First writer committed.");
                var plain = transport.PlainRequests;
                var conditional = transport.ConditionalRequests;
                Wait(second.Save());
                var preserved = data[target].AsSpan().SequenceEqual("first"u8);
                Check(preserved && second.Preserved() && transport.ConditionalRequests == conditional + 1
                    && transport.PlainRequests == plain, "A stale save keeps both the first commit and the second draft.");
                data["/remote/existing.txt"] = "unrelated"u8.ToArray();
                Wait(second.SaveAs());
                Check(second.Preserved() && data["/remote/existing.txt"].AsSpan().SequenceEqual("unrelated"u8)
                    && transport.ConditionalRequests == conditional + 2 && transport.PlainRequests == plain,
                    "Save As cannot overwrite an existing destination or adopt its path.");
                Console.WriteLine($"CONCURRENCY {(firstCode ? "A03" : "A02")} -> {(secondCode ? "A03" : "A02")} conflict sha256={GitTextFileWrite.Version(data[target])}");
                foreach (var window in manager.Windows.ToArray()) manager.ForceClose(window);
            }
            Console.WriteLine($"Measured editor HTTP fixture: {count} cases");
        }
        finally
        {
            foreach (var window in manager.Windows.ToArray()) manager.ForceClose(window);
            (settings.NotepadDefaultEncoding, settings.CodeEditorDefaultEncoding) = previous;
        }
    }

    private static string Sample(int size, string format, bool changed)
    {
        if (size == 0) return "";
        var prefix = format == "chinese" ? (changed ? "新" : "旧") : changed ? "B" : "A";
        var remaining = size - (format == "bom" ? 3 : 0) - (format == "chinese" ? 3 : 1);
        var line = new string('x', 126) + (format == "crlf" ? "\r\n" : "\n");
        return prefix + string.Concat(Enumerable.Repeat(line, remaining / line.Length)) + new string('x', remaining % line.Length);
    }
}

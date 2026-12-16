using Avalonia.LogicalTree;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using RelaxKonOS.UI.TextEditing;
using Avalonia.VisualTree;
using Avalonia;
using Rect = RelaxKonOS.Core.Primitives.Rect;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.App.CodeEditor;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using RelaxKonOS.App.Notepad;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using RelaxKonOS.Client.Apps.Explorer.ViewModels;
using RelaxKonOS.Client.Apps.TextEditor;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Dialogs;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.WorkspaceSettings;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.Primitives;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.UI.TextEditing;
using RelaxKonOS.WindowManager;
using WindowManager = RelaxKonOS.WindowManager.WindowManager;

internal static partial class NotepadWorkspaceChecks
{
    public static void Run(ShellSettings settings, ISystemLanguage language, bool nativeFocusOnly = false)
    {
        if (!nativeFocusOnly)
        {
            CheckEncodingLayout(settings);
            CheckSettingsLayout(settings, language);
        }
        var savedEncoding = settings.NotepadDefaultEncoding;
        var savedLanguage = settings.Language;
        var manager = new WindowManager();
        var desktop = new Canvas { Width = 1100, Height = 800 };
        manager.Attach(desktop);
        manager.SetHostBounds(new Rect(0, 0, 1100, 800));
        var auth = DispatchProxy.Create<IAuthSession, NotepadAuthFixture>();
        var permission = new PermissionFixture();
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "notepad-memory.json"));
        var transport = new FileTransport();
        using var http = new HttpClient(transport);
        var files = new ExplorerClient(http, auth, memory);
        var preferences = new WorkspacePreferencesFixture();
        var encoding = new TextEditorEncodingSettings(settings, preferences, auth, new DefaultAppRegistry());
        var ssh = new SshDesktopSession(null!, settings);
        var factory = new ExternalAppContextFactory(permission, permission, language, settings, preferences, auth, new DefaultAppRegistry(),
            manager, null!, files, ssh, null!, null!, null!, null!, null!, memory, encoding, null!, null!, null!);
        var app = new NotepadApp();
        var context = factory.Create(app.Manifest);
        try
        {
            settings.Language = "en-US";
            settings.NotepadDefaultEncoding = "UTF-16 LE";
            var deniedListing = context.ServerFiles.ListDirectoryAsync("/remote");
            Wait(deniedListing);
            Check(deniedListing.Result is { Status: AppCapabilityResult.PermissionDenied, Directory: null }
                && transport.DirectoryRequests == 0, "An ungranted app cannot enumerate the server directory.");
            Wait(app.OpenFileAsync(context, "/remote/notes.txt"));
            var window = manager.Windows.Single();
            var view = (NotepadView)window.View.Content!;
            var model = (NotepadViewModel)view.DataContext!;
            CheckPreferenceFocus(desktop, manager, view, model);
            if (nativeFocusOnly) return;
            Check(model.Text == FileTransport.Original && model.EncodingName == "UTF-16 LE" && !model.IsDirty
                && permission.Requested.SequenceEqual([AppPermissions.ServerFilesRead]), "Open with uses the workspace encoding and requests the read grant.");
            var listing = context.ServerFiles.ListDirectoryAsync("/remote");
            Wait(listing);
            Check(listing.Result is { Status: AppCapabilityResult.Succeeded, Directory: { Path: "/remote", Name: "remote",
                Entries: [{ Path: "/remote/src", IsDirectory: true }, { Path: "/remote/notes.txt", IsDirectory: false }] } }
                && transport.DirectoryRequests == 1, "Directory enumeration returns the immediate files and directories through the authenticated file API.");
            Check(view.FindControl<Menu>("HeaderMenu")!.Items.OfType<MenuItem>().First().Header as string == "File", "Package menu uses its embedded English labels.");
            settings.Language = "ja-JP";
            Dispatcher.UIThread.RunJobs();
            Check(window.Title == "メモ帳" && view.FindControl<Menu>("HeaderMenu")!.Items.OfType<MenuItem>().First().Header as string == "ファイル",
                "The open package refreshes its title and menus when the workspace language changes.");

            model.Text = "draft";
            Wait(model.SaveCommand.ExecuteAsync(null));
            Check(transport.Writes.Count == 0 && model.IsDirty, "A denied app write grant preserves the draft and sends no request.");
            var deniedDelete = context.ServerFiles.DeleteAsync("/remote/src");
            Wait(deniedDelete);
            Check(deniedDelete.Result == AppCapabilityResult.PermissionDenied && transport.TreeRequests.Count == 0,
                "A denied app write grant prevents requests to mutate the directory tree.");
            Check(context.ServerFiles.GetEditorWriteCapabilities("/remote/new.cs") is
                { CanCreateExclusive: false, CanReplaceIfMatch: false, Status: AppCapabilityResult.PermissionDenied },
                "A denied app cannot acquire editor write capabilities.");
            var deniedConditional = context.ServerFiles.WriteConditionalAsync("/remote/new.cs", [], null);
            Wait(deniedConditional);
            Check(deniedConditional.Result.Status == AppCapabilityResult.PermissionDenied && transport.ConditionalRequests == 0,
                "Conditional saves require the app write grant.");
            permission.Write = AppPermissionStatus.Undecided;
            Wait(model.SaveCommand.ExecuteAsync(null));
            Check(transport.Writes.Single() == ("/remote/notes.txt", "draft", "UTF-16 LE") && !model.IsDirty
                && permission.Requested.Contains(AppPermissions.ServerFilesWrite), "Save uses the authenticated file API and preserves the selected encoding.");
            Check(context.ServerFiles.GetEditorWriteCapabilities("/remote/new.cs") is
                { CanCreateExclusive: true, CanReplaceIfMatch: true, MaximumWriteBytes: ConditionalFileWrite.MaximumBytes },
                "Server editor capabilities expose the conditional byte budget after permission.");
            var versionedRead = context.ServerFiles.ReadAsync("/remote/notes.txt");
            Wait(versionedRead);
            var original = versionedRead.Result;
            Check(original is { Status: AppCapabilityResult.Succeeded, Content: not null, Version: not null }
                && original.Version == GitTextFileWrite.Version(original.Content), "A read returns the version of the actual bytes.");
            var saveVersioned = context.ServerFiles.WriteConditionalAsync("/remote/notes.txt", "updated"u8.ToArray(), original.Version);
            Wait(saveVersioned);
            Check(saveVersioned.Result is { Status: AppCapabilityResult.Succeeded, Version: not null }
                && saveVersioned.Result.Version != original.Version, "A matching version updates the file and returns a new version.");
            var staleSave = context.ServerFiles.WriteConditionalAsync("/remote/notes.txt", [], original.Version);
            Wait(staleSave);
            var createFile = context.ServerFiles.WriteConditionalAsync("/remote/new.cs", [], null);
            Wait(createFile);
            var duplicateCreate = context.ServerFiles.WriteConditionalAsync("/remote/new.cs", [1], null);
            Wait(duplicateCreate);
            Check(staleSave.Result is { Status: AppCapabilityResult.Conflict, Version: null }
                && createFile.Result.Status == AppCapabilityResult.Succeeded
                && duplicateCreate.Result.Status == AppCapabilityResult.Conflict,
                "Conditional saves report stale versions and exclusive creation cannot overwrite.");
            transport.OnConditional = () => permission.Write = AppPermissionStatus.Denied;
            var revoked = context.ServerFiles.WriteConditionalAsync("/remote/revoked.cs", [1], null);
            Wait(revoked);
            Check(revoked.Result is { Status: AppCapabilityResult.PermissionDenied, Version: null },
                "Revocation before a successful response withholds the committed version.");
            permission.Write = AppPermissionStatus.Granted;
            using var fileLifetime = new CancellationTokenSource();
            var stale = factory.Create(app.Manifest, fileLifetime.Token);
            transport.OnConditional = fileLifetime.Cancel;
            var late = stale.ServerFiles.WriteConditionalAsync("/remote/new.cs", [2], null);
            Wait(late);
            transport.OnConditional = null;
            var count = transport.ConditionalRequests;
            var requestsBeforeRetry = transport.TotalRequests;
            var retry = stale.ServerFiles.WriteConditionalAsync("/remote/closed.cs", [3], null);
            Wait(retry);
            var closedRead = stale.ServerFiles.ReadAsync("/remote/notes.txt");
            var closedList = stale.ServerFiles.ListDirectoryAsync("/remote");
            Wait(closedRead);
            Wait(closedList);
            Check(transport.TotalRequests == requestsBeforeRetry && closedRead.Result.Status == AppCapabilityResult.Unavailable &&
                closedList.Result.Status == AppCapabilityResult.Unavailable &&
                stale.ServerFiles.GetEditorWriteCapabilities("/remote/notes.txt").Status == AppCapabilityResult.Unavailable,
                "Closed contexts report an unavailable source for reads, listings and write capabilities.");
            Check(late.Result is { Status: AppCapabilityResult.Unavailable, Version: null }
                && retry.Result.Status == AppCapabilityResult.Unavailable && transport.ConditionalRequests == count,
                "A closed context discards a late conflict and cannot submit another write.");
            using (var editor = new CodeEditorViewModel(LocalizedText.Get, new SdkEditorWorkspaceFiles(context.ServerFiles, LocalizedText.Get)))
            {
                Wait(editor.OpenPathAsync("/remote/notes.txt"));
                Check(editor.CurrentPath == "/remote/notes.txt" && editor.Text == FileTransport.Original,
                    "Code Editor loads remote documents through the SDK workspace adapter.");
            }
            var packageEditor = new CodeEditorPackageApp();
            Wait(packageEditor.OpenFileAsync(factory.Create(packageEditor.Manifest, openedFile: "/remote/sample.cs"), "/remote/sample.cs"));
            var packageWindow = manager.Windows.Single(item => item.Info.OwnerAppId == packageEditor.Manifest.Id);
            var packageModel = (CodeEditorViewModel)((CodeEditorView)packageWindow.View.Content!).DataContext!;
            Check(packageWindow.Title == "コード エディター" && packageModel.CurrentPath == "/remote/sample.cs"
                && packageModel.Text == FileTransport.Original, "The external Code Editor entry opens a localized SDK window and reads the selected file.");
            Check(packageModel.RequestEntryNameAsync is not null && packageModel.RequestEncodingAsync is not null
                && packageModel.RequestSavePathAsync is not null, "The external entry wires editor operations through the SDK.");
            var namingHost = new Window { Width = 1100, Height = 800, Content = desktop };
            namingHost.Show();
            try
            {
                var naming = packageModel.RequestEntryNameAsync!(EditorTreeAction.Rename,
                    new CodeEditorFolderNode("sample.cs", "/remote/sample.cs", false));
                Dispatcher.UIThread.RunJobs();
                var prompt = manager.Windows.Last().View;
                var name = prompt.GetVisualDescendants().OfType<TextBox>().Single();
                var renameButton = prompt.GetVisualDescendants().OfType<Button>().Single(button => button.IsDefault);
                Check(name.IsFocused && name.SelectedText == "sample" && !renameButton.IsEnabled,
                    "Rename selects the file stem and blocks submitting the unchanged name.");
                name.Text = "../outside";
                Dispatcher.UIThread.RunJobs();
                Check(!renameButton.IsEnabled && prompt.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                    label.IsEffectivelyVisible && label.Text?.Contains("..") == true), "Invalid names explain the restriction inline.");
                name.Text = "next.cs";
                Dispatcher.UIThread.RunJobs();
                namingHost.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs();
                Check(naming.IsCompletedSuccessfully && naming.Result == "next.cs", "Enter submits the corrected file name.");
            }
            finally { namingHost.Content = null; namingHost.Close(); }
            manager.ForceClose(packageWindow);
            var create = context.ServerFiles.CreateDirectoryAsync("/remote/draft");
            var invalidRename = context.ServerFiles.RenameAsync("/remote/draft", "../renamed");
            Wait(Task.WhenAll(create, invalidRename));
            Check(create.Result == AppCapabilityResult.Succeeded && invalidRename.Result.Status == AppCapabilityResult.InvalidArgument
                && transport.TreeRequests.SequenceEqual(["create:/remote/draft"]), "Directory creation uses the file API and invalid names never reach it.");
            var rename = context.ServerFiles.RenameAsync("/remote/draft", "renamed");
            Wait(rename);
            var delete = context.ServerFiles.DeleteAsync("/remote/renamed");
            Wait(delete);
            Check(rename.Result is { Status: AppCapabilityResult.Succeeded, Path: "/remote/renamed" }
                && delete.Result == AppCapabilityResult.Succeeded
                && transport.TreeRequests.SequenceEqual(["create:/remote/draft", "rename:/remote/draft:renamed", "delete:/remote/renamed"]),
                "Rename and delete reach the authenticated file API with the intended paths.");

            var saveAs = model.SaveAsCommand.ExecuteAsync(null);
            var picker = Dialog<ExplorerViewModel>();
            Check(picker.IsSaveFilePickerMode && picker.PickerEntryName == "notes.txt", "Save As opens the host Explorer picker with the current name.");
            Wait(picker.NavigateToAsync("/remote"));
            picker.PickerEntryName = "copy.txt";
            Wait(picker.ConfirmPickerCommand.ExecuteAsync(null));
            Wait(saveAs);
            Check(model.CurrentPath == "/remote/copy.txt" && transport.Writes.Last().Path == "/remote/copy.txt", "Save As adopts the confirmed path.");

            var open = model.OpenDocumentCommand.ExecuteAsync(null);
            picker = Dialog<ExplorerViewModel>();
            picker.PickerEntryName = "/remote/notes.txt";
            Wait(picker.ConfirmPickerCommand.ExecuteAsync(null));
            Wait(open);
            Check(model.CurrentPath == "/remote/notes.txt" && model.Text == FileTransport.Original, "Open via the Explorer picker reads the selected server file.");

            var pickerOwner = context.Windows.ShowWindow("Picker tests", new TextBlock());
            var selectFolder = context.ServerFiles.PickAsync(pickerOwner, new("Open folder", ServerFilePickerMode.SelectFolder));
            picker = Dialog<ExplorerViewModel>();
            Check(picker.IsFolderPickerMode && context.ServerFiles.IsPathCaseSensitive, "The SDK exposes folder selection and remote path comparison.");
            Wait(picker.NavigateToAsync("/remote"));
            Wait(picker.ConfirmPickerCommand.ExecuteAsync(null));
            Wait(selectFolder);
            Check(selectFolder.Result is { Status: AppCapabilityResult.Succeeded, Path: "/remote" },
                "The SDK returns the directory selected in the host picker.");
            var filtered = context.ServerFiles.PickAsync(pickerOwner, new("Open file", ServerFilePickerMode.OpenFile,
                [new("Source", ["*.cs"]), new("Text", ["*.txt"])]));
            picker = Dialog<ExplorerViewModel>();
            Check(picker.Filters.Select(filter => filter.Label).SequenceEqual(["Source", "Text"]),
                "The SDK preserves separate file picker filters and their order.");
            picker.CancelAction!();
            Wait(filtered);
            var editorFiles = new SdkEditorWorkspaceFiles(context.ServerFiles, LocalizedText.Get);
            using (var editor = new CodeEditorViewModel(LocalizedText.Get, editorFiles))
            {
                CodeEditorPackageApp.ConfigureEditorDialogs(context, pickerOwner, editor, editorFiles, LocalizedText.Get);
                var chooseSource = editor.RequestFileAsync!();
                picker = Dialog<ExplorerViewModel>();
                Check(picker.IsFilePickerMode && !picker.IsSaveFilePickerMode && picker.Filters.Count == 3
                    && picker.Filters[0].Patterns.Contains("*.cs")
                    && picker.Filters[1].Patterns.Contains("*.png"), "Code Editor uses the SDK source, image and all-file filters.");
                picker.CancelAction!();
                Wait(chooseSource);
                var chooseSavePath = editor.RequestSavePathAsync!("draft.cs");
                picker = Dialog<ExplorerViewModel>();
                Check(picker.IsSaveFilePickerMode && picker.PickerEntryName == "draft.cs", "Code Editor preserves its suggested save name.");
                picker.CancelAction!();
                Wait(chooseSavePath);
                var chooseFolder = editor.RequestFolderAsync!();
                picker = Dialog<ExplorerViewModel>();
                Check(picker.IsFolderPickerMode, "Code Editor requests the SDK folder picker.");
                picker.CancelAction!();
                Wait(chooseFolder);
                using var draft = new CodeEditorDocument(null, "draft", "UTF-8", "draft.cs");
                var discard = editor.RequestDiscardChangesAsync!(draft);
                var confirmation = Dialog<ConfirmDialogViewModel>();
                Check(manager.Windows.Single(item => item.IsModalDialog).Info.OwnerAppId == app.Manifest.Id,
                    "Code Editor's SDK confirmation belongs to the editor window's application.");
                confirmation.NoCommand.Execute(null);
                Wait(discard);
                Check(!discard.Result && manager.Windows.Contains(pickerOwner.Window),
                    "Cancelling the SDK confirmation keeps the editor window open.");

                var busy = true;
                var closed = pickerOwner.Closed;
                DraftWindowCloseGuard.Attach(pickerOwner, () => busy, () => true);
                var blocked = pickerOwner.Window.CanCloseAsync!();
                Wait(blocked);
                Check(!blocked.Result && !manager.Windows.Any(item => item.IsModalDialog),
                    "The SDK close guard blocks a busy editor before opening a dialog.");
                busy = false;
                manager.Close(pickerOwner.Window);
                Dialog<ConfirmDialogViewModel>().NoCommand.Execute(null);
                Pump(() => !manager.Windows.Any(item => item.IsModalDialog));
                Check(manager.Windows.Contains(pickerOwner.Window) && !closed.IsCancellationRequested,
                    "Cancelling the SDK close guard preserves the editor and its lifetime.");
                manager.Close(pickerOwner.Window);
                Dialog<ConfirmDialogViewModel>().YesCommand.Execute(null);
                Pump(() => !manager.Windows.Contains(pickerOwner.Window));
                Check(closed.IsCancellationRequested, "Confirming the SDK close guard ends the window lifetime.");
            }

            var settingsTask = model.OpenSettingsCommand.ExecuteAsync(null);
            Pump(() => manager.Windows.Any(item => item.View.Content is NotepadSettingsView));
            model.DefaultEncodingName = "UTF-8 BOM";
            model.CloseSettingsCommand.Execute(null);
            Wait(settingsTask);
            Check(preferences.LastSaved?.NotepadDefaultEncoding == "UTF-8 BOM", "Preferences save the default encoding to the existing workspace field.");

            var writeCount = transport.Writes.Count;
            var previousEncoding = model.EncodingName;
            model.Text = "中文 draft";
            var lossy = model.ChooseEncodingCommand.ExecuteAsync(null);
            var ascii = Dialog<EncodingDialogViewModel>();
            ascii.SelectedEncoding = "ASCII";
            ascii.SaveCommand.Execute(null);
            Wait(lossy);
            Check(transport.Writes.Count == writeCount && model.IsDirty && model.Text == "中文 draft"
                && model.EncodingName == previousEncoding && model.StatusText.Contains("UTF-8") && !model.IsSaving,
                "An incompatible encoding must keep the draft and send no write.");

            var changeEncoding = model.ChooseEncodingCommand.ExecuteAsync(null);
            var encodingPicker = Dialog<EncodingDialogViewModel>();
            encodingPicker.SelectedEncoding = "UTF-8 BOM";
            encodingPicker.SaveCommand.Execute(null);
            Wait(changeEncoding);
            Check(model.EncodingName == "UTF-8 BOM" && transport.Writes.Last().Encoding == "UTF-8 BOM", "Save with Encoding uses the shared encoding dialogs and writes the requested BOM.");

            var reopen = model.ChooseEncodingCommand.ExecuteAsync(null);
            encodingPicker = Dialog<EncodingDialogViewModel>();
            encodingPicker.SelectedEncoding = "UTF-16 LE";
            encodingPicker.ReopenCommand.Execute(null);
            Wait(reopen);
            Check(model.EncodingName == "UTF-16 LE" && model.Text == FileTransport.Original,
                "Reopen with Encoding decodes the server bytes using the selected encoding.");

            model.Text = "do not discard";
            var cancelEncoding = model.ChooseEncodingCommand.ExecuteAsync(null);
            encodingPicker = Dialog<EncodingDialogViewModel>();
            Check(encodingPicker.CurrentEncoding == "UTF-16 LE" && encodingPicker.SelectedEncoding == "UTF-16 LE",
                "Current encoding is not preselected.");
            encodingPicker.SelectedEncoding = null;
            Check(!encodingPicker.ReopenCommand.CanExecute(null) && !encodingPicker.SaveCommand.CanExecute(null),
                "Missing encoding permitted a file operation.");
            encodingPicker.CancelCommand.Execute(null);
            Wait(cancelEncoding);
            var cancelReopen = model.ChooseEncodingCommand.ExecuteAsync(null);
            encodingPicker = Dialog<EncodingDialogViewModel>();
            encodingPicker.SelectedEncoding = "ASCII";
            encodingPicker.ReopenCommand.Execute(null);
            ChooseDraft(model, "common.cancel");
            Wait(cancelReopen);
            Check(model.Text == "do not discard" && model.IsDirty && model.EncodingName == "UTF-16 LE",
                "Cancelled reopen changed the text or encoding.");
            manager.Close(window);
            ChooseDraft(model, "common.cancel");
            Pump(() => manager.Windows.Count == 1);
            Check(manager.Windows.Contains(window) && model.IsDirty && model.Text == "do not discard", "Cancelling close preserves the open draft.");
            var beforeSave = transport.Writes.Count;
            var saveBeforeNew = model.NewDocumentCommand.ExecuteAsync(null);
            ChooseDraft(model, "common.save");
            Wait(saveBeforeNew);
            Check(transport.Writes.Count == beforeSave + 1 && !model.IsDirty && model.CurrentPath is null,
                "Save before New writes the current file exactly once.");
            model.Text = "untitled draft";
            var cancelledSave = model.NewDocumentCommand.ExecuteAsync(null);
            ChooseDraft(model, "common.save");
            Dialog<ExplorerViewModel>().CancelAction!();
            Wait(cancelledSave);
            Check(model.IsDirty && model.Text == "untitled draft" && transport.Writes.Count == beforeSave + 1,
                "Cancelling the save picker must keep the untitled draft.");
            var replacement = model.NewDocumentCommand.ExecuteAsync(null);
            ChooseDraft(model, "common.discard");
            Wait(replacement);
            Check(!model.IsDirty && model.Text.Length == 0, "New replaces a dirty draft only after the discard confirmation.");
            manager.Close(window);
            Pump(() => manager.Windows.Count == 0);

            transport.OnConditional = () =>
            {
                typeof(SshDesktopSession).GetProperty(nameof(SshDesktopSession.Endpoint))!
                    .SetValue(ssh, new ServerCenterSshEndpoint("fixture.invalid", 22, "fixture"));
                ssh.Disconnect();
            };
            var switched = context.ServerFiles.WriteConditionalAsync("/remote/switched.cs", [7], null);
            Wait(switched);
            transport.OnConditional = null;
            var staleRead = context.ServerFiles.ReadAsync("/remote/notes.txt");
            Wait(staleRead);
            var freshRead = factory.Create(app.Manifest).ServerFiles.ReadAsync("/remote/notes.txt");
            Wait(freshRead);
            Check(switched.Result is { Status: AppCapabilityResult.Unavailable, Version: null }
                && staleRead.Result.Status == AppCapabilityResult.Unavailable
                && freshRead.Result.Status == AppCapabilityResult.Succeeded,
                "A server context cannot resume after SSH disconnect even when the endpoint is null again.");
        }
        finally
        {
            foreach (var window in manager.Windows.ToArray()) manager.ForceClose(window);
            settings.Language = savedLanguage;
            settings.NotepadDefaultEncoding = savedEncoding;
        }
        Console.WriteLine("Notepad package workspace, Explorer pickers, authenticated file requests, encoding settings and unsaved protection passed.");

        void ChooseDraft(NotepadViewModel editor, string key)
        {
            DocumentClosePrompt? prompt = null;
            Pump(() => (prompt = manager.Windows.Where(w => w.IsModalDialog)
                .Select(w => w.View.Content).OfType<DocumentClosePrompt>().FirstOrDefault()) is not null);
            var button = prompt!.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, editor.Labels[key]));
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }

        T Dialog<T>() where T : class
        {
            T? result = null;
            Pump(() => (result = manager.Windows.Where(window => window.IsModalDialog).Select(window =>
                (window.View.Content as Control)?.DataContext).OfType<T>().FirstOrDefault()) is not null);
            return result!;
        }
    }

    private static void CheckPreferenceFocus(Canvas desktop, WindowManager manager, NotepadView view, NotepadViewModel model)
    {
        var host = new Window { Width = 1100, Height = 800, Content = desktop, Title = "Notepad focus review" };
        host.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            foreach (var name in new[] { "Document", "Query", "Replacement" })
            {
                var field = view.FindControl<TextBox>(name)!;
                if (name != "Document")
                {
                    view.FindControl<StackPanel>("FindBar")!.IsVisible = true;
                    view.FindControl<Grid>("ReplaceRow")!.IsVisible = true;
                    field.Text = "focus check";
                }
                host.UpdateLayout();
                Check(field.Focus(), "Cannot focus " + name);
                field.SelectionStart = 1;
                field.SelectionEnd = 3;
                var selected = field.SelectedText;
                var shortcut = new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent,
                    Key = Key.OemComma,
                    KeyModifiers = name == "Replacement" ? KeyModifiers.Meta : KeyModifiers.Control
                };
                field.RaiseEvent(shortcut);
                Check(shortcut.Handled, "The preference shortcut must work in " + name);
                var task = model.OpenSettingsCommand.ExecutionTask ?? throw new Exception("Settings did not open.");
                Pump(() => manager.Windows.Any(item => item.View.Content is NotepadSettingsView));
                host.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                var dialog = manager.Windows.Single(item => item.View.Content is NotepadSettingsView);
                Check(dialog.View.IsKeyboardFocusWithin, "Preferences must take keyboard focus.");
                var preferences = (NotepadSettingsView)dialog.View.Content!;
                if (name == "Query")
                    preferences.FindControl<Button>("DoneButton")!.Command!.Execute(null);
                else
                    preferences.FindControl<ComboBox>("FontSizePicker")!.RaiseEvent(
                        new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                Wait(task);
                Pump(() => !manager.Windows.Contains(dialog));
                Check(field.IsFocused, "Preferences lost keyboard focus in " + name);
                Check(field.SelectedText == selected, "Preferences lost selection in " + name);
                Console.WriteLine($"PASS: preferences return to {name} with selection.");
            }
            view.FindControl<StackPanel>("FindBar")!.IsVisible = false;
        }
        finally { host.Content = null; host.Close(); }
    }

    private static void CheckLineLayout(ISystemLanguage language, string culture,
        Avalonia.Styling.ThemeVariant theme, DirectoryInfo output)
    {
        using var model = new NotepadViewModel(new NotepadText(language), null, null);
        var view = new NotepadView { DataContext = model };
        var host = new Window { Width = 640, Height = 400, Content = view, RequestedThemeVariant = theme };
        host.Show();
        try
        {
            model.Text = string.Join("\n", Enumerable.Range(1, 120).Select(i => $"Line {i}"));
            Dispatcher.UIThread.RunJobs();
            var editor = view.FindControl<TextBox>("Document")!;
            var number = view.FindControl<TextBox>("LineNumber")!;
            var range = view.FindControl<TextBlock>("LineRange")!;
            var go = view.FindControl<Button>("GoLine")!;
            var cancel = view.FindControl<Button>("CancelLine")!;
            editor.Focus();
            host.KeyPress(Key.G, RawInputModifiers.Control, PhysicalKey.G, null);
            host.KeyRelease(Key.G, RawInputModifiers.Control, PhysicalKey.G, null);
            number.Text = "110";
            number.SelectAll();
            foreach (var (width, height, scale) in new[] { (640, 400, 1d), (340, 320, 1.5), (320, 240, 2d) })
            {
                host.Width = width;
                host.Height = height;
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                double Left(Control control) => control.TranslatePoint(default, view)!.Value.X;
                Check(number.IsFocused && range.Text == "1–120" && go.IsEnabled &&
                      Left(range) - Left(number) >= 60 && Left(range) + range.Bounds.Width <= Left(go) &&
                      Left(go) + go.Bounds.Width <= Left(cancel) && Left(cancel) + cancel.Bounds.Width <= width &&
                      editor.Bounds.Height > 48, $"Line controls clipped at {culture} {theme} {width}.");
                using var frame = new RenderTargetBitmap(new PixelSize((int)(width * scale), (int)(height * scale)),
                    new Vector(96 * scale, 96 * scale));
                frame.Render(view);
                frame.Save(Path.Combine(output.FullName, $"notepad-line-{culture}-{theme}-{width}.png"));
            }
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Check(editor.IsFocused && editor.CaretIndex == model.Text.IndexOf("Line 110", StringComparison.Ordinal),
                $"Line navigation after resizing failed in {culture} {theme}.");
        }
        finally { host.Content = null; host.Close(); }
    }

    private static void CheckSettingsLayout(ShellSettings settings, ISystemLanguage language)
    {
        var originalLanguage = settings.Language;
        var originalAppearance = settings.Appearance;
        var output = Directory.CreateDirectory(Path.Combine(System.AppContext.BaseDirectory, "preview-qa"));
        try
        {
            foreach (var culture in new[] { "zh-CN", "en-US", "ja-JP" })
            foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
            {
                settings.Language = culture;
                settings.Appearance = originalAppearance with
                {
                    Mode = theme == Avalonia.Styling.ThemeVariant.Dark
                        ? RelaxKonOS.Protocol.Desktop.ThemeKind.Dark : RelaxKonOS.Protocol.Desktop.ThemeKind.Light
                };
                using var model = new NotepadViewModel(new NotepadText(language), null, null);
                CheckLineLayout(language, culture, theme, output);
                var closed = 0;
                model.CloseSettingsAction = () => closed++;
                var view = new NotepadSettingsView { DataContext = model };
                var window = new Window { Width = 420, Height = 260, Content = view, RequestedThemeVariant = theme };
                window.Show();
                try
                {
                    void Pump() { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
                    Pump();
                    var size = view.FindControl<ComboBox>("FontSizePicker")!;
                    var encoding = view.FindControl<ComboBox>("DefaultEncodingPicker")!;
                    var done = view.FindControl<Button>("DoneButton")!;
                    Check(size.IsKeyboardFocusWithin, "Settings must focus the font size.");
                    size.SelectedItem = 20d;
                    encoding.SelectedItem = "UTF-8 BOM";
                    Pump();
                    Check(view.FindControl<TextBlock>("FontPreview")!.FontSize == 20 && model.DefaultEncodingName == "UTF-8 BOM"
                        && model.EncodingName == "UTF-8" && !model.IsDirty, "Preferences changed the open document.");
                    var scroll = view.FindControl<ScrollViewer>("SettingsScroll")!;
                    void SaveSettings(string suffix)
                    {
                        using var frame = window.CaptureRenderedFrame() ?? throw new Exception("Missing settings preview.");
                        frame.Save(Path.Combine(output.FullName, $"notepad-settings-{culture}-{theme}{suffix}.png"));
                    }
                    SaveSettings("-regular");
                    window.Width = 320;
                    window.Height = 212;
                    Pump();
                    foreach (var control in new Control[] { size, encoding, done })
                    {
                        Check(control.Focus(), "Settings action must take focus.");
                        Pump();
                        var point = control.TranslatePoint(default, window)!.Value;
                        Check(point.X >= 0 && point.X + control.Bounds.Width <= 320 && point.Y >= 0 &&
                            point.Y + control.Bounds.Height <= 212, $"Clipped {control.Name} in {culture}: {point} {control.Bounds}.");
                    }
                    Check(Avalonia.Automation.AutomationProperties.GetName(encoding) == model.Labels["notepad.settings.default_encoding"],
                        "The encoding picker needs a localized accessible name.");
                    Check(scroll.Extent.Height <= scroll.Viewport.Height + 0.5,
                        $"Settings need unnecessary scrolling in {culture}: {scroll.Extent} / {scroll.Viewport}.");
                    SaveSettings("");
                    window.Height = 176;
                    Pump();
                    Check(scroll.Extent.Height > scroll.Viewport.Height, "Short windows retain scroll access.");
                    foreach (var picker in new[] { encoding, size, encoding })
                    {
                        Check(picker.Focus(NavigationMethod.Tab), "Tab reaches the setting.");
                        Pump();
                        var group = view.FindControl<StackPanel>(picker == size ? "FontSetting" : "EncodingSetting")!;
                        var top = group.TranslatePoint(default, scroll)!.Value.Y;
                        Check(top >= -0.5 && top + group.Bounds.Height <= scroll.Viewport.Height + 0.5,
                            $"Focused {picker.Name} clipped in {culture}: {top} / {scroll.Viewport}.");
                    }
                    SaveSettings("-short");
                    encoding.Focus();
                    encoding.IsDropDownOpen = true;
                    Pump();
                    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    Pump();
                    Check(!encoding.IsDropDownOpen && closed == 0, "Escape in a picker must only close the list.");
                    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    Check(closed == 1, "Escape must finish settings exactly once.");
                }
                finally { window.Close(); }
            }
        }
        finally { settings.Language = originalLanguage; settings.Appearance = originalAppearance; }
    }

    private static void CheckEncodingLayout(ShellSettings settings)
    {
        var originalLanguage = settings.Language;
        try
        {
            foreach (var culture in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.Language = culture;
                var vm = new EncodingDialogViewModel("EUC-KR", _ => throw new Exception("Opening the dialog must not submit it."));
                var view = new EncodingDialogView { DataContext = vm };
                var window = new Window { Width = 320, Height = 260, Content = view };
                window.Show();
                try
                {
                    Dispatcher.UIThread.RunJobs();
                    var list = view.FindControl<ListBox>("Encodings")!;
                    Check(list.IsKeyboardFocusWithin && Equals(list.SelectedItem, "EUC-KR"),
                        $"Current encoding was not focused in {culture}.");
                    var buttons = view.GetVisualDescendants().OfType<Button>().Where(b => b.Command != null).ToArray();
                    Check(buttons.Length == 3 && buttons.All(button =>
                    {
                        var point = button.TranslatePoint(default, window)!.Value;
                        return point.X >= 0 && point.Y >= 0 && point.X + button.Bounds.Width <= 321
                            && point.Y + button.Bounds.Height <= 261;
                    }), $"Encoding actions clipped in {culture}.");
                }
                finally { window.Close(); }
            }
        }
        finally { settings.Language = originalLanguage; }
    }

    private static void Wait(Task task)
    {
        Pump(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    private static void Pump(Func<bool> condition)
    {
        if (!SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return condition(); }, TimeSpan.FromSeconds(4)))
            throw new InvalidOperationException("Notepad workspace did not reach the expected state.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class PermissionFixture : IAppPermissionManager, IAppPermissionRequestService
    {
        private AppPermissionStatus Read { get; set; }
        public AppPermissionStatus Write { get; set; } = AppPermissionStatus.Denied;
        public List<string> Requested { get; } = [];
        public long GetRevision(AppId id, string permission) => 0;
        public AppPermissionStatus GetUserDecision(AppId id, string permission) => AppPermissionStatus.Undecided;
        public AppPermissionStatus GetStatus(AppId id, string permission) =>
            permission == AppPermissions.ServerFilesRead ? Read : Write;
        public bool IsGranted(AppId id, string permission) => GetStatus(id, permission) == AppPermissionStatus.Granted;
        public void SetStatus(AppId id, string permission, AppPermissionStatus status)
        {
            if (permission == AppPermissions.ServerFilesRead) Read = status;
            else Write = status;
        }
        public void SetGranted(AppId id, string permission, bool granted) =>
            SetStatus(id, permission, granted ? AppPermissionStatus.Granted : AppPermissionStatus.Denied);
        public void Clear(AppId id) => Read = Write = AppPermissionStatus.Undecided;
        public Task<AppPermissionStatus> RequestAsync(AppId appId, string permissionId, CancellationToken cancellationToken)
        {
            Requested.Add(permissionId);
            SetGranted(appId, permissionId, true);
            return Task.FromResult(AppPermissionStatus.Granted);
        }
        public Task RequestUndecidedAsync(AppId appId, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task OpenSettingsAsync(AppId appId) => Task.CompletedTask;
    }

    private sealed class WorkspacePreferencesFixture : IWorkspaceSettingsService
    {
        public WorkspacePreferencesDto? LastSaved { get; private set; }
        public Task<WorkspacePreferencesDto> GetAsync(string url, string token, Guid id, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<WorkspacePreferencesDto> SaveAsync(string url, string token, Guid id, WorkspacePreferencesDto preferences, CancellationToken ct)
        {
            LastSaved = preferences;
            return Task.FromResult(preferences);
        }
    }

    private sealed class FileTransport : HttpMessageHandler
    {
        public const string Original = "remote notes";
        public List<(string Path, string Text, string Encoding)> Writes { get; } = [];
        public int TotalRequests { get; private set; }
        public int DirectoryRequests { get; private set; }
        public List<string> TreeRequests { get; } = [];
        public Action? OnConditional { get; set; }
        public int ConditionalRequests { get; private set; }
        public (string Path, string? Version) LastCondition { get; private set; }
        public Dictionary<string, byte[]>? CapacityFiles { get; init; }
        public int PlainRequests { get; private set; }
        public int Reads { get; private set; }
        private readonly Dictionary<string, string> _versions = new()
        {
            ["/remote/notes.txt"] = GitTextFileWrite.Version(TextFileEncodings.Encode(Original, "UTF-16 LE")),
        };
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            TotalRequests++;
            Check(request.Headers.Authorization?.Parameter == "fixture-token", "File API receives the current session identity.");
            var route = request.RequestUri!.AbsolutePath;
            var path = Uri.UnescapeDataString(request.RequestUri.Query.Replace("?path=", "", StringComparison.Ordinal));
            if (CapacityFiles is { } data && route == FileApiRoutes.Content)
            {
                if (request.Method == HttpMethod.Get)
                {
                    Reads++;
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(data[path]) };
                }
                if (request.Method != HttpMethod.Put) throw new InvalidOperationException("Unexpected content method.");
                PlainRequests++;
                data[path] = await request.Content!.ReadAsByteArrayAsync(ct);
                return Json(Entry(path) with { Size = data[path].Length });
            }
            if (route == FileApiRoutes.Content && request.Method == HttpMethod.Put)
            {
                var bytes = await request.Content!.ReadAsByteArrayAsync(ct);
                var encoding = bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe }) ? "UTF-16 LE" : "UTF-8 BOM";
                Check(encoding == "UTF-16 LE" || bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }), "The save uses a real encoding preamble.");
                Writes.Add((path, TextFileEncodings.Decode(bytes, encoding), encoding));
                return Json(Entry(path));
            }
            if (route == FileApiRoutes.Content)
            {
                // The scripted picker fixture reopens a fresh UTF-16 sample for every read.
                var sample = TextFileEncodings.Encode(Original, "UTF-16 LE");
                _versions[path] = GitTextFileWrite.Version(sample);
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(sample) };
            }
            if (route == FileApiRoutes.ConditionalContent && request.Method == HttpMethod.Put)
            {
                ConditionalRequests++;
                OnConditional?.Invoke();
                var write = (await request.Content!.ReadFromJsonAsync<ConditionalFileWriteRequest>(cancellationToken: ct))!;
                LastCondition = (write.Path, write.ExpectedVersion);
                var current = CapacityFiles is null ? _versions.GetValueOrDefault(write.Path)
                    : CapacityFiles.TryGetValue(write.Path, out var previous) ? GitTextFileWrite.Version(previous) : null;
                if (current != write.ExpectedVersion)
                    return new(HttpStatusCode.Conflict) { Content = JsonContent.Create(new ProblemDetails(
                        "https://relaxkonos.app/problems/text-file-changed", "text-file-changed", 409, null, null)) };
                var version = GitTextFileWrite.Version(write.Content);
                _versions[write.Path] = version;
                if (CapacityFiles is not null) CapacityFiles[write.Path] = write.Content;
                else if (write.Content.AsSpan().StartsWith(new byte[] { 0xff, 0xfe })
                    || write.Content.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }))
                {
                    var encoding = write.Content[0] == 0xff ? "UTF-16 LE" : "UTF-8 BOM";
                    Writes.Add((write.Path, TextFileEncodings.Decode(write.Content, encoding), encoding));
                }
                return Json(new ConditionalFileWriteResult(version));
            }
            if (route == FileApiRoutes.List)
            {
                DirectoryRequests++;
                return Json(new DirectoryDto(path, "remote", FileSystemEntryType.Directory,
                    [new("/remote/src", "src", null, FileSystemEntryType.Directory, null, null, null, false, false, null)],
                    [Entry("/remote/notes.txt")], null, null));
            }
            if (route == FileApiRoutes.Directory && request.Method == HttpMethod.Post)
            {
                TreeRequests.Add($"create:{path}");
                return Json(Folder(path));
            }
            if (route == FileApiRoutes.Rename && request.Method == HttpMethod.Post)
            {
                var rename = (await request.Content!.ReadFromJsonAsync<RenameRequest>(cancellationToken: ct))!;
                TreeRequests.Add($"rename:{rename.SourcePath}:{rename.NewName}");
                return Json(Folder("/remote/" + rename.NewName));
            }
            if (route == FileApiRoutes.Delete && request.Method == HttpMethod.Delete)
            {
                TreeRequests.Add($"delete:{path}");
                return new(HttpStatusCode.NoContent);
            }
            return route switch
            {
                FileApiRoutes.Drives => Json(new[] { new DriveDto("/", "/", null, null, true, true) }),
                FileApiRoutes.Special => Json(Array.Empty<SpecialLocationDto>()),
                FileApiRoutes.Info => Json(Entry(path)),
                _ => throw new InvalidOperationException("Unexpected fixture route " + route),
            };
        }

        private static FileEntryDto Entry(string path) => new(path, Path.GetFileName(path), ".txt", 64, null, null, null, false, false, "text/plain");
        private static FileSystemEntryDto Folder(string path) => new(path, Path.GetFileName(path), null,
            FileSystemEntryType.Directory, null, null, null, false, false, null);
        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }
}

public class NotepadAuthFixture : DispatchProxy
{
    private readonly WorkspaceDto _workspace = new(Guid.NewGuid(), Guid.NewGuid(), "Fixture", WorkspaceState.Running, DateTimeOffset.UtcNow, null);
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        "get_State" => AuthSessionState.Authenticated,
        "get_EffectiveBaseUrl" => "http://fixture.invalid",
        "get_Tokens" => new AuthTokens("fixture-token", "fixture-refresh", DateTimeOffset.MaxValue, DateTimeOffset.MaxValue),
        "get_CurrentWorkspace" => _workspace,
        "get_ServiceId" or "get_CurrentSession" or "get_CurrentUser" or "get_CurrentServer" or "get_CurrentDevice" or "get_ExecutionEligibility" => null,
        _ => throw new NotSupportedException(method?.Name),
    };
}

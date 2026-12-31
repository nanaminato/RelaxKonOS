using RelaxKonOS.UI.TextEditing;
using Avalonia;
using EncodingChoice = RelaxKonOS.AppSDK.EncodingChoice;
using EncodingDialogAction = RelaxKonOS.AppSDK.EncodingDialogAction;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.App.CodeEditor;
using RelaxKonOS.UI.Imaging;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.WindowPreviews.Tests;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.App.Notepad;
using RelaxKonOS.Client.Services;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Files;
using IOPath = System.IO.Path;

/// <summary>
/// Verifies the desktop UI review's P0-2 editor batch: the text and code editors report unsaved
/// state to the window close guard, freeze the editor while a write is in flight, keep their draft
/// when a read fails, and ignore a read that finishes after the document already changed.
/// </summary>
internal static class EditorDraftStateChecks
{
    public static void Run()
    {
        InvalidEditorBytes();
        NotepadEncodings();
        Notepad();
        NotepadSearch();
        CodeEditor();
        CodeEditorUndo();
        CodeEditorSelections();
        CodeEditorWindowClose();
        CodeEditorSavePicker();
        CodeEditorWriteReceipt();
        ConditionalReceipts();
        CodeEditorPreviews();
        Console.WriteLine("Editor draft state checks passed.");
    }

    private static void CodeEditorSavePicker()
    {
        var files = new RecordingExplorerClient { ReadResult = "original"u8.ToArray() };
        using var model = new CodeEditorViewModel(key => key, ExplorerEditorWorkspaceFiles.Wrap(files), pathCaseSensitive: false);
        model.OpenPathAsync("/remote/open.cs").GetAwaiter().GetResult();
        var other = model.ActiveDocument!;
        model.NewDocumentCommand.Execute(null);
        model.Text = "first";
        var draft = model.ActiveDocument!;
        var picker = new TaskCompletionSource<string?>();
        model.RequestSavePathAsync = _ => picker.Task;
        var saving = model.SaveCommand.ExecuteAsync(null);
        model.Text = "later";
        picker.SetResult("/remote/new.cs");
        Pump(() => saving.IsCompleted);
        Check(files.WriteCount == 0 && draft.IsDirty && draft.Path is null && model.StatusText.Contains("draft_changed"),
            "A late destination cannot submit a newer draft.");
        model.RequestSavePathAsync = _ => Task.FromResult<string?>("/remote/OPEN.cs");
        model.SaveAsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(files.WriteCount == 0 && model.StatusText.Contains("target_open") && other.Text == "original" && draft.IsDirty,
            "Save As protects another open tab using the workspace path comparison.");
        picker = new TaskCompletionSource<string?>();
        model.RequestSavePathAsync = _ => picker.Task;
        var closingSave = model.SaveDocumentAsync(draft);
        model.RequestDiscardChangesAsync = _ => Task.FromResult(true);
        model.CloseDocumentCommand.ExecuteAsync(draft).GetAwaiter().GetResult();
        picker.SetResult("/remote/closed.cs");
        Pump(() => closingSave.IsCompleted);
        Check(!closingSave.Result && files.WriteCount == 0 && !model.OpenDocuments.Contains(draft),
            "A closed draft cannot be written by a pending destination picker.");
        picker = new TaskCompletionSource<string?>();
        var copy = model.SaveAsCommand.ExecuteAsync(null);
        model.NewDocumentCommand.Execute(null);
        model.Text = "another tab";
        picker.SetResult("/remote/copy.cs");
        Pump(() => copy.IsCompleted);
        Check(files.WriteCount == 1 && other.Path == "/remote/copy.cs" && model.CurrentPath is null
            && model.Text == "another tab" && model.IsDirty,
            "Switching tabs keeps Save As on its original document and leaves the new draft active.");
    }

    private static void CodeEditorWriteReceipt()
    {
        var files = new RecordingExplorerClient { WriteFailure = new TimeoutException() };
        using var editor = new CodeEditorViewModel(key => key, ExplorerEditorWorkspaceFiles.Wrap(files))
        {
            RequestSavePathAsync = _ => Task.FromResult<string?>("/remote/draft.cs"),
        };
        editor.NewDocumentCommand.Execute(null);
        editor.Text = "original";
        var document = editor.ActiveDocument!;
        files.ReadResult = "different"u8.ToArray();
        Check(!editor.SaveDocumentAsync(document).GetAwaiter().GetResult() && document.IsDirty
            && document.Path is null && editor.StatusText.Contains("save_unconfirmed") && files.WriteCount == 1
            && files.LastReadPath == "/remote/draft.cs", "Different readback keeps the draft without retrying the write.");
        files.ReadFailure = new IOException("unreachable");
        Check(!editor.SaveDocumentAsync(document).GetAwaiter().GetResult() && document.IsDirty
            && editor.StatusText.Contains("save_unconfirmed") && files.WriteCount == 2,
            "An unavailable readback leaves the save explicitly unconfirmed.");
        files.ReadFailure = null;
        files.ReadResult = "original"u8.ToArray();
        Check(editor.SaveDocumentAsync(document).GetAwaiter().GetResult() && !document.IsDirty
            && document.Path == "/remote/draft.cs" && editor.StatusText.Contains("save_verified") && files.WriteCount == 3,
            "A matching readback confirms the saved bytes without a second write.");
        editor.Text = "pending";
        files.PendingRead = new TaskCompletionSource<byte[]?>();
        var saving = editor.SaveDocumentAsync(document);
        Check(editor.IsSaving && !saving.IsCompleted, "Verification keeps the save guard active.");
        document.Text = "newer";
        files.PendingRead.SetResult("pending"u8.ToArray());
        Pump(() => saving.IsCompleted);
        Check(!saving.Result && document.IsDirty && document.Text == "newer" && files.WriteCount == 4,
            "A late matching readback cannot mark a newer edit saved.");
        files.WriteFailure = new UnauthorizedAccessException("denied");
        var reads = files.ReadCount;
        Check(!editor.SaveDocumentAsync(document).GetAwaiter().GetResult() && files.ReadCount == reads
            && editor.StatusText.Contains("save_failed"), "Explicit rejection does not trigger verification.");

        var writer = new InterruptedWriter();
        files.PendingRead = null;
        using var project = new CodeEditorViewModel(key => key, ExplorerEditorWorkspaceFiles.Wrap(files), conditionalWriter: writer)
        {
            RequestSavePathAsync = _ => Task.FromResult<string?>("/project/code.cs"),
        };
        project.NewDocumentCommand.Execute(null);
        project.Text = "original";
        var source = project.ActiveDocument!;
        Check(project.SaveDocumentAsync(source).GetAwaiter().GetResult() && writer.ExpectedVersion is null,
            "An interrupted conditional creation can verify its exact contents.");
        reads = files.ReadCount;
        project.Text = "changed";
        Check(!project.SaveDocumentAsync(source).GetAwaiter().GetResult() && source.IsDirty && source.HasExternalChanges
            && writer.ExpectedVersion == RelaxKonOS.Protocol.Git.GitTextFileWrite.Version("original"u8)
            && files.ReadCount == reads, "The next save uses the verified version and preserves an explicit conflict.");
        var view = new CodeEditorView { DataContext = project };
        var host = new Window { Width = 340, Height = 400, Content = view };
        host.Show();
        try
        {
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var copy = view.FindControl<Button>("ConflictSaveAs")!;
            var reload = view.FindControl<Button>("ConflictReload")!;
            foreach (var action in new[] { copy, reload })
                Check(action.IsEffectivelyVisible && action.IsEffectivelyEnabled && action.Bounds.Width > 0 &&
                    action.TranslatePoint(default, host) is { } point && point.X >= 0 && point.Y >= 0 &&
                    point.X + action.Bounds.Width <= host.Bounds.Width && point.Y + action.Bounds.Height <= host.Bounds.Height,
                    $"Conflict action {action.Name} fits the narrow editor.");
            string? suggested = null;
            project.RequestSavePathAsync = name => { suggested = name; return Task.FromResult<string?>(null); };
            CodeEditorDocument? prompted = null;
            project.RequestDiscardChangesAsync = doc => { prompted = doc; return Task.FromResult(false); };
            foreach (var action in new[] { copy, reload })
            {
                var center = action.TranslatePoint(new Avalonia.Point(action.Bounds.Width / 2, action.Bounds.Height / 2), host)!.Value;
                host.MouseDown(center, MouseButton.Left);
                host.MouseUp(center, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }
            Check(suggested == "code.cs" && ReferenceEquals(prompted, source) && source.IsDirty &&
                source.HasExternalChanges && source.Text == "changed" && files.ReadCount == reads,
                "Cancelling Save As and Reload keeps the conflicting draft and avoids a read.");
        }
        finally { host.Close(); }
    }

    private static void ConditionalReceipts()
    {
        var files = new RecordingExplorerClient { ReadResult = "other"u8.ToArray() };
        var writer = new ReceiptWriter();
        using var model = new CodeEditorViewModel(key => key, ExplorerEditorWorkspaceFiles.Wrap(files), conditionalWriter: writer)
        {
            RequestSavePathAsync = _ => Task.FromResult<string?>("/project/test.cs")
        };
        model.NewDocumentCommand.Execute(null);
        model.Text = "draft";
        var doc = model.ActiveDocument!;
        var save = model.SaveDocumentAsync(doc);
        writer.Reply.SetResult(new string('0', 64));
        Pump(() => save.IsCompleted);
        Check(!save.Result && doc.IsDirty && doc.Path is null && doc.Version is null && files.ReadCount == 1
            && writer.Calls == 1 && files.WriteCount == 0, "A wrong digest must not become the baseline or trigger a retry.");

        writer.Reply = new();
        files.ReadResult = "draft"u8.ToArray();
        save = model.SaveDocumentAsync(doc);
        writer.Reply.SetResult("bad");
        Pump(() => save.IsCompleted);
        var digest = RelaxKonOS.Protocol.Git.GitTextFileWrite.Version("draft"u8);
        Check(save.Result && doc.Version == digest && files.ReadCount == 2 && writer.Calls == 2,
            "A mismatched receipt requires original bytes before advancing the baseline.");

        model.Text = "next";
        writer.Reply = new();
        save = model.SaveDocumentAsync(doc);
        doc.Version = digest;
        writer.Reply.SetException(new TimeoutException());
        Pump(() => save.IsCompleted);
        Check(!save.Result && doc.IsDirty && doc.Version == digest && files.ReadCount == 2 && writer.Calls == 3,
            "A new baseline with identical bytes invalidates the old request before readback.");
        files.PendingRead = new();
        var refresh = model.RefreshOpenDocumentsAsync();
        writer.Reply = new();
        save = model.SaveDocumentAsync(doc);
        var latest = RelaxKonOS.Protocol.Git.GitTextFileWrite.Version("next"u8);
        writer.Reply.SetResult(latest);
        Pump(() => save.IsCompleted);
        files.PendingRead.SetResult("draft"u8.ToArray());
        Pump(() => refresh.IsCompleted);
        Check(save.Result && refresh.IsCompletedSuccessfully && doc.Version == latest && doc.Text == "next"
            && !doc.IsDirty && !doc.HasExternalChanges, "A read begun before a successful save cannot restore the old baseline.");
        model.IsProjectWorkspace = true;
        model.Text = new string('界', RelaxKonOS.Protocol.Git.GitTextFileWrite.MaximumBytes / 3 + 1);
        Check(!model.SaveDocumentAsync(doc).GetAwaiter().GetResult() && writer.Calls == 4 && doc.IsDirty
            && model.StatusText.Contains("project_limit"), "Project saves enforce the byte limit after encoding.");
        model.Text = "new draft";
        doc.Version = null;
        Check(!model.SaveDocumentAsync(doc).GetAwaiter().GetResult() && writer.Calls == 4 && files.WriteCount == 0,
            "An existing document without a version cannot be submitted as a creation.");

        doc.Version = latest;
        model.RequestSavePathAsync = _ => Task.FromResult<string?>("/project/copy.cs");
        writer.Reply = new();
        var copy = model.SaveAsCommand.ExecuteAsync(null);
        doc.Text = "newer draft";
        writer.Reply.SetResult(RelaxKonOS.Protocol.Git.GitTextFileWrite.Version("new draft"u8));
        Pump(() => copy.IsCompleted);
        Check(copy.IsCompletedSuccessfully && writer.Calls == 5 && doc.Path == "/project/test.cs"
            && doc.Version == latest && doc.Text == "newer draft" && doc.IsDirty && doc.HasExternalChanges,
            "A completed copy cannot clear the original file conflict when the draft changed during Save As.");
    }

    private sealed class ReceiptWriter : RelaxKonOS.AppSDK.IEditorFileWriter
    {
        public TaskCompletionSource<string> Reply { get; set; } = new();
        public int Calls { get; private set; }
        public Task<string> WriteEditorFileAsync(string path, byte[] content, string? expectedVersion, CancellationToken ct)
        {
            Calls++;
            Array.Clear(content);
            return Reply.Task;
        }
    }

    private sealed class InterruptedWriter : RelaxKonOS.AppSDK.IEditorFileWriter
    {
        public string? ExpectedVersion { get; private set; }
        public Task<string> WriteEditorFileAsync(string path, byte[] content, string? expectedVersion, CancellationToken ct)
        {
            ExpectedVersion = expectedVersion;
            if (expectedVersion is null) throw new IOException("reply lost");
            throw new RelaxKonOS.AppSDK.EditorWriteConflictException("modified elsewhere");
        }
    }

    private static void CodeEditorWindowClose()
    {
        var files = new RecordingExplorerClient();
        using var editor = new CodeEditorViewModel(EditorTestLabels.Editor, ExplorerEditorWorkspaceFiles.Wrap(files), true, "UTF-8");
        CodeEditorDocument Draft(string text)
        {
            editor.NewDocumentCommand.Execute(null);
            editor.Text = text;
            return editor.ActiveDocument!;
        }
        var first = Draft("first");
        var second = Draft("second");
        var visits = new List<CodeEditorDocument>();
        editor.RequestCloseDocumentAsync = document =>
        {
            visits.Add(document);
            return Task.FromResult(document == first);
        };
        Check(!editor.CanCloseWindowAsync().GetAwaiter().GetResult() && visits.SequenceEqual(new[] { first, second })
            && first.IsDirty && first.Text == "first" && second.IsDirty && editor.ActiveDocument == second,
            "Cancelling the second close prompt keeps both drafts, including an earlier discard.");
        editor.RequestCloseDocumentAsync = document =>
        {
            if (document == second) first.Text = "later revision";
            return Task.FromResult(true);
        };
        Check(!editor.CanCloseWindowAsync().GetAwaiter().GetResult(), "A later edit invalidates an earlier discard decision.");
        editor.RequestSavePathAsync = _ => Task.FromResult<string?>("/remote/first.cs");
        editor.RequestCloseDocumentAsync = document => document == first ? editor.SaveDocumentAsync(document) : Task.FromResult(true);
        files.WriteFailure = new IOException("offline");
        Check(!editor.CanCloseWindowAsync().GetAwaiter().GetResult() && first.IsDirty && second.IsDirty,
            "A failed close-time save stops the sequence without losing either draft.");
        files.WriteFailure = null;
        Check(editor.CanCloseWindowAsync().GetAwaiter().GetResult() && !first.IsDirty && second.IsDirty
            && first.Path == "/remote/first.cs" && second.Path is null, "Save and discard apply to their own documents.");

        foreach (var locale in new[] { "en-US", "zh-CN", "ja-JP" })
        {
            var language = new PromptLanguage(locale);
            var choice = DocumentCloseChoice.Save;
            var prompt = new DocumentClosePrompt(new string('x', 500),
                CodeEditorLocalization.Resolve(language, "code_editor.context.save"),
                CodeEditorLocalization.Resolve(language, "code_editor.discard_changes"),
                CodeEditorLocalization.Resolve(language, "common.cancel"), value => choice = value);
            var host = new Window { Width = 320, Height = 180, Content = prompt };
            host.Show(); Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var buttons = prompt.GetVisualDescendants().OfType<Button>().Where(b => b.Content is string).ToArray();
            Check(buttons.Length == 3 && buttons[2].IsFocused, locale + " close prompt defaults to cancellation.");
            var expected = new[] { DocumentCloseChoice.Save, DocumentCloseChoice.Discard, DocumentCloseChoice.Cancel };
            for (var i = 0; i < buttons.Length; i++)
            {
                var button = buttons[i];
                var origin = button.TranslatePoint(default, host)!.Value;
                Check(origin.X >= 0 && origin.Y >= 0 && origin.X + button.Bounds.Width <= host.Bounds.Width + 1
                    && origin.Y + button.Bounds.Height <= host.Bounds.Height + 1 && button.Bounds.Height > 0,
                    locale + " close prompt fits " + expected[i]);
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Check(choice == expected[i], locale + " draft decision " + expected[i]);
            }
            host.Close();
        }
    }

    private sealed class PromptLanguage(string locale) : RelaxKonOS.AppSDK.ISystemLanguage
    {
        public string CurrentLanguage => locale;
        public event EventHandler<RelaxKonOS.AppSDK.SystemLanguageChangedEventArgs>? LanguageChanged { add { } remove { } }
    }

    private static void NotepadSearch()
    {
        using var model = new NotepadViewModel(new NotepadText(RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>()),
            (path, _) => Task.FromResult(Versioned(path == "/missing" ? null : "Sun moon SUN"u8.ToArray())), null)
        {
            RequestDocumentChoiceAsync = () => Task.FromResult(DocumentCloseChoice.Discard)
        };
        var view = new NotepadView { DataContext = model };
        var host = new Window { Width = 340, Height = 320, Content = view };
        host.Show();
        try
        {
            void Press(Key key, PhysicalKey code, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                host.KeyPress(key, modifiers, code, null);
                host.KeyRelease(key, modifiers, code, null);
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
            }
            _ = model.OpenPathAsync("/test.txt");
            Dispatcher.UIThread.RunJobs();
            var editor = view.FindControl<TextBox>("Document")!;
            var query = view.FindControl<TextBox>("Query")!;
            var replacement = view.FindControl<TextBox>("Replacement")!;
            editor.Focus();
            editor.SelectionStart = 0;
            editor.SelectionEnd = 3;
            Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            Check(query.IsFocused && query.SelectedText == "Sun", "Find uses the document selection.");
            Press(Key.Enter, PhysicalKey.Enter);
            Check(editor.SelectedText == "SUN" && query.IsFocused, "Enter finds the next match without moving input focus.");
            var position = view.FindControl<TextBlock>("MatchPosition")!;
            Check(position.IsEffectivelyVisible && position.Text == "2 / 2" && query.Bounds.Width >= 100,
                "A narrow search shows the current occurrence without crowding out the query.");
            Press(Key.F3, PhysicalKey.F3);
            Check(editor.SelectedText == "Sun" && position.Text == "1 / 2", "Find wraps at the end.");
            Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
            Check(editor.SelectedText == "SUN" && !model.IsDirty, "Reverse search wraps without changing the file.");
            Check(position.Text == "2 / 2", "Reverse search reports the last occurrence.");
            var matchCase = view.FindControl<Avalonia.Controls.Primitives.ToggleButton>("MatchCase")!;
            Check(matchCase.Bounds.Height >= 32 && !string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(matchCase)),
                "The case toggle has a full-height target and accessible label.");
            matchCase.Focus();
            Press(Key.Space, PhysicalKey.Space);
            Check(matchCase.IsChecked == true && !position.IsVisible, "Changing case mode invalidates the previous count.");
            Press(Key.F3, PhysicalKey.F3);
            Check(position.Text == "1 / 1" && editor.SelectedText == "Sun", "Case-sensitive search skips SUN.");
            Press(Key.H, PhysicalKey.H, RawInputModifiers.Control);
            query.Text = "SUN";
            replacement.Text = "star";
            replacement.Focus();
            Press(Key.Enter, PhysicalKey.Enter);
            Check(editor.SelectedText == "SUN" && !model.IsDirty, "Case-sensitive replacement protects a differently cased selection.");
            var output = Directory.CreateDirectory(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "notepad"));
            using (var frame = host.CaptureRenderedFrame())
                frame?.Save(Path.Combine(output.FullName, "match-case.png"));
            matchCase.IsChecked = false;
            query.Focus();
            query.Text = "invalid";
            Check(!position.IsVisible, "Editing the query removes the previous count.");
            Press(Key.Enter, PhysicalKey.Enter);
            var missing = view.FindControl<TextBlock>("NoMatches")!;
            var matchActions = new[] { "Previous", "NextMatch", "ReplaceOne" }
                .Select(name => view.FindControl<Button>(name)!).ToArray();
            Check(missing.IsEffectivelyVisible && query.IsFocused && query.SelectedText == "invalid" &&
                matchActions.All(button => !button.IsEnabled), "An unmatched query is ready to overwrite and disables futile actions.");
            matchCase.IsChecked = true;
            Check(!missing.IsVisible && matchActions.All(button => button.IsEnabled), "Changing case invalidates a negative result.");
            matchCase.IsChecked = false;
            Press(Key.Enter, PhysicalKey.Enter);
            var clear = view.FindControl<Button>("ClearQuery")!;
            Check(clear.IsEffectivelyVisible && clear.Bounds.Width > 0 && clear.Focus(), "Clear is keyboard accessible.");
            Press(Key.Space, PhysicalKey.Space);
            Check(query.IsFocused && query.Text == string.Empty && !clear.IsVisible && !missing.IsVisible &&
                  !view.FindControl<Button>("ReplaceOne")!.IsEnabled && !view.FindControl<Button>("NextMatch")!.IsEnabled &&
                  replacement.Text == "star" && editor.SelectedText == "SUN" && !model.IsDirty,
                "Clear resets search feedback and preserves the replacement, selection and document.");
            Press(Key.Escape, PhysicalKey.Escape);
            Check(editor.IsFocused && editor.SelectedText == "SUN", "Escape restores editing at the match.");
            Press(Key.H, PhysicalKey.H, RawInputModifiers.Control);
            query.Text = "moon";
            replacement.Text = "star";
            replacement.Focus();
            Press(Key.Enter, PhysicalKey.Enter);
            Check(editor.SelectedText == "moon" && !model.IsDirty, "Replace first finds the term when the selection differs.");
            Press(Key.Enter, PhysicalKey.Enter);
            Check(model.Text == "Sun star SUN" && model.IsDirty, "Replacement edits just the current match.");
            Check(replacement.IsFocused && matchActions.All(button => !button.IsEnabled) &&
                !position.IsVisible && view.FindControl<TextBlock>("NoMatches")!.IsEffectivelyVisible,
                "Replacing the last match removes the count and reports no results.");
            Press(Key.Escape, PhysicalKey.Escape);
            Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
            Check(matchActions.All(button => button.IsEnabled) && !missing.IsVisible,
                "Undo restores search actions when text changes.");
            Check(model.Text == "Sun moon SUN" && !model.IsDirty, "Undo restores the saved text without a discard prompt.");
            Press(Key.Y, PhysicalKey.Y, RawInputModifiers.Control);
            Check(model.Text == "Sun star SUN" && model.IsDirty, "Redo marks the replacement as unsaved.");
            model.Text = "first\n" + string.Concat(Enumerable.Repeat("line\n", 99)) + "target";
            editor.CaretIndex = 0;
            editor.SelectionStart = editor.SelectionEnd = 0;
            Press(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            query.Text = "target";
            var scroller = editor.GetVisualDescendants().OfType<ScrollViewer>().First();
            Press(Key.Enter, PhysicalKey.Enter);
            Dispatcher.UIThread.RunJobs();
            Check(editor.SelectedText == "target" && scroller.Offset.Y > 0 &&
                scroller.Offset.Y + scroller.Viewport.Height >= scroller.Extent.Height - 16,
                $"Find reveals the last line of a long file ({scroller.Offset.Y}, {scroller.Viewport.Height}, {scroller.Extent.Height}).");
            query.Text = "first";
            Press(Key.H, PhysicalKey.H, RawInputModifiers.Control);
            Check(query.Text == "first" && replacement.IsEffectivelyVisible, "Switching to Replace preserves the query.");
            Press(Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
            Dispatcher.UIThread.RunJobs();
            Check(editor.SelectedText == "first" && scroller.Offset.Y < 16, "Reverse search reveals the first line.");
            Press(Key.G, PhysicalKey.G, RawInputModifiers.Control);
            var number = view.FindControl<TextBox>("LineNumber")!;
            var go = view.FindControl<Button>("GoLine")!;
            Check(number.IsFocused && number.SelectedText == "1" && !query.IsEffectivelyVisible &&
                number.Bounds.Width >= 100, "Go to line replaces Find and selects the current logical line.");
            number.Text = "0";
            Press(Key.Enter, PhysicalKey.Enter);
            Check(!go.IsEnabled && number.IsFocused && editor.SelectedText == "first", "Reject invalid lines without moving the selection.");
            Press(Key.Escape, PhysicalKey.Escape);
            Check(editor.IsFocused && editor.SelectedText == "first", "Cancel keeps the selection.");
            Press(Key.G, PhysicalKey.G, RawInputModifiers.Control);
            number.Text = "101";
            Press(Key.Enter, PhysicalKey.Enter);
            Check(editor.IsFocused && editor.CaretIndex == model.Text.Length - "target".Length &&
                scroller.Offset.Y + scroller.Viewport.Height >= scroller.Extent.Height - 16,
                "Go to line reveals the destination in a long document.");
            model.Text = "a\r\nb\rc\n";
            Dispatcher.UIThread.RunJobs();
            Press(Key.G, PhysicalKey.G, RawInputModifiers.Control);
            Check(model.LineCountText == string.Format(model.Labels["common.line_count_format"], 4) &&
                view.FindControl<TextBlock>("LineRange")!.Text == "1–4", "Line count and navigation agree on mixed endings.");
            number.Text = "4";
            Press(Key.Enter, PhysicalKey.Enter);
            Check(editor.IsFocused && editor.CaretIndex == 7 && editor.SelectedText == "", "Mixed newlines include the final empty line.");
            Press(Key.H, PhysicalKey.H, RawInputModifiers.Control);
            model.Text = "aaaaa";
            Dispatcher.UIThread.RunJobs();
            Check(!position.IsVisible, "Editing the document invalidates the result index.");
            query.Text = "aa";
            editor.SelectionStart = editor.SelectionEnd = 0;
            Press(Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
            Check(position.Text == "2 / 2" && editor.SelectionStart == 2, "Reverse search uses the same non-overlapping pairs.");
            Press(Key.F3, PhysicalKey.F3);
            Check(position.Text == "1 / 2" && editor.SelectionStart == 0, "Forward navigation returns to the first pair.");
            editor.SelectionStart = editor.SelectionEnd = 1;
            Check(!position.IsVisible, "A manual selection cannot retain an unrelated result number.");
            query.Text = "";
            Check(!view.FindControl<Button>("ReplaceOne")!.IsEffectivelyEnabled &&
                !view.FindControl<Button>("NextMatch")!.IsEffectivelyEnabled, "Empty search disables navigation and replacement.");
            query.Text = "first";
            replacement.Text = "old draft";
            host.Width = 320;
            _ = model.OpenPathAsync("/missing");
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            var message = view.FindControl<TextBlock>("StatusMessage")!;
            var metrics = view.FindControl<WrapPanel>("TextMetrics")!;
            Check(message.IsEffectivelyVisible && message.Bounds.Width >= 280 && metrics.Bounds.Y >= message.Bounds.Bottom &&
                message.TextLayout.TextLines.All(line => !line.HasCollapsed), "A missing file gets full-width feedback above the metrics.");
            Check(query.Text == "first" && replacement.Text == "old draft" && model.IsDirty,
                "A failed open keeps the current search and draft.");
            _ = model.OpenPathAsync("/other.txt");
            Dispatcher.UIThread.RunJobs();
            Check(!message.IsEffectivelyVisible && metrics.IsEffectivelyVisible && string.IsNullOrEmpty(model.StatusText),
                "Opening text clears stale errors without repeating the file name and encoding.");
            Check(editor.IsFocused && !query.IsEffectivelyVisible && string.IsNullOrEmpty(query.Text) &&
                string.IsNullOrEmpty(replacement.Text) && !query.CanUndo && !replacement.CanUndo && !editor.CanUndo &&
                !editor.CanRedo && editor.CaretIndex == 0, "Opening another file resets selection, search and edit history.");
            Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
            Check(model.Text == "Sun moon SUN" && !model.IsDirty, "Undo never imports another file's edits.");
            Press(Key.H, PhysicalKey.H, RawInputModifiers.Control);
            query.Text = "Sun";
            model.NewDocumentCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Check(!query.IsEffectivelyVisible && !editor.CanUndo && editor.Text == "" && !model.IsDirty,
                "New document starts with fresh search and undo state.");
        }
        finally { host.Close(); }
    }

    private static void InvalidEditorBytes()
    {
        const string path = "/remote/encoding.txt";
        var files = new RecordingExplorerClient { ReadResult = "original"u8.ToArray() };
        using var note = new NotepadViewModel(new NotepadText(RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>()),
            async (target, ct) => Versioned(await files.ReadFileAsync(target, ct)), new DraftWriter(files))
        {
            RequestDocumentChoiceAsync = () => Task.FromResult(DocumentCloseChoice.Discard),
        };
        using var code = new CodeEditorViewModel(key => key, ExplorerEditorWorkspaceFiles.Wrap(files));
        note.OpenPathAsync(path).GetAwaiter().GetResult();
        note.Text = "draft";
        code.OpenPathAsync(path).GetAwaiter().GetResult();
        var tab = code.ActiveDocument!;
        var version = tab.Version;
        foreach (var invalid in new byte[][] { [0xe4, 0xb8], [0xff, 0xfe, 0x41], [0, 0, 0xfe, 0xff, 1] })
        {
            files.ReadResult = invalid;
            note.OpenPathAsync("/remote/other.txt").GetAwaiter().GetResult();
            code.RefreshOpenDocumentsAsync().GetAwaiter().GetResult();
            code.OpenPathAsync(path, forceReload: true).GetAwaiter().GetResult();
            Check(note.CurrentPath == path && note.Text == "draft" && note.IsDirty && files.WriteCount == 0,
                "A malformed file must not replace the Notepad draft.");
            Check(tab.HasExternalChanges && tab.Version == version && tab.Text == "original" && code.Text == tab.Text
                && code.EncodingName == "UTF-8" && code.StatusText.Contains("invalid_encoding"),
                "Malformed external bytes must not become an editable baseline.");
        }
        files.ReadResult = TextFileEncodings.Encode("更新\uFFFD", "UTF-16 BE");
        code.RefreshOpenDocumentsAsync().GetAwaiter().GetResult();
        Check(code.Text == "更新\uFFFD" && code.EncodingName == "UTF-16 BE" && !tab.HasExternalChanges
            && tab.Version == RelaxKonOS.Protocol.Git.GitTextFileWrite.Version(files.ReadResult),
            "A valid BOM change and a literal replacement character must reload normally.");
    }

    private static void NotepadEncodings()
    {
        const string path = "/remote/notes.txt";
        const string original = "中文\r\nabc\n行";
        var files = new RecordingExplorerClient();
        var writer = new DraftWriter(files);
        using var model = new NotepadViewModel(new NotepadText(RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>()),
            async (target, ct) => Versioned(await files.ReadFileAsync(target, ct)), writer);
        foreach (var encoding in new[] { "UTF-8 BOM", "UTF-16 LE", "UTF-16 BE", "UTF-32 LE", "UTF-32 BE", "UTF-8" })
        {
            files.ReadResult = TextFileEncodings.Encode(original, encoding);
            model.OpenPathAsync(path).GetAwaiter().GetResult();
            Check(model.EncodingName == encoding && model.DefaultEncodingName == "UTF-8" && model.Text == original,
                $"Notepad must detect {encoding} without changing the workspace preference.");
            model.Text += "!";
            model.SaveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(!model.IsDirty && writer.ExpectedVersion == RelaxKonOS.Protocol.Git.GitTextFileWrite.Version(files.ReadResult)
                && writer.Content.SequenceEqual(TextFileEncodings.Encode(original + "!", encoding)),
                $"Notepad lost the original baseline, BOM or mixed line endings for {encoding}.");
        }
        model.DefaultEncodingName = "GB18030";
        files.ReadResult = TextFileEncodings.Encode(original, "GB18030");
        model.OpenPathAsync(path).GetAwaiter().GetResult();
        Check(model.Text == original && model.EncodingName == "GB18030", "No BOM must respect the default.");
        files.ReadResult = TextFileEncodings.Encode(original, "UTF-8 BOM");
        model.OpenPathAsync(path, "UTF-8").GetAwaiter().GetResult();
        Check(model.Text == original && model.EncodingName == "UTF-8" && model.DefaultEncodingName == "GB18030",
            "Explicit reopen must take precedence over both BOM and default.");
    }

    private static void Notepad()
    {
        var files = new RecordingExplorerClient();
        using var notepad = new NotepadViewModel(new NotepadText(RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>()),
            async (path, ct) => Versioned(await files.ReadFileAsync(path, ct)), new DraftWriter(files))
        {
            RequestDocumentChoiceAsync = () => Task.FromResult(DocumentCloseChoice.Discard),
        };
        var view = new NotepadView { DataContext = notepad };
        var host = new Window { Width = 900, Height = 600, Content = view };
        host.Show();
        Dispatcher.UIThread.RunJobs();
        var editor = view.FindControl<TextBox>("Document")!;
        var menu = view.GetVisualDescendants().OfType<Menu>().Single();

        Check(!notepad.IsDirty && notepad.CanEditDocument, "A fresh Notepad document is clean and editable.");

        notepad.Text = "draft";
        Check(notepad.IsDirty, "Editing marks the document dirty so the close guard asks before discarding.");

        // A failed read must not clear what the user already has on screen.
        files.ReadFailure = new IOException("offline");
        _ = notepad.OpenPathAsync("/remote/notes.txt");
        Dispatcher.UIThread.RunJobs();
        Check(notepad.Text == "draft" && notepad.CurrentPath is null,
            "A failed read keeps the editor draft.");

        files.ReadFailure = null;
        files.ReadResult = "remote content"u8.ToArray();
        _ = notepad.OpenPathAsync("/remote/notes.txt");
        Dispatcher.UIThread.RunJobs();
        Check(notepad.Text == "remote content" && notepad.CurrentPath == "/remote/notes.txt" && !notepad.IsDirty,
            "A successful read adopts the file and clears the dirty flag.");

        // A write in flight freezes the editor and the command surface.
        var write = new TaskCompletionSource<bool>();
        files.PendingWrite = write;
        notepad.SaveCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Check(notepad.IsSaving && !notepad.CanEditDocument, "Starting a save locks the document.");
        Check(editor.IsReadOnly && !menu.IsEnabled,
            "The editor is read-only and the menu is disabled while saving.");
        notepad.SaveCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Check(files.WriteCount == 1, "A repeat save while writing does not send a second request.");

        write.SetResult(true);
        Pump(() => !notepad.IsSaving);
        Check(!notepad.IsDirty && notepad.CurrentPath == "/remote/notes.txt",
            "A completed save clears the lock and the dirty flag.");

        // An unconfirmed write leaves the document dirty so the user verifies before retrying.
        files.PendingWrite = null;
        files.WriteFailure = new IOException("rejected");
        notepad.Text = "changed again";
        notepad.SaveCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Check(notepad.IsDirty && !notepad.IsSaving,
            "An unconfirmed write leaves the document dirty.");

        var pendingDecision = new TaskCompletionSource<DocumentCloseChoice>();
        notepad.RequestDocumentChoiceAsync = () => pendingDecision.Task;
        var replacing = notepad.CanReplaceAsync();
        notepad.Text = "newer draft";
        var beforeDecision = files.WriteCount;
        pendingDecision.SetResult(DocumentCloseChoice.Save);
        Pump(() => replacing.IsCompleted);
        Check(!replacing.Result && files.WriteCount == beforeDecision && notepad.IsDirty,
            "A delayed Save decision cannot replace a newer Notepad draft.");
        notepad.RequestDocumentChoiceAsync = () => Task.FromResult(DocumentCloseChoice.Save);
        Check(!notepad.CanReplaceAsync().GetAwaiter().GetResult() && notepad.IsDirty && notepad.Text == "newer draft",
            "An unconfirmed save blocks Notepad replacement.");
        notepad.RequestDocumentChoiceAsync = () => Task.FromResult(DocumentCloseChoice.Discard);
        notepad.Text = "changed again";
        notepad.RequestSavePathAsync = _ => Task.FromResult<string?>("/remote/copy.txt");
        var reads = files.ReadCount;
        files.WriteFailure = new UnauthorizedAccessException();
        notepad.SaveAsCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Check(files.ReadCount == reads && notepad.CurrentPath == "/remote/notes.txt" && notepad.IsDirty,
            "Notepad does not read back an explicitly denied Save As.");
        files.WriteFailure = new TimeoutException();
        files.ReadFailure = new IOException("unreachable");
        notepad.SaveAsCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Check(files.LastReadPath == "/remote/copy.txt" && notepad.CurrentPath == "/remote/notes.txt"
            && notepad.IsDirty && notepad.StatusText.Contains("/remote/copy.txt"),
            "An unconfirmed Save As identifies the attempted target and keeps the previous path.");
        files.ReadFailure = null;
        files.PendingRead = new TaskCompletionSource<byte[]?>();
        var writes = files.WriteCount;
        notepad.SaveAsCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Check(notepad.IsSaving && !notepad.CanReplaceAsync().GetAwaiter().GetResult(),
            "Notepad protects the draft throughout verification.");
        files.PendingRead.SetResult("changed again"u8.ToArray());
        Pump(() => !notepad.IsSaving);
        Check(!notepad.IsDirty && notepad.CurrentPath == "/remote/copy.txt" && files.WriteCount == writes + 1,
            "Notepad adopts a verified Save As target without resending the write.");
        files.PendingRead = null;
        notepad.Text = "temporary";
        notepad.Text = "changed again";
        Check(!notepad.IsDirty, "Returning to the verified Save As text clears the close prompt.");
        notepad.Text = "possibly written";
        files.ReadFailure = new IOException("offline");
        notepad.SaveCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        notepad.Text = "changed again";
        Check(notepad.IsDirty, "Undo to an old baseline cannot dismiss an unconfirmed write to the same file.");
        files.ReadFailure = null;
        notepad.Text = "unsaved";

        // A read that finishes after the user started a new document must not replace it.
        files.WriteFailure = null;
        var read = new TaskCompletionSource<byte[]?>();
        files.PendingRead = read;
        _ = notepad.OpenPathAsync("/remote/slow.txt");
        notepad.NewDocumentCommand.Execute(null);
        read.SetResult("late content"u8.ToArray());
        Dispatcher.UIThread.RunJobs();
        Check(notepad.Text.Length == 0 && notepad.CurrentPath is null,
            "A late read does not replace the document the user started meanwhile.");

        host.Close();
    }

    private static void CodeEditorSelections()
    {
        var files = new RecordingExplorerClient { ReadResult = "alpha\nbeta\ngamma"u8.ToArray() };
        using var model = new CodeEditorViewModel(EditorTestLabels.Editor, ExplorerEditorWorkspaceFiles.Wrap(files));
        var view = new CodeEditorView { DataContext = model };
        var host = new Window { Width = 900, Height = 600, Content = view };
        host.Show();
        try
        {
            model.OpenPathAsync("/remote/one.cs").GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            var editor = view.FindControl<AvaloniaEdit.TextEditor>("Editor")!;

            editor.TextArea.Focus();
            editor.Select(6, 4);
            view.FocusFind();
            Dispatcher.UIThread.RunJobs();
            var search = view.GetVisualDescendants().OfType<AvaloniaEdit.Search.SearchPanel>().Single();
            Check(search.SearchPattern == "beta", "Find starts with the selected identifier.");
            search.SearchPattern = "gamma";
            view.FocusFind();
            Dispatcher.UIThread.RunJobs();
            Check(search.SearchPattern == "gamma", "Refocusing find preserves the current query.");
            var beforeReplace = editor.Text;
            host.KeyPress(Key.H, RawInputModifiers.Control, PhysicalKey.H, null);
            host.KeyRelease(Key.H, RawInputModifiers.Control, PhysicalKey.H, null);
            Dispatcher.UIThread.RunJobs();
            Check(search.IsReplaceMode && search.SearchPattern == "gamma" && editor.Text == beforeReplace &&
                search.GetVisualDescendants().OfType<TextBox>().Count(box => box.IsEffectivelyVisible) >= 2,
                "Switching to Replace retains the query and exposes both fields without changing the draft.");
            search.ReplacePattern = "delta";
            host.Width = 340;
            host.Height = 320;
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            var status = view.FindControl<TextBlock>("StatusMessage")!;
            var metrics = view.FindControl<WrapPanel>("TextMetrics")!;
            Check(!status.IsEffectivelyVisible && metrics.IsEffectivelyVisible && model.EncodingName == "UTF-8",
                "Opening text leaves only the editor metrics, including encoding.");
            var output = Directory.CreateDirectory(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "code-editor"));
            using (var frame = host.CaptureRenderedFrame())
                frame?.Save(Path.Combine(output.FullName, "replace-compact.png"));
            foreach (var action in search.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.FindAncestorOfType<Avalonia.Controls.Primitives.ScrollBar>() is null))
            {
                var point = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), host)!.Value;
                var hit = host.GetVisualAt(point);
                Check(hit == action || hit?.GetVisualAncestors().Contains(action) == true,
                    $"Compact search action is reachable at {point}.");
            }
            host.Width = 320;
            host.Height = 240;
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            var replaceInput = search.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PART_replaceTextBox");
            replaceInput.Focus(NavigationMethod.Tab);
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            using (var frame = host.CaptureRenderedFrame())
                frame?.Save(Path.Combine(output.FullName, "replace-small.png"));
            var smallViewport = replaceInput.FindAncestorOfType<ScrollViewer>()!;
            Check(replaceInput.TranslatePoint(default, smallViewport) is { } left && left.X >= 0 &&
                left.X + replaceInput.Bounds.Width <= smallViewport.Viewport.Width + 1,
                "Short search keeps the entire input clear of the scrollbar.");
            Check(replaceInput.TranslatePoint(default, smallViewport) is { } inputPoint && inputPoint.Y >= -1 &&
                inputPoint.Y + replaceInput.Bounds.Height <= smallViewport.Viewport.Height + 1,
                "The replacement field scrolls into view in a short editor.");
            var freeHeight = editor.Bounds.Height;
            model.SetStatus("code_editor.status.open_failed", "offline");
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            Check(status.IsEffectivelyVisible && status.Bounds.Width >= 280 && metrics.Bounds.Y >= status.Bounds.Bottom &&
                editor.Bounds.Height < freeHeight, "Feedback gets its own row only when needed.");
            model.SetStatus(null);
            host.Width = 900;
            host.Height = 600;
            Dispatcher.UIThread.RunJobs();
            host.KeyPress(Key.H, RawInputModifiers.Control, PhysicalKey.H, null);
            host.KeyRelease(Key.H, RawInputModifiers.Control, PhysicalKey.H, null);
            Dispatcher.UIThread.RunJobs();
            Check(search.IsReplaceMode && search.SearchPattern == "gamma" && search.ReplacePattern == "delta",
                "Repeating Ctrl+H keeps the replacement draft and the active search.");
            view.FocusFind();
            Dispatcher.UIThread.RunJobs();
            Check(!search.IsReplaceMode && search.SearchPattern == "gamma" && search.ReplacePattern == "delta",
                "Returning to Find hides the replacement field without losing either input.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            Check(search.IsClosed && editor.TextArea.IsKeyboardFocusWithin, "Escape returns to editing.");
            editor.Select(6, 4);
            view.FocusReplace();
            Dispatcher.UIThread.RunJobs();
            Check(search.IsReplaceMode && search.SearchPattern == "beta" && editor.Text == beforeReplace,
                "Opening Replace directly uses the selected identifier without modifying the document.");
            search.SearchPattern = "gamma";
            search.Close();

            editor.Select(2, 7);
            view.FocusFind();
            Dispatcher.UIThread.RunJobs();
            Check(search.SearchPattern == "gamma", "Multiline selections leave the query intact.");
            search.Close();
            search.UseRegex = true;
            editor.Document.Insert(0, "a.b");
            editor.Select(0, 3);
            view.FocusFind();
            Dispatcher.UIThread.RunJobs();
            Check(search.SearchPattern == @"a\.b", "Regex mode treats selected source as literal text.");
            editor.TextArea.Focus();
            editor.Select(9, 4);
            view.FocusReplace();
            Dispatcher.UIThread.RunJobs();
            Check(search.IsReplaceMode && search.SearchPattern == "beta" && search.ReplacePattern == "delta",
                "Selecting a new identifier in the editor updates the open panel without discarding the replacement.");
            editor.TextArea.Focus();
            editor.Select(0, 3);
            view.FocusFind();
            Dispatcher.UIThread.RunJobs();
            Check(!search.IsReplaceMode && search.SearchPattern == @"a\.b" && search.ReplacePattern == "delta",
                "Reusing Find from source escapes the new selection and keeps the replacement draft.");
            search.Close();
            search.UseRegex = false;
            editor.Undo();

            editor.CaretOffset = 2;
            editor.TextArea.Selection = AvaloniaEdit.Editing.Selection.Create(editor.TextArea, 9, 2);
            model.NewDocumentCommand.Execute(null);

            Check(editor.SelectionLength == 0, "A new tab never inherits a selection.");
            editor.Document.Insert(0, "second");
            editor.Select(1, 3);
            editor.CaretOffset = 4;
            view.CycleDocument(-1);
            Dispatcher.UIThread.RunJobs();
            Check(editor.SelectedText == "pha\nbet" && editor.CaretOffset == 2 && !model.IsDirty,
                "A reverse multiline selection returns with the caret at its leading edge.");
            editor.TextArea.Focus();
            Dispatcher.UIThread.RunJobs();
            host.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
            host.KeyRelease(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
            Dispatcher.UIThread.RunJobs();
            Check(editor.SelectedText == "ha\nbet" && editor.CaretOffset == 3,
                "Shift+Right shrinks the restored reverse selection.");
            view.CycleDocument(1);
            Check(editor.SelectedText == "eco" && editor.CaretOffset == 4, "The other tab restores its forward selection.");
            view.CycleDocument(-1);
            editor.CaretOffset = 9;
            editor.TextArea.Selection = new AvaloniaEdit.Editing.RectangleSelection(editor.TextArea,
                new AvaloniaEdit.TextViewPosition(1, 2), new AvaloniaEdit.TextViewPosition(2, 4));
            view.CycleDocument(1);
            view.CycleDocument(-1);
            Check(editor.TextArea.Selection is AvaloniaEdit.Editing.RectangleSelection &&
                editor.TextArea.Selection.Segments.Select(segment => editor.Document.GetText(segment))
                    .SequenceEqual(new[] { "lp", "et" }) && editor.CaretOffset == 9,
                "Switching tabs preserves a two-line rectangular selection.");
            view.CycleDocument(1);
            files.ReadResult = "new contents of the file"u8.ToArray();
            model.RefreshOpenDocumentsAsync().GetAwaiter().GetResult();
            view.CycleDocument(-1);
            Dispatcher.UIThread.RunJobs();
            Check(editor.Text == "new contents of the file" && editor.SelectionLength == 0,
                "External refresh invalidates the previous selection.");
        }
        finally { host.Close(); }
    }

    private static void CodeEditorUndo()
    {
        var files = new RecordingExplorerClient { ReadResult = "original"u8.ToArray() };
        using var model = new CodeEditorViewModel(EditorTestLabels.Editor, ExplorerEditorWorkspaceFiles.Wrap(files));
        var view = new CodeEditorView { DataContext = model };
        var host = new Window { Width = 900, Height = 600, Content = view };
        host.Show();
        try
        {
            model.OpenPathAsync("/remote/first.cs").GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            var editor = view.FindControl<AvaloniaEdit.TextEditor>("Editor")!;
            var first = model.ActiveDocument!;
            editor.Document.Insert(0, "edit ");
            model.NewDocumentCommand.Execute(null);
            var second = model.ActiveDocument!;
            editor.Document.Insert(0, "second");
            model.ActiveDocument = first;
            editor.Undo();
            Check(model.Text == "original" && !first.IsDirty && !model.IsDirty && second.IsDirty && model.HasUnsavedDocuments,
                "Undo on a reopened tab clears only its own marker.");
            model.ActiveDocument = second;
            editor.Undo();
            Check(model.Text == "" && !model.HasUnsavedDocuments, "Undo to an empty new tab clears the last close prompt.");
            model.ActiveDocument = first;
            editor.Redo();
            Check(first.IsDirty && model.Text == "edit original", "Redo survives switching tabs.");
            model.SaveCommand.Execute(null);
            Pump(() => !model.IsSaving);
            editor.Undo();
            Check(first.IsDirty && model.Text == "original", "Undo past a save marks the tab dirty.");
            editor.Redo();
            Check(!model.HasUnsavedDocuments && model.Text == "edit original", "Redo to the saved text clears the close prompt.");
            files.WriteFailure = new TimeoutException();
            files.ReadFailure = new IOException("offline");
            editor.Document.Insert(0, "pending ");
            model.SaveCommand.Execute(null);
            Pump(() => !model.IsSaving);
            editor.Undo();
            Check(first.IsDirty && model.Text == "edit original", "Unknown writes invalidate only the affected file baseline.");
            model.OpenGeneratedTextDocument("generated", "draft");
            editor.Document.Insert(0, "updated ");
            editor.Undo();
            Check(model.Text == "draft" && model.IsDirty, "Generated text remains unsaved after undo.");
        }
        finally { host.Close(); }
    }

    private static void CodeEditor()
    {
        var files = new RecordingExplorerClient();
        var code = new CodeEditorViewModel(EditorTestLabels.Editor, ExplorerEditorWorkspaceFiles.Wrap(files), pathCaseSensitive: true, "UTF-8");

        code.NewDocumentCommand.Execute(null);
        Check(!code.HasUnsavedDocuments && code.CanEditDocument,
            "A new Code Editor tab starts clean and editable.");

        // A tab's mark is derived from the document's own name, so the same file carries the same
        // mark on the tab that has it open as in the file browser's list.
        Check(new CodeEditorDocument(null, string.Empty, "UTF-8", "Untitled 1").Kind == ExplorerFileIconKind.File,
            "An untitled editor tab is marked as a generic file.");
        Check(new CodeEditorDocument("/remote/app.cs", string.Empty, "UTF-8", "Untitled 1").Kind == ExplorerFileIconKind.Code,
            "A source file editor tab is marked as code.");
        var renamed = new CodeEditorDocument(null, string.Empty, "UTF-8", "Untitled 1");
        renamed.Path = "/remote/notes.md";
        Check(renamed.Kind == ExplorerFileIconKind.Document && renamed.DisplayName == "notes.md",
            "Saving a draft under a name re-marks its tab.");

        code.Text = "class C {}";
        Check(code.HasUnsavedDocuments,
            "Editing a tab is reported as unsaved state for the window close guard.");

        var dirty = code.OpenDocuments.Single(document => document.IsDirty);
        code.RequestDiscardChangesAsync = _ => Task.FromResult(false);
        code.CloseDocumentCommand.Execute(dirty);
        Dispatcher.UIThread.RunJobs();
        Check(code.OpenDocuments.Contains(dirty), "Declining to discard keeps the dirty tab open.");

        code.NewDocumentCommand.Execute(null);
        Check(code.OpenDocuments.Count == 2 && code.HasUnsavedDocuments,
            "A second dirty tab also counts as unsaved state.");

        // A write in flight locks the window and, once confirmed, clears only its own tab.
        var saver = new CodeEditorViewModel(EditorTestLabels.Editor, ExplorerEditorWorkspaceFiles.Wrap(files), pathCaseSensitive: true, "UTF-8")
        {
            RequestSavePathAsync = _ => Task.FromResult<string?>("/remote/app.cs"),
        };
        saver.NewDocumentCommand.Execute(null);
        saver.Text = "class C {}";
        var write = new TaskCompletionSource<bool>();
        files.PendingWrite = write;
        saver.SaveCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Check(saver.IsSaving && !saver.CanEditDocument, "A Code Editor write locks the window.");
        saver.SaveCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Check(files.WriteCount == 1, "A repeat Code Editor save while writing does not send a second request.");

        write.SetResult(true);
        Pump(() => !saver.IsSaving);
        Check(!saver.HasUnsavedDocuments && saver.CurrentPath == "/remote/app.cs",
            "A completed write clears the dirty tab and records the fixed target.");
        files.PendingWrite = null;
        files.WriteFailure = new IOException("offline");
        saver.Text = "preserve this";
        saver.RequestEncodingAsync = () => Task.FromResult<EncodingChoice?>(new(EncodingDialogAction.Save, "UTF-16 LE"));
        saver.ChooseEncodingCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(saver.EncodingName == "UTF-8" && saver.ActiveDocument!.EncodingName == "UTF-8" && saver.IsDirty,
            "Failed encoding writes preserve the active encoding.");
        files.ReadFailure = new IOException("offline");
        saver.RequestEncodingAsync = () => Task.FromResult<EncodingChoice?>(new(EncodingDialogAction.Reopen, "UTF-16 LE"));
        saver.RequestDiscardChangesAsync = _ => Task.FromResult(true);
        saver.ChooseEncodingCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(saver.EncodingName == "UTF-8" && saver.IsDirty && saver.Text == "preserve this",
            "A failed reopen preserves the draft and encoding.");
        files.WriteFailure = null;
        saver.RequestEncodingAsync = () => Task.FromResult<EncodingChoice?>(new(EncodingDialogAction.Save, "UTF-16 LE"));
        saver.ChooseEncodingCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(saver.EncodingName == "UTF-16 LE" && !saver.IsDirty, "Confirmed save updates the encoding.");
        saver.Text = "中文 draft";
        var beforeLossySave = files.WriteCount;
        saver.RequestEncodingAsync = () => Task.FromResult<EncodingChoice?>(new(EncodingDialogAction.Save, "ASCII"));
        saver.ChooseEncodingCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(saver.IsDirty && saver.EncodingName == "UTF-16 LE" && saver.Text == "中文 draft" &&
            saver.StatusText.Contains("UTF-8") && files.WriteCount == beforeLossySave,
            "Incompatible encoding preserves the draft and reports the alternative without a write.");
        var pendingChoice = new TaskCompletionSource<EncodingChoice?>();
        saver.RequestEncodingAsync = () => pendingChoice.Task;
        var choosing = saver.ChooseEncodingCommand.ExecuteAsync(null);
        var writes = files.WriteCount;
        saver.NewDocumentCommand.Execute(null);
        pendingChoice.SetResult(new(EncodingDialogAction.Save, "ASCII"));
        Pump(() => choosing.IsCompleted);
        Check(files.WriteCount == writes && saver.CurrentPath is null, "A late encoding selection cannot write to a different tab.");
    }

    private static void CodeEditorPreviews()
    {
        var files = new RecordingExplorerClient();
        using var code = new CodeEditorViewModel(EditorTestLabels.Editor, ExplorerEditorWorkspaceFiles.Wrap(files));
        var view = new CodeEditorView { DataContext = code };
        var host = new Window { Width = 960, Height = 640, Content = view };
        try
        {
            var root = new CodeEditorFolderNode("workspace", "/remote", true) { IsLoaded = true, IsExpanded = true };
            root.Children.Clear();
            foreach (var name in new[] { "app.cs", "photo.png", "logo.svg", "package.zip", "README.md" })
                root.Children.Add(new CodeEditorFolderNode(name, "/remote/" + name, false));
            code.WorkspaceRoots.Add(root);
            host.Show(); Dispatcher.UIThread.RunJobs();
            code.NewDocumentCommand.Execute(null);
            code.Text = "keep my draft";
            var draft = code.ActiveDocument!;
            using var bitmap = new Avalonia.Media.Imaging.WriteableBitmap(new Avalonia.PixelSize(64, 32),
                new Avalonia.Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
            using var stream = new MemoryStream();
            bitmap.Save(stream, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            files.ReadResult = stream.ToArray();
            code.OpenPathAsync("/remote/photo.png").GetAwaiter().GetResult(); Dispatcher.UIThread.RunJobs();
            Check(code.IsImageDocument && code.PreviewImage?.Size == new Avalonia.Size(64, 32)
                && code.Text == "" && !code.ActiveDocument!.IsDirty,
                "PNG opens as an image tab without decoding binary bytes into text.");
            Check(!code.SaveCommand.CanExecute(null) && !code.SaveAsCommand.CanExecute(null)
                && !code.ChooseEncodingCommand.CanExecute(null), "Image previews cannot be overwritten through text commands.");
            code.SaveCommand.Execute(null);
            Check(files.WriteCount == 0, "Executing Save on an image preview does not write empty text.");
            Check(!view.FindControl<AvaloniaEdit.TextEditor>("Editor")!.IsVisible,
                "Image tabs hide the text editing surface.");
            var imageDocument = code.ActiveDocument!;
            code.ActiveDocument = draft;
            Check(code.IsTextDocument && code.Text == "keep my draft" && draft.IsDirty,
                "Switching back from a preview preserves the dirty text draft.");
            code.ActiveDocument = imageDocument;
            Check(code.PreviewImage is not null && !code.IsDirty, "Switching tabs preserves the image preview.");

            files.ReadResult = System.Text.Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' width='120' height='80'><rect width='120' height='80' fill='#387dec'/></svg>");
            code.OpenPathAsync("/remote/logo.svg").GetAwaiter().GetResult(); Dispatcher.UIThread.RunJobs();
            Check(code.IsImageDocument && code.HasImageSourceText, "SVG opens with a preview and an editable source entry.");
            code.ToggleImageSourceCommand.Execute(null);
            code.Text = code.Text.Replace("#387dec", "#ef873e");
            Check(code.IsTextDocument && code.IsDirty && code.SaveCommand.CanExecute(null), "SVG source remains editable and tracks unsaved changes.");
            code.ToggleImageSourceCommand.Execute(null);
            Check(code.IsImageDocument && code.IsDirty, "Returning to SVG preview renders edits without discarding the dirty flag.");
            Capture("image");
            code.ToggleImageSourceCommand.Execute(null);
            code.Text = "not valid SVG";
            code.ToggleImageSourceCommand.Execute(null);
            Check(code.IsTextDocument && code.Text == "not valid SVG", "A failed SVG render preserves editable source.");
            var svgDocument = code.ActiveDocument!;
            code.ActiveDocument = draft;
            code.ActiveDocument = svgDocument;
            Check(code.IsTextDocument && code.Text == "not valid SVG" && code.IsDirty,
                "SVG source mode and unsaved edits survive switching away and back.");

            files.ReadResult = [0x50, 0x4b, 3, 4, 0, 0, 1, 2];
            code.OpenPathAsync("/remote/package.zip").GetAwaiter().GetResult(); Dispatcher.UIThread.RunJobs();
            Check(code.IsBinaryDocument && code.Text == "" && !code.SaveCommand.CanExecute(null),
                "Binary files show a read-only information card instead of garbage text.");
            Capture("binary");
            code.OpenPathAsync("/remote/unknown").GetAwaiter().GetResult();
            Check(code.IsBinaryDocument, "Extensionless binary data is also kept out of the text editor.");
            code.OpenPathAsync("/remote/broken.png").GetAwaiter().GetResult();
            Check(code.IsBinaryDocument && code.Text == "", "A damaged image shows an information card instead of binary text.");
            files.ReadResult = System.Text.Encoding.UTF8.GetBytes("<svg unfinished");
            code.OpenPathAsync("/remote/broken.svg").GetAwaiter().GetResult();
            Check(code.IsTextDocument && code.Text == "<svg unfinished", "A damaged SVG can still be repaired as source text.");
            files.ReadResult = [0xff, 0xfe, 0x41, 0, 0x42, 0];
            code.OpenPathAsync("/remote/unicode.txt").GetAwaiter().GetResult();
            Check(code.IsTextDocument && code.Text == "AB" && code.EncodingName == "UTF-16 LE",
                "UTF-16 BOM text is recognized before checking for binary control characters.");
            Check(new CodeEditorFolderNode("photo.png", "/photo.png", false).Kind == ExplorerFileIconKind.Image
                && new CodeEditorFolderNode("app.cs", "/app.cs", false).Kind == ExplorerFileIconKind.Code
                && new CodeEditorFolderNode("src", "/src", true).Kind == ExplorerFileIconKind.Folder,
                "Workspace files and folders use the same type icons as Explorer.");
            files.PendingRead = new TaskCompletionSource<byte[]?>();
            var pendingImage = code.OpenPathAsync("/remote/late.png");
            code.NewDocumentCommand.Execute(null);
            code.Text = "newer draft";
            var count = code.OpenDocuments.Count;
            files.PendingRead.SetResult(stream.ToArray());
            pendingImage.GetAwaiter().GetResult();
            Check(code.IsTextDocument && code.Text == "newer draft" && code.OpenDocuments.Count == count,
                "A late image read cannot replace a newer draft or leave a phantom preview tab.");
        }
        finally { host.Close(); }

        void Capture(string name)
        {
            var directory = IOPath.Combine(AppContext.BaseDirectory, "preview-qa", "code-editor");
            Directory.CreateDirectory(directory);
            foreach (var width in new[] { 960, 320 })
            {
                host.Width = width;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                using var rendered = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(width, 640));
                rendered.Render(host);
                rendered.Save(IOPath.Combine(directory, $"{name}-{width}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
            host.Width = 960; Dispatcher.UIThread.RunJobs();
        }
    }

    private static void Pump(Func<bool> condition)
    {
        if (!SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return condition(); }, 2000))
            throw new Exception("Editor state did not settle.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }

    /// <summary>Minimal file client: only reads and writes are exercised by these editors.</summary>
    private static RelaxKonOS.AppSDK.ServerFileContentResult Versioned(byte[]? content) =>
        new(RelaxKonOS.AppSDK.AppCapabilityResult.Succeeded, content,
            content == null ? null : RelaxKonOS.Protocol.Git.GitTextFileWrite.Version(content));

    private sealed class DraftWriter(RecordingExplorerClient files) : RelaxKonOS.AppSDK.IEditorFileWriter
    {
        public byte[] Content { get; private set; } = [];
        public string? ExpectedVersion { get; private set; }
        public async Task<string> WriteEditorFileAsync(string path, byte[] content, string? expectedVersion, CancellationToken ct)
        {
            ExpectedVersion = expectedVersion;
            Content = content.ToArray();
            await files.WriteFileAsync(path, content, ct);
            return RelaxKonOS.Protocol.Git.GitTextFileWrite.Version(content);
        }
    }

    private sealed class RecordingExplorerClient : IExplorerClient
    {
        public byte[]? ReadResult { get; set; }
        public Exception? ReadFailure { get; set; }
        public TaskCompletionSource<byte[]?>? PendingRead { get; set; }
        public TaskCompletionSource<bool>? PendingWrite { get; set; }
        public Exception? WriteFailure { get; set; }
        public int WriteCount { get; private set; }
        public int ReadCount { get; private set; }
        public string? LastReadPath { get; private set; }

        public Task<byte[]?> ReadFileAsync(string path, CancellationToken ct = default)
        {
            ReadCount++;
            LastReadPath = path;
            if (PendingRead is { } gate) return gate.Task;
            return ReadFailure is { } failure
                ? Task.FromException<byte[]?>(failure)
                : Task.FromResult(ReadResult);
        }

        public async Task<FileEntryDto> WriteFileAsync(string path, byte[] content, CancellationToken ct = default)
        {
            WriteCount++;
            if (PendingWrite is { } gate) await gate.Task;
            if (WriteFailure is { } failure) throw failure;
            return new FileEntryDto(path, IOPath.GetFileName(path), IOPath.GetExtension(path), content.Length,
                null, null, null, false, false, "text/plain");
        }

        public Task<FileOperationDto> StartOperationAsync(StartFileOperationRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<IReadOnlyList<FileOperationDto>> ListOperationsAsync(CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<FileOperationDto> GetOperationAsync(Guid id, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<FileOperationDto> CancelOperationAsync(Guid id, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<FileOperationDto> DecideOperationAsync(Guid id, FileOperationDecisionRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<IReadOnlyList<DriveDto>> GetDrivesAsync(CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<IReadOnlyList<SpecialLocationDto>> GetSpecialLocationsAsync(CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<DirectoryDto> GetDirectoryAsync(string? path, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<FileSystemEntryDto?> GetInfoAsync(string path, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<(Stream Stream, string FileName)?> DownloadAsync(string path, CancellationToken ct = default, Func<bool>? isCurrent = null)
            => throw new NotSupportedException();
        public Task<FileElevationResult> ElevateFileAccessAsync(string path, FileElevationCapability capability, string? password = null,
            string? administratorUsername = null, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<FileElevationResult> ElevateFileOperationAsync(IReadOnlyList<string> directoryPaths, FileElevationCapability capability,
            string? password = null, string? administratorUsername = null, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<FilePropertiesDto?> GetPropertiesAsync(string path, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<FilePropertiesDto> SetUnixOwnershipAsync(string path, string owner, string group, bool recursive, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<FilePropertiesDto> SetUnixPermissionsAsync(string path, int unixMode, bool recursive, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<FileSystemEntryDto> CreateDirectoryAsync(string path, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task DeleteAsync(string path, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<FileSystemEntryDto> RenameAsync(string sourcePath, string newName, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<FileSystemEntryDto> MoveAsync(string sourcePath, string destinationPath, bool overwrite = false, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<FileSystemEntryDto> CopyAsync(string sourcePath, string destinationPath, bool overwrite = false, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<FileEntryDto> UploadAsync(string targetDirectoryPath, string fileName, Stream content,
            IProgress<long>? progress = null, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
}

using RelaxKonOS.UI.TextEditing;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.Input;
using RelaxKonOS.UI.Imaging;
using RelaxKonOS.WindowManager;
using Rect = RelaxKonOS.Core.Primitives.Rect;
using Size = RelaxKonOS.Core.Primitives.Size;

namespace RelaxKonOS.App.CodeEditor;

public sealed class CodeEditorPackageApp : IExternalRemoteApplication, IExternalFileOpenApplication
{
    public ApplicationManifest Manifest { get; } = new(new AppId("relaxkonos.codeeditor"), "Code Editor",
        "1.0.8", "💻", "Syntax-highlighted editor for remote files",
        [AppPermissions.ServerFilesRead, AppPermissions.ServerFilesWrite],
        SupportedFileExtensions: CodeEditorFileTypes.SupportedExtensions,
        SupportedFileNames: CodeEditorFileTypes.SupportedFileNames, SupportsTextFiles: true);

    public Task ActivateAsync(IExternalAppContext context, CancellationToken cancellationToken = default) =>
        OpenAsync(context, null, cancellationToken);

    public Task OpenFileAsync(IExternalAppContext context, string path, CancellationToken cancellationToken = default) =>
        OpenAsync(context, path, cancellationToken);

    private async Task OpenAsync(IExternalAppContext context, string? path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var language = context.SystemLanguage;
        string Label(string key) => CodeEditorLocalization.Resolve(language, key);
        var files = new SdkEditorWorkspaceFiles(context.ServerFiles, Label, context.Permissions);
        var preferences = context.TextEditorPreferences;
        var model = new CodeEditorViewModel(Label, files, context.ServerFiles.IsPathCaseSensitive,
            preferences?.DefaultEncoding ?? "UTF-8",
            conditionalWriter: context.ServerFiles.IsSshSession ? null : files,
            createOnlyWriter: context.ServerFiles.IsSshSession ? files : null);
        if (preferences is not null) model.SaveDefaultEncodingAsync = preferences.SetDefaultEncodingAsync;
        IExternalAppWindowHandle owner;
        var view = new CodeEditorView { DataContext = model };
        try
        {
            owner = context.Windows.ShowWindow(Label("application.relaxkonos.codeeditor.display_name"), view,
                new Rect(140, 80, 920, 640), Manifest.IconGlyph);
        }
        catch
        {
            model.Dispose();
            throw;
        }

        view.AttachWindowHeader(owner.Window);
        var closed = owner.Closed;
        void RefreshLanguage(object? sender, SystemLanguageChangedEventArgs args)
        {
            void Apply()
            {
                if (closed.IsCancellationRequested) return;
                owner.Window.Title = Label("application.relaxkonos.codeeditor.display_name");
                model.RefreshLocalization();
            }

            if (Dispatcher.UIThread.CheckAccess()) Apply();
            else Dispatcher.UIThread.Post(Apply);
        }
        language.LanguageChanged += RefreshLanguage;
        closed.Register(() =>
        {
            language.LanguageChanged -= RefreshLanguage;
            model.Dispose();
        });

        owner.Window.CanCloseAsync = model.CanCloseWindowAsync;
        owner.Window.KeyDown += (_, e) =>
        {
            switch (e.Handled)
            {
                case false when !e.IsRepeat && e.Key == new RemoteKey("Tab")
                                            && (e.Modifiers == RemoteKeyModifiers.Control || e.Modifiers == (RemoteKeyModifiers.Control | RemoteKeyModifiers.Shift)):
                    view.CycleDocument(e.Modifiers.HasFlag(RemoteKeyModifiers.Shift) ? -1 : 1);
                    e.Handled = true;
                    return;
                case false when !e.IsRepeat && e.Key == RemoteKey.Letter('H') && e.Modifiers == RemoteKeyModifiers.Control
                                    && model.IsTextDocument && !model.IsReadOnly:
                    view.FocusReplace();
                    e.Handled = true;
                    return;
                case false when !e.IsRepeat && e.Key == RemoteKey.Letter('F') && e.Modifiers == RemoteKeyModifiers.Control:
                    view.FocusFind();
                    e.Handled = true;
                    return;
                default:
                    _ = WindowShortcut.TryExecute(e, RemoteKey.Letter('N'), RemoteKeyModifiers.Control, model.NewDocumentCommand)
                        || WindowShortcut.TryExecute(e, RemoteKey.Letter('O'), RemoteKeyModifiers.Control, model.OpenDocumentCommand)
                        || WindowShortcut.TryExecute(e, RemoteKey.Letter('S'), RemoteKeyModifiers.Control, model.SaveCommand)
                        || WindowShortcut.TryExecute(e, RemoteKey.Letter('S'), RemoteKeyModifiers.Control | RemoteKeyModifiers.Shift, model.SaveAsCommand)
                        || WindowShortcut.TryExecute(e, RemoteKey.Letter('W'), RemoteKeyModifiers.Control, model.CloseDocumentCommand);
                    break;
            }
        };

        ConfigureEditorDialogs(context, owner, model, files, Label);
        model.RequestCloseDocumentAsync = async document =>
        {
            if (model.IsTreeOperationPending)
                return await model.RequestDiscardChangesAsync!(document);
            var revision = document.Revision;
            var path = document.Path;
            var choice = await owner.ShowDialogAsync<DocumentCloseChoice>(Label("code_editor.save_before_close"), dialog =>
                new DocumentClosePrompt(path ?? document.DisplayName, Label("code_editor.context.save"),
                    Label("code_editor.discard_changes"), Label("common.cancel"), dialog.Close), new Size(460, 210));
            if (closed.IsCancellationRequested || document.Revision != revision || document.Path != path
                || !model.OpenDocuments.Contains(document)) return false;
            return choice == DocumentCloseChoice.Discard
                || choice == DocumentCloseChoice.Save && await model.SaveDocumentAsync(document);
        };
        if (string.IsNullOrWhiteSpace(path)) model.NewDocumentCommand.Execute(null);
        else await model.OpenPathAsync(path);
    }

    public static void ConfigureEditorDialogs(IExternalAppContext context, IExternalAppWindowHandle owner,
        CodeEditorViewModel model, SdkEditorWorkspaceFiles files, Func<string, string> label)
    {
        var closed = owner.Closed;
        var preferences = context.TextEditorPreferences;
        string Label(string key) => label(key);
        string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, Label(key), args);

        ServerFilePickerFilter SourceFilter() => new(Label("code_editor.source_file_filter"),
            CodeEditorFileTypes.SupportedExtensions.Select(extension => $"*{extension}")
                .Concat(CodeEditorFileTypes.SupportedFileNames).ToArray());
        model.RequestFileAsync = () => PickAsync(new ServerFilePickerOptions(Label("code_editor.open_remote_file"), ServerFilePickerMode.OpenFile,
            [SourceFilter(), new ServerFilePickerFilter(Label("code_editor.preview.image_filter"),
                ImageDecoder.SupportedExtensions.Select(extension => $"*{extension}").ToArray()),
                new ServerFilePickerFilter(Label("code_editor.preview.all_files"), ["*"])]));
        model.RequestFolderAsync = () => PickAsync(new ServerFilePickerOptions(Label("code_editor.open_remote_folder"), ServerFilePickerMode.SelectFolder));
        model.RequestSavePathAsync = name => PickAsync(new ServerFilePickerOptions(Label("code_editor.save_remote_file"),
            ServerFilePickerMode.SaveFile, [SourceFilter()], name));
        if (context.ServerFiles.IsSshSession)
            model.ConfirmSftpOverwriteAsync = path => owner.ConfirmAsync(Label("code_editor.sftp.overwrite_title"),
                Format("code_editor.sftp.overwrite_message", path), Label("code_editor.sftp.overwrite"));
        model.RequestDeleteEntryAsync = (path, directory) => owner.ConfirmAsync(
            Label(directory ? "code_editor.context.delete_folder" : "code_editor.context.delete_file"),
            directory ? Format("code_editor.context.delete_contents", path) : path,
            Label("code_editor.context.delete_action"));
        model.RequestDiscardChangesAsync = document => owner.ConfirmAsync(Label("code_editor.close_dirty_title"),
            document.Path ?? document.DisplayName, Label("code_editor.discard_changes"));
        model.RequestSettingsAsync = async () =>
        {
            try
            {
                await owner.ShowDialogAsync<bool>(Label("code_editor.settings.title"), dialog =>
                {
                    model.CloseSettingsAction = () => dialog.Close(true);
                    return new CodeEditorSettingsView { DataContext = model };
                }, new Size(440, 300));
            }
            finally { model.CloseSettingsAction = null; }
        };
        model.RequestEntryNameAsync = (action, node) =>
        {
            var rename = action == EditorTreeAction.Rename;
            var initial = rename ? node.Name : string.Empty;
            var title = Label("code_editor.context." + action.ToString().ToLowerInvariant()).TrimEnd('…');
            return owner.ShowDialogAsync<string>(title, dialog =>
            {
                var input = new TextBox { Text = initial };
                Avalonia.Automation.AutomationProperties.SetName(input, title);
                var error = new TextBlock { Text = Label("code_editor.context.invalid_name"), TextWrapping = TextWrapping.Wrap };
                var accept = new Button { Content = rename ? title : Label("code_editor.context.create"), IsDefault = true };
                accept.Classes.Add("accent");
                var cancel = new Button { Content = Label("common.cancel"), IsCancel = true };
                void Validate()
                {
                    var valid = CodeEditorViewModel.IsValidEntryName(input.Text);
                    error.IsVisible = !valid && !string.IsNullOrEmpty(input.Text);
                    accept.IsEnabled = valid && input.Text != initial;
                }
                input.TextChanged += (_, _) => Validate();
                Validate();
                input.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    if (TopLevel.GetTopLevel(input) is null || !input.Focus()) return;
                    var dot = initial.LastIndexOf('.');
                    input.SelectionStart = 0;
                    input.SelectionEnd = !node.IsDirectory && dot > 0 ? dot : initial.Length;
                }, DispatcherPriority.Input);
                accept.Click += (_, _) =>
                {
                    Validate();
                    if (accept.IsEnabled) dialog.Close(input.Text!);
                };
                cancel.Click += (_, _) => dialog.Cancel();
                var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8, Children = { accept, cancel } };
                DockPanel.SetDock(actions, Dock.Bottom);
                return new DockPanel { Margin = new Thickness(16), Children =
                    { actions, new ScrollViewer { Content = new StackPanel { Spacing = 8, Children = { input, error } } } } };
            }, new Size(420, 220));
        };
        model.ShowTreeOperationErrorAsync = message => owner.ShowDialogAsync<bool>(Label("code_editor.context.operation_error"), dialog =>
        {
            var accept = new Button { Content = Label("common.ok") };
            accept.Click += (_, _) => dialog.Close(true);
            return new ScrollViewer { Content = new StackPanel { Margin = new Thickness(20), Spacing = 12,
                Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, accept } } };
        }, new Size(480, 240));
        if (preferences is not null)
        {
            model.RequestEncodingAsync = () => preferences.PickEncodingAsync(owner, model.EncodingName);
        }

        async Task<string?> PickAsync(ServerFilePickerOptions options)
        {
            try
            {
                await files.RequireGrantAsync(AppPermissions.ServerFilesRead, closed);
                if (options.Mode == ServerFilePickerMode.SaveFile)
                    await files.RequireGrantAsync(AppPermissions.ServerFilesWrite, closed);
                var result = await context.ServerFiles.PickAsync(owner, options);
                if (result.Status == AppCapabilityResult.Succeeded) return result.Path;
                model.SetStatus(result.Status == AppCapabilityResult.PermissionDenied
                    ? "code_editor.permission_denied" : "explorer.error.not_signed_in");
                return null;
            }
            catch (OperationCanceledException) when (closed.IsCancellationRequested) { return null; }
            catch (InvalidOperationException error)
            {
                model.SetStatus("code_editor.status.open_failed", error.Message);
                return null;
            }
        }
    }
}

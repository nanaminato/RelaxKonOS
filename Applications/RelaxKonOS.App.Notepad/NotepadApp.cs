using RelaxKonOS.UI.TextEditing;
using System.Text.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.Input;
using RelaxKonOS.Core.Primitives;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Notepad;

public sealed class NotepadApp : IExternalRemoteApplication, IExternalFileOpenApplication
{
    private static readonly IReadOnlyList<string> Extensions = LoadExtensions();

    public ApplicationManifest Manifest { get; } = new(new AppId("relaxkonos.notepad"), "Notebook", "1.0.4", "📝",
        RequestedPermissions: [AppPermissions.ServerFilesRead, AppPermissions.ServerFilesWrite],
        SupportedFileExtensions: Extensions, SupportsExtensionlessFiles: true, SupportsTextFiles: true);

    public Task ActivateAsync(IExternalAppContext context, CancellationToken cancellationToken = default) =>
        OpenEditorAsync(context, null, cancellationToken);

    public Task OpenFileAsync(IExternalAppContext context, string path, CancellationToken cancellationToken = default) =>
        OpenEditorAsync(context, path, cancellationToken);

    private async Task OpenEditorAsync(IExternalAppContext context, string? path, CancellationToken cancellationToken)
    {
        var preferences = context.TextEditorPreferences;
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var cancellation = lifetime.Token;
        var labels = new NotepadText(context.SystemLanguage);
        var model = new NotepadViewModel(labels, ReadAsync, new Writer(WriteAsync), preferences?.DefaultEncoding ?? "UTF-8",
            cancellation, context.ServerFiles.IsPathCaseSensitive);
        IExternalAppWindowHandle owner;
        try
        {
            var view = new NotepadView { DataContext = model };
            owner = context.Windows.ShowWindow(model.Title, view, new Rect(160, 100, 820, 580), Manifest.IconGlyph);
            view.AttachWindowHeader(owner.Window);
            owner.Closed.Register(() =>
            {
                lifetime.Cancel();
                lifetime.Dispose();
                model.Dispose();
            });
        }
        catch
        {
            lifetime.Dispose();
            model.Dispose();
            throw;
        }

        owner.Window.CanCloseAsync = model.CanReplaceAsync;
        owner.Window.KeyDown += (_, e) =>
        {
            _ = WindowShortcut.TryExecute(e, RemoteKey.Letter('N'), RemoteKeyModifiers.Control, model.NewDocumentCommand)
                || WindowShortcut.TryExecute(e, RemoteKey.Letter('O'), RemoteKeyModifiers.Control, model.OpenDocumentCommand)
                || WindowShortcut.TryExecute(e, RemoteKey.Letter('S'), RemoteKeyModifiers.Control, model.SaveCommand)
                || WindowShortcut.TryExecute(e, RemoteKey.Letter('S'), RemoteKeyModifiers.Control | RemoteKeyModifiers.Shift, model.SaveAsCommand);
        };

        model.RequestDocumentChoiceAsync = () => owner.ShowDialogAsync<DocumentCloseChoice>(
            labels["notepad.save_changes"], dialog => new DocumentClosePrompt(model.CurrentPath ?? model.DocumentName,
                labels["common.save"], labels["common.discard"], labels["common.cancel"], dialog.Close), new Size(460, 210));
        model.RequestFileAsync = () => ChooseFileAsync(null);
        model.RequestSavePathAsync = ChooseFileAsync;
        if (preferences is not null)
        {
            model.SaveDefaultEncodingAsync = preferences.SetDefaultEncodingAsync;
            model.RequestEncodingAsync = () => preferences.PickEncodingAsync(owner, model.EncodingName);
        }
        model.RequestSettingsAsync = async () =>
        {
            try
            {
                await owner.ShowDialogAsync<bool>(labels["notepad.settings.title"], dialog =>
                {
                    model.CloseSettingsAction = () => dialog.Close(true);
                    return new NotepadSettingsView { DataContext = model };
                }, new Size(420, 300));
            }
            finally { model.CloseSettingsAction = null; }
        };

        if (path is not null) await model.OpenPathAsync(path);

        async Task<string?> ChooseFileAsync(string? fileName)
        {
            await RequireAsync(AppPermissions.ServerFilesRead, cancellation);
            if (fileName is not null) await RequireAsync(AppPermissions.ServerFilesWrite, cancellation);
            var result = await context.ServerFiles.PickAsync(owner, new ServerFilePickerOptions(
                labels[fileName is null ? "notepad.open_remote_file" : "notepad.save_remote_file"],
                fileName is null ? ServerFilePickerMode.OpenFile : ServerFilePickerMode.SaveFile,
                [new ServerFilePickerFilter(labels["notepad.text_file_filter"], Extensions.Select(extension => "*" + extension).ToArray(),
                    IncludeExtensionlessFiles: true)], SuggestedFileName: fileName));
            CheckResult(result.Status, fileName is null ? "notepad.status.connect_before_open" : "notepad.status.connect_before_save");
            return result.Path;
        }

        async Task<ServerFileContentResult> ReadAsync(string filePath, CancellationToken token)
        {
            await RequireAsync(AppPermissions.ServerFilesRead, token);
            var result = await context.ServerFiles.ReadAsync(filePath, token);
            CheckResult(result.Status, "notepad.status.connect_before_open");
            return result;
        }

        async Task<string> WriteAsync(string filePath, byte[] content, string? expected, CancellationToken token)
        {
            await RequireAsync(AppPermissions.ServerFilesWrite, token);
            var capability = context.ServerFiles.GetEditorWriteCapabilities(filePath);
            CheckResult(capability.Status, "notepad.status.connect_before_save");
            if (!(expected is null ? capability.CanCreateExclusive : capability.CanReplaceIfMatch)
                || capability.MaximumWriteBytes is not { } limit)
                throw new InvalidOperationException(labels["notepad.status.connect_before_save"]);
            if (content.LongLength > limit)
                throw new InvalidOperationException(string.Format(labels["notepad.status.limit"], limit / 1024));
            var result = await context.ServerFiles.WriteConditionalAsync(filePath, content, expected, token);
            if (result.Status == AppCapabilityResult.Conflict) throw new EditorWriteConflictException(labels["notepad.status.changed"]);
            CheckResult(result.Status, "notepad.status.connect_before_save");
            return result.Version!;
        }

        async Task RequireAsync(string permission, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var status = context.Permissions.GetStatus(permission);
            if (status == AppPermissionStatus.Undecided)
                status = await context.Permissions.RequestAsync(permission, token);
            if (status != AppPermissionStatus.Granted) throw new UnauthorizedAccessException();
        }

        void CheckResult(AppCapabilityResult status, string unavailableMessage)
        {
            if (status == AppCapabilityResult.PermissionDenied) throw new UnauthorizedAccessException();
            if (status != AppCapabilityResult.Succeeded) throw new InvalidOperationException(labels[unavailableMessage]);
        }
    }

    private sealed class Writer(Func<string, byte[], string?, CancellationToken, Task<string>> submit) : IEditorFileWriter
    {
        public Task<string> WriteEditorFileAsync(string path, byte[] content, string? expectedVersion, CancellationToken ct) =>
            submit(path, content, expectedVersion, ct);
    }

    private static IReadOnlyList<string> LoadExtensions()
    {
        using var stream = typeof(NotepadApp).Assembly.GetManifestResourceStream("Notepad.Manifest.json")!;
        using var manifest = JsonDocument.Parse(stream);
        return manifest.RootElement.GetProperty("supportedFileExtensions").Deserialize<string[]>()!;
    }
}

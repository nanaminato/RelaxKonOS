using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.Primitives;
using RelaxKonOS.UI.Imaging;

namespace RelaxKonOS.App.ImageViewer;

/// <summary>Package entry point for Image Viewer.</summary>
public class ImageViewerApp : IExternalRemoteApplication, IExternalFileOpenApplication
{
    public virtual ApplicationManifest Manifest { get; } = new(new AppId("relaxkonos.imageviewer"),
        "Image Viewer", "1.0.18", IconGlyph: "🖼️", RequestedPermissions: [AppPermissions.ServerFilesRead],
        SupportedFileExtensions: ImageDecoder.SupportedExtensions);

    protected virtual string? TitleOverride(string language, string? path) => null;

    public Task ActivateAsync(IExternalAppContext context, CancellationToken cancellationToken = default) =>
        OpenViewerAsync(context, null, cancellationToken);

    public Task OpenFileAsync(IExternalAppContext context, string path, CancellationToken cancellationToken = default) =>
        OpenViewerAsync(context, path, cancellationToken);

    private async Task OpenViewerAsync(IExternalAppContext context, string? path, CancellationToken cancellationToken)
    {
        var model = new ImageViewerViewModel(context.SystemLanguage,
            (file, token) => ReadImageAsync(context.ServerFiles, context.Permissions, file, token),
            isSshSession: context.ServerFiles.IsSshSession, title: TitleOverride);
        IExternalAppWindowHandle window;
        try
        {
            var view = new ImageViewerView { DataContext = model };
            window = context.Windows.ShowWindow(model.ViewerTitle, view, bounds: new Rect(180, 100, 880, 640), iconGlyph: Manifest.IconGlyph);
            window.Closed.Register(model.Dispose);
            model.HasReadPermission = () => context.Permissions.IsGranted(AppPermissions.ServerFilesRead);
            model.OpenPermissionsAsync = context.Permissions.OpenSettingsAsync;
            model.RequestImageAsync = async () =>
            {
                var permission = context.Permissions.GetStatus(AppPermissions.ServerFilesRead);
                if (permission == AppPermissionStatus.Undecided)
                    permission = await context.Permissions.RequestAsync(AppPermissions.ServerFilesRead, window.Closed);
                if (permission != AppPermissionStatus.Granted) throw new UnauthorizedAccessException();
                window.Closed.ThrowIfCancellationRequested();
                if (!model.CanReadFiles) return null;
                var result = await context.ServerFiles.PickAsync(window, new ServerFilePickerOptions(
                    model.OpenText, ServerFilePickerMode.OpenFile,
                    [new ServerFilePickerFilter(model.ImageFilterText, ImageDecoder.SupportedExtensions
                        .Select(extension => $"*{extension}").ToArray())]));
                return result.Status switch
                {
                    AppCapabilityResult.Succeeded => result.Path,
                    AppCapabilityResult.PermissionDenied => throw new UnauthorizedAccessException(),
                    _ => throw new IOException(),
                };
            };
            view.AttachWindow(window.Window);
            if (!context.ServerFiles.IsSshSession)
                model.ObserveConnection(context.ServerConnection);
        }
        catch
        {
            model.Dispose();
            throw;
        }

        if (string.IsNullOrWhiteSpace(path) || !model.CanReadFiles) return;

        var selection = model.BeginSelection();
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, window.Closed);
        try
        {
            if (context.Permissions.GetStatus(AppPermissions.ServerFilesRead) == AppPermissionStatus.Undecided)
                await context.Permissions.RequestAsync(AppPermissions.ServerFilesRead, opening.Token);
            if (model.IsSelected(selection)) await model.OpenPathAsync(path, opening.Token);
        }
        catch (OperationCanceledException) when (opening.IsCancellationRequested) { }
    }

    private static async Task<byte[]?> ReadImageAsync(IServerFiles files, IAppPermissionScope permissions,
        string path, CancellationToken cancellationToken)
    {
        var result = await files.OpenReadAsync(path, cancellationToken);
        if (result.Content is not { } content)
        {
            switch (result.Status)
            {
                case AppCapabilityResult.PermissionDenied:
                    throw new UnauthorizedAccessException();
                case AppCapabilityResult.InvalidArgument:
                    return null;
                default:
                    throw new IOException($"Server files are unavailable ({result.Status}).");
            }
        }

        await using (content)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!permissions.IsGranted(AppPermissions.ServerFilesRead)) throw new UnauthorizedAccessException();
            const int limit = 32 * 1024 * 1024;
            using var data = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await content.ReadAsync(buffer, cancellationToken)) != 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!permissions.IsGranted(AppPermissions.ServerFilesRead)) throw new UnauthorizedAccessException();
                if (data.Length + read > limit) throw new ImageTooLargeException();
                data.Write(buffer, 0, read);
            }
            return data.ToArray();
        }
    }
}

internal sealed class ImageTooLargeException : IOException;

using Avalonia.Media.Imaging;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.WorkspaceSettings;
using RelaxKonOS.Protocol.Workspace;

namespace RelaxKonOS.Client.Services;

/// <summary>将 Workspace 中的 <c>custom:{blobId}</c> 壁纸键解析为本机可渲染图片。
/// 图片本身由服务端保存并按需下载；ShellSettings 只持有当前会话的渲染缓存。</summary>
public sealed class WallpaperService(IAuthSession session, IWallpaperClient client, ShellSettings settings, ServerCenter.SshDesktopSession sshDesktop)
{
    internal Func<Stream, string, CancellationToken, Task> CaptureUpload()
    {
        var fileSource = sshDesktop.CaptureFileSource();
        var endpoint = fileSource.Endpoint;
        var generation = settings.DesktopWriteGeneration;
        var revision = settings.PreferencesRevision;
        var identity = endpoint is null ? session.Tokens : null;
        var service = endpoint is null ? session.ServiceId : null;
        var workspaceId = endpoint is null ? session.CurrentWorkspace?.Id : null;
        bool Current() => sshDesktop.IsFileSourceCurrent(fileSource)
            && settings.DesktopWriteGeneration == generation && settings.PreferencesRevision == revision
            && (endpoint is not null || (identity is not null && service is not null && workspaceId.HasValue
                && IsCurrent(service, identity.AccessToken, workspaceId.Value)));
        return (image, name, ct) => UploadAndApplyAsync(image, name, revision, Current, ct);
    }

    private async Task UploadAndApplyAsync(Stream image, string fileName, long? revision, Func<bool> current, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!current()) throw new OperationCanceledException();
        if (sshDesktop.IsConnected)
        {
            var directory = sshDesktop.PreferencesDirectory;
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "wallpaper");
            using var bytes = new MemoryStream();
            await image.CopyToAsync(bytes, ct);
            if (!current()) throw new OperationCanceledException();
            bytes.Position = 0;
            var bitmap = new Bitmap(bytes);
            await File.WriteAllBytesAsync(path, bytes.ToArray(), ct);
            if (!current()) { bitmap.Dispose(); return; }
            settings.SetCustomWallpaper("custom:ssh-local", bitmap);
            sshDesktop.SavePreferences();
            return;
        }
        if (session is not { State: AuthSessionState.Authenticated, ServiceId: { } serviceId, EffectiveBaseUrl: { } url, Tokens: { } tokens, CurrentWorkspace: { } workspace })
            throw new InvalidOperationException("Sign in before setting a synchronized wallpaper.");
        if (revision is null or < 0) throw new InvalidOperationException("settings.revision_required");
        var preferences = await client.UploadAsync(url, tokens.AccessToken, workspace.Id, revision.Value, image, fileName, ct);
        if (!current() || !IsCurrent(serviceId, tokens.AccessToken, workspace.Id) || ct.IsCancellationRequested) return;
        await ApplyAsync(preferences, ct);
    }

    public async Task ApplyAsync(WorkspacePreferencesDto preferences, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (sshDesktop.IsConnected) return;
        settings.Apply(preferences);
        if (!TryGetBlobId(preferences.WallpaperKey, out var blobId)) return;
        // Wallpaper blobs are immutable. A live image for this key remains valid across
        // settings-stream refreshes, so avoid both a redundant download and a visual reset.
        if (settings.HasLoadedCustomWallpaper(preferences.WallpaperKey)) return;
        if (session is not { State: AuthSessionState.Authenticated, ServiceId: { } serviceId, EffectiveBaseUrl: { } url, Tokens: { } tokens, CurrentWorkspace: { } workspace })
            return;
        try
        {
            var bytes = await client.DownloadAsync(url, tokens.AccessToken, workspace.Id, blobId, ct);
            if (ct.IsCancellationRequested || !IsCurrent(serviceId, tokens.AccessToken, workspace.Id)
                || settings.CurrentWallpaperKey != preferences.WallpaperKey) return;
            using var stream = new MemoryStream(bytes, writable: false);
            settings.SetCustomWallpaper(preferences.WallpaperKey, new Bitmap(stream));
        }
        catch
        {
            // Keep the built-in fallback selected by ShellSettings. The next sync / login retries.
        }
    }

    /// <summary>The login identity, not the transport address, decides whether the result still applies.</summary>
    private bool IsCurrent(string serviceId, string token, Guid workspaceId) =>
        session.State == AuthSessionState.Authenticated && session.ServiceId == serviceId
        && session.Tokens?.AccessToken == token && session.CurrentWorkspace?.Id == workspaceId;

    private static bool TryGetBlobId(string? key, out string blobId)
    {
        blobId = string.Empty;
        if (string.IsNullOrWhiteSpace(key)
            || !key.StartsWith(WorkspacePreferencesDto.CustomWallpaperPrefix, StringComparison.OrdinalIgnoreCase))
            return false;
        var value = key[WorkspacePreferencesDto.CustomWallpaperPrefix.Length..];
        if (!Guid.TryParseExact(value, "N", out _)) return false;
        blobId = value;
        return true;
    }
}

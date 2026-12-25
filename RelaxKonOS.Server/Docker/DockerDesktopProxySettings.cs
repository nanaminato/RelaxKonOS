using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Docker;

/// <summary>
/// Docker Desktop ignores proxies configured in <c>daemon.json</c> and reads its own per-user JSON
/// settings file instead, so that file is the only supported way to route pulls through a proxy on
/// Windows. The document is edited in place: unknown keys, including settings the operator changed
/// in the Docker Desktop UI, must survive.
/// </summary>
internal static class DockerDesktopProxySettings
{
    /// <summary>Docker Desktop 4.34 renamed the file; older installations still use the old name.</summary>
    private static readonly string[] FileNames = ["settings-store.json", "settings.json"];
    private const string ProxyModeKey = "ProxyHTTPMode";
    private const string HttpProxyKey = "OverrideProxyHTTP";
    private const string HttpsProxyKey = "OverrideProxyHTTPS";
    private const string ExcludeKey = "OverrideProxyExclude";
    internal const string ManualMode = "manual";
    internal const string SystemMode = "system";

    // Session zero and another user's roaming profile are never Desktop management targets.
    internal static string? ResolveSettingsPath()
    {
        if (!OperatingSystem.IsWindows() || !Environment.UserInteractive) return null;
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        return self.SessionId > 0
            ? ResolveProfile(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData))
            : null;
    }

    internal static string? ResolveProfile(string directory)
    {
        if (!Path.IsPathFullyQualified(directory)) return null;
        try
        {
            var root = Path.Combine(directory, "Docker");
            var matches = Directory.EnumerateFileSystemEntries(root)
                .Where(file => FileNames.Contains(Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)).Take(2).ToArray();
            return matches.Length == 1 && ReadImage(matches[0]) != null ? matches[0] : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private sealed record SettingsImage(string Revision, JsonObject Document);

    private static SettingsImage? ReadImage(string path)
    {
        if (!Path.IsPathFullyQualified(path)) return null;
        var file = new FileInfo(path);
        for (var folder = file.Directory; folder != null; folder = folder.Parent)
            if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
        if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length is <= 0 or > 1048576)
            return null;
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is <= 0 or > 1048576) return null;
        var bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        var content = JsonNode.Parse(bytes, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (content is not JsonObject document) return null;
        foreach (var key in new[] { ProxyModeKey, HttpProxyKey, HttpsProxyKey, ExcludeKey })
            if (document.TryGetPropertyValue(key, out var value) && value?.GetValueKind() != JsonValueKind.String) return null;
        return new(Convert.ToHexString(SHA256.HashData(bytes)), document);
    }

    internal static string? Revision(string path)
    {
        try { return ReadImage(path)?.Revision; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>
    /// Writes the proxy the daemon should use. A file that cannot be parsed is left untouched:
    /// overwriting it would destroy settings this feature does not understand.
    /// </summary>
    internal static bool TryWrite(string path, string revision, string httpProxy, string httpsProxy, string noProxy, bool enabled, out string problemCode)
    {
        problemCode = string.Empty;
        JsonObject document;
        try
        {
            if (ReadImage(path) is not { } image || image.Revision != revision)
            {
                problemCode = DockerProxyProblem.DesktopSettingsUnreadable;
                return false;
            }
            document = image.Document;
        }
        catch (JsonException) { problemCode = DockerProxyProblem.DesktopSettingsInvalid; return false; }
        catch (IOException) { problemCode = DockerProxyProblem.DesktopSettingsUnreadable; return false; }
        catch (UnauthorizedAccessException) { problemCode = DockerProxyProblem.DesktopSettingsUnreadable; return false; }

        if (enabled)
        {
            document[ProxyModeKey] = ManualMode;
            document[HttpProxyKey] = httpProxy;
            document[HttpsProxyKey] = httpsProxy;
            if (noProxy.Length > 0) document[ExcludeKey] = noProxy;
            else document.Remove(ExcludeKey);
        }
        else
        {
            // Restoring system mode removes the overrides rather than pointing them at an empty
            // string, which Docker Desktop would treat as a configured but unusable proxy.
            document[ProxyModeKey] = SystemMode;
            document.Remove(HttpProxyKey);
            document.Remove(HttpsProxyKey);
            document.Remove(ExcludeKey);
        }

        var temporary = path + ".relaxkonos-" + Guid.NewGuid().ToString("N");
        var created = false;
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(document, new JsonSerializerOptions { WriteIndented = true });
            if (bytes.Length > 1048576) { problemCode = DockerProxyProblem.DesktopSettingsInvalid; return false; }
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                output.Write(bytes);
                output.Flush(true);
            }
            if (Revision(path) != revision) { problemCode = DockerProxyProblem.DesktopSettingsLocked; return false; }
            File.Replace(temporary, path, null);
            return true;
        }
        catch (IOException) { problemCode = DockerProxyProblem.DesktopSettingsLocked; return false; }
        catch (UnauthorizedAccessException) { problemCode = DockerProxyProblem.DesktopSettingsDenied; return false; }
        finally { if (created && File.Exists(temporary)) TryDelete(temporary); }
    }

    /// <summary>
    /// Reads the proxy Docker Desktop currently has stored, or null when the file is absent,
    /// unreadable, not JSON, or holds no proxy keys. A read failure is reported as "nothing to
    /// show" rather than as an error: this is a diagnostic view of another application's file.
    /// </summary>
    internal static DockerDesktopProxyDto? TryRead(string path)
    {
        try
        {
            if (ReadImage(path) is not { } image) return null;
            var document = image.Document;
            return new DockerDesktopProxyDto(
                ReadString(document, ProxyModeKey),
                ReadString(document, HttpProxyKey),
                ReadString(document, HttpsProxyKey),
                ReadString(document, ExcludeKey),
                path);
        }
        catch (JsonException) { return null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>Docker Desktop stores these as strings; any other JSON type is not a proxy value.</summary>
    private static string ReadString(JsonObject document, string key) =>
        document.TryGetPropertyValue(key, out var node)
        && node is not null && node.GetValueKind() == JsonValueKind.String
            ? node.GetValue<string>()
            : string.Empty;

    /// <summary>
    /// Stops or starts Docker Desktop through its own CLI. Docker Desktop rewrites its settings file
    /// while shutting down, so the caller must stop it before writing and start it afterwards.
    /// </summary>
    internal static Task<bool> RunDesktopCommandAsync(string command, TimeSpan timeout, CancellationToken cancellationToken) =>
        DockerDesktopCli.RunAsync(command, timeout, cancellationToken);

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { /* A leftover temporary file is harmless. */ }
        catch (UnauthorizedAccessException) { /* A leftover temporary file is harmless. */ }
    }
}

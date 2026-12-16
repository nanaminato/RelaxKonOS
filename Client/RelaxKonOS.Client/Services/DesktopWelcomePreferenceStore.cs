using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Shell;

namespace RelaxKonOS.Client.Services;

public sealed record WelcomeScope(string ServiceId, Guid ServerInstanceId, Guid UserId, Guid DeviceId);
public enum WelcomeMarker { Missing, Completed, SessionOnly, Unavailable }

public sealed class DesktopWelcomePreferenceStore
{
    private static readonly object Gate = new();
    private readonly string _path;
    public DesktopWelcomePreferenceStore() : this(ClientDataPaths.Root) { }
    internal DesktopWelcomePreferenceStore(string root) => _path = Path.Combine(root, "desktop-welcome.json");

    public WelcomeMarker Read(WelcomeScope scope) => Access(scope, null);
    public WelcomeMarker MarkCompleted(WelcomeScope scope) => Access(scope, true);
    public WelcomeMarker ClearCurrent(WelcomeScope scope) => Access(scope, false);

    private WelcomeMarker Access(WelcomeScope scope, bool? update)
    {
        if (string.IsNullOrWhiteSpace(scope.ServiceId) || scope.ServerInstanceId == Guid.Empty ||
            scope.UserId == Guid.Empty || scope.DeviceId == Guid.Empty) return WelcomeMarker.SessionOnly;
        var key = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Version = 1, Scope = scope })));
        lock (Gate)
        {
            try
            {
                Document data;
                try
                {
                    using var stream = File.OpenRead(_path);
                    if (stream.Length > 1024 * 1024 || JsonSerializer.Deserialize<Document>(stream) is not
                        { Version: 1, Completed: not null } parsed ||
                        parsed.Completed.Any(k => k is not { Length: 64 } || !k.All(Uri.IsHexDigit)))
                        return WelcomeMarker.Unavailable;
                    data = parsed;
                }
                catch (FileNotFoundException) { data = new(1, []); }
                catch (DirectoryNotFoundException) { data = new(1, []); }
                var completed = data.Completed.Contains(key);
                if (update is null || update == completed)
                    return completed ? WelcomeMarker.Completed : WelcomeMarker.Missing;
                if (update.Value) data.Completed.Add(key);
                else data.Completed.Remove(key);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(data);
                if (bytes.Length > 1024 * 1024) return WelcomeMarker.Unavailable;
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        output.Write(bytes);
                    File.Move(temporary, _path, overwrite: true);
                }
                finally { File.Delete(temporary); }
                return update.Value ? WelcomeMarker.Completed : WelcomeMarker.Missing;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                return WelcomeMarker.Unavailable;
            }
        }
    }

    private sealed record Document(int Version, HashSet<string> Completed);
}

internal sealed record WelcomeLogin(string ServiceId, Guid Login, Guid Workspace, Guid User, Guid Device)
{
    public static WelcomeLogin? Capture(IAuthSession session) =>
        session is { State: AuthSessionState.Authenticated, ServiceId: { } service, CurrentSession: { } login,
            CurrentWorkspace: { } workspace, CurrentUser: { } user, CurrentDevice: { } device } &&
        !string.IsNullOrWhiteSpace(service) && login.Id != Guid.Empty && login.WorkspaceId == workspace.Id &&
        login.UserId == user.Id && login.DeviceId == device.Id
            ? new(service, login.Id, workspace.Id, user.Id, device.Id) : null;

    public async Task<WelcomeScope?> ResolveAsync(IServerRegistry registry)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var context = await registry.GetContextAsync(timeout.Token);
            if (context.CurrentUserId != User || context.WorkspaceId != Workspace || context.DeviceId != Device) return null;
            return new(ServiceId, context.ServerInstanceId, User, Device);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException
            or JsonException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException or RelaxKonOsAuthException)
        {
            return new(ServiceId, Guid.Empty, User, Device);
        }
    }
}

internal sealed class DesktopSetupFlow(DesktopWelcomePreferenceStore store)
{
    private WelcomeLogin? _dismissed;
    private bool _showing;

    public async Task<DesktopSetupResult> RunAsync(WelcomeLogin login, Func<bool> current,
        Func<bool> completed, Func<Task<WelcomeScope?>> resolve, Func<WelcomeScope, Task<DesktopSetupResult>> show, bool manual)
    {
        if (_showing || !current() || !manual && (_dismissed == login || completed())) return DesktopSetupResult.Cancelled;
        _showing = true;
        try
        {
            var scope = await resolve();
            if (scope is null || !current() || !manual && (completed() || store.Read(scope) == WelcomeMarker.Completed))
                return DesktopSetupResult.Cancelled;
            var result = await show(scope);
            if (!current()) return DesktopSetupResult.Cancelled;
            _dismissed = login;
            if (result == DesktopSetupResult.Skipped && scope.ServerInstanceId != Guid.Empty)
            {
                if (await resolve() != scope || !current()) return DesktopSetupResult.Cancelled;
                store.MarkCompleted(scope);
            }
            return current() ? result : DesktopSetupResult.Cancelled;
        }
        finally { _showing = false; }
    }
}

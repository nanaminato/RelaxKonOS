using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using RelaxKonOS.App.Databases;
using RelaxKonOS.App.Databases.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.AppSettings;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.AppSettings;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Protocol.Workspace;

public class DatabaseWindowAuth : EventAlertsAuthFixture
{
    public SessionDto Login { get; set; } = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow, SessionStatus.Active, Guid.NewGuid(), "fixture", DateTimeOffset.UtcNow);

    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        "get_AssignedRole" => DeviceRole.Observer,
        "get_CurrentSession" => Login,
        "get_CurrentWorkspace" => new WorkspaceDto(Login.WorkspaceId, Login.UserId, "fixture", WorkspaceState.Running,
            Login.CreatedAt, null),
        _ => base.Invoke(method, args)
    };
}

internal static class DatabaseWindowSessionChecks
{
    public static void Run(ShellSettings settings, ISystemLanguage language)
    {
        foreach (var change in new[] { "account", "connection", "login", "workspace", "owner" })
        {
            var app = new DatabasePackageApp();
            var auth = DispatchProxy.Create<IAuthSession, DatabaseWindowAuth>();
            var session = (DatabaseWindowAuth)(object)auth;
            session.UserId = session.Login.UserId;
            session.Server = new ServerDescriptorDto(HostPlatformKind.Linux, [ServerCapabilities.Database]);
            var permissions = new CertificateCapabilityChecks.Permission(app.Manifest.Id.Value);
            permissions.Granted.Add(AppPermissions.ServerDatabasesRead);
            var navigation = new PackageNavigationProbe(permissions);
            var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "database-session.json"));
            var windows = new RelaxKonOS.WindowManager.WindowManager();
            windows.Attach(new Canvas { Width = 1280, Height = 900 });
            using var http = new HttpClient();
            var pending = new PendingTasks();
            var factory = new ExternalAppContextFactory(permissions, navigation, language, settings, null!, auth,
                null!, windows, null!, new ExplorerClient(http, auth, memory), new SshDesktopSession(null!, settings),
                null!, null!, null!, pending, navigation, memory, null!, null!, null!, null!,
                createInstallationClient: () => pending);
            app.ActivateAsync(factory.Create(app.Manifest)).GetAwaiter().GetResult();
            var main = windows.Windows.Single();
            var model = (DatabaseViewModel)((DatabaseWorkspace)main.View.Content!).DataContext!;
            session.NotifyStateChanged();
            Dispatcher.UIThread.RunJobs();
            if (windows.Windows.Count != 1 || pending.Queries.Count != 11 ||
                pending.Queries.Values.Any(token => token.IsCancellationRequested))
                throw new InvalidOperationException($"Expected eleven independent database tasks, found {pending.Queries.Count}.");
            if (change == "account") session.UserId = Guid.NewGuid();
            if (change == "connection") session.ServiceId = "http://replacement.invalid";
            if (change == "workspace") session.Login = session.Login with { WorkspaceId = Guid.NewGuid() };
            if (change == "login") session.Login = session.Login with { Id = Guid.NewGuid() };
            if (change == "owner") main.CloseCommand.Execute(null);
            else if (change == "login") Task.Run(session.NotifyStateChanged).GetAwaiter().GetResult();
            else session.NotifyStateChanged();
            Dispatcher.UIThread.RunJobs();
            pending.Response.SetResult(new(Guid.NewGuid(), InstallationServiceId.MySql,
                InstallationOperationKind.Configure, InstallationOperationState.Running, InstallationStage.Configuring,
                null, null, DateTimeOffset.UtcNow, null, null, true));
            Dispatcher.UIThread.RunJobs();
            if (windows.Windows.Count != 0 || pending.Queries.Values.Any(token => !token.IsCancellationRequested)
                || pending.Saves != 0 || model.MySql!.Installation.Operation is not null)
                throw new InvalidOperationException("A stale database workspace survived " + change);
            Console.WriteLine("PASS database window closed and eleven outstanding queries cancelled after " + change);
        }
    }

    private sealed class PendingTasks : IInstallationOperations, IAppSettingsClient
    {
        public Dictionary<InstallationServiceId, CancellationToken> Queries { get; } = [];
        public TaskCompletionSource<InstallationOperationDto?> Response { get; } = new();
        public int Saves { get; private set; }

        public Task<InstallationOperationDto?> GetActiveAsync(InstallationServiceId service, CancellationToken token)
        {
            Queries.Add(service, token);
            return Response.Task;
        }

        public Task<AppSettingsDocumentDto?> GetAsync(string appId, AppSettingsScope scope, string key,
            CancellationToken token) => Task.FromResult<AppSettingsDocumentDto?>(null);
        public Task<AppSettingsDocumentDto> SaveAsync(string appId, AppSettingsScope scope, string key, JsonElement value,
            int schemaVersion, long? expectedRevision, CancellationToken token)
        {
            Saves++;
            throw new InvalidOperationException("Unexpected workspace write");
        }
        public Task ClearAsync(string appId, CancellationToken token) => throw new NotSupportedException();
        public Task<InstallationOperationDto?> StartAsync(InstallationServiceId service, InstallationOperationKind kind,
            object options, string key, CancellationToken token) => throw new NotSupportedException();
        public Task<InstallationOperationDto?> GetAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
        public Task<InstallationOperationDto?> CancelAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }
}

using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.TaskManager;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.SystemMonitor;
using CoreAppPermissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

internal sealed class ServerProcessesCapability(AppId appId, IAppPermissionManager permissions,
    ExternalServerConnection connection, ITaskManagerClient client, IHostElevationBroker? broker) : IServerProcesses
{
    private readonly WorkspaceRequest.Window _window = new(connection.Session);
    private const string Permission = CoreAppPermissions.ServerProcessesManage;
    private IHostElevationBroker Elevation => broker ?? throw new InvalidOperationException("Host authorization is unavailable.");
    public Task<ProcessPageDto> QueryAsync(int page, int pageSize, string? filter, string? sort,
        bool descending, bool administratorMode, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.QueryProcessesAsync(page, pageSize, filter, sort, descending, administratorMode, cancellationToken),
            cancellationToken, administratorMode);

    public Task<(byte[] Data, string ContentType)?> GetIconAsync(int processId, DateTimeOffset startTime,
        bool administratorMode, CancellationToken cancellationToken) =>
        ExecuteAsync(() => client.GetProcessIconAsync(processId, startTime, administratorMode, cancellationToken), cancellationToken, administratorMode);

    public Task AuthorizeAdministratorAsync(CancellationToken cancellationToken)
    {
        return ExecuteAsync(() => Elevation.ExecuteAsync(HostElevationCapability.ProcessManage, "host/processes",
            () =>
            {
                WorkspaceRequest.CaptureAccessCheck()?.Invoke();
                return client.QueryProcessesAsync(pageSize: 1, elevated: true, ct: cancellationToken);
            }, cancellationToken), cancellationToken, control: true);
    }

    public Task<KillProcessResultDto> TerminateAsync(int processId, DateTimeOffset expectedStartTime,
        bool administratorMode, CancellationToken cancellationToken)
    {
        if (processId <= 0 || expectedStartTime == default)
            throw new ArgumentException("Process identity is incomplete.");
        return ExecuteAsync(() =>
        {
            var check = WorkspaceRequest.CaptureAccessCheck()!;
            return ProcessTerminationFlow.ExecuteAsync(administratorMode,
                elevated =>
                {
                    check();
                    return client.KillProcessAsync(processId, expectedStartTime, elevated, cancellationToken);
                },
                operation =>
                {
                    check();
                    return Elevation.ExecuteAsync(HostElevationCapability.ProcessManage, "host/processes", operation, cancellationToken);
                },
                () => !cancellationToken.IsCancellationRequested && connection.IsCurrent, HostElevationBroker.IsGrantRequired);
        }, cancellationToken, control: true);
    }

    private Task<T> ExecuteAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken, bool control)
    {
        var revision = permissions.GetRevision(appId, Permission);
        void Check()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!permissions.IsGranted(appId, Permission) || permissions.GetRevision(appId, Permission) != revision ||
                control && connection.Session.AssignedRole != RelaxKonOS.Protocol.Workspace.DeviceRole.Controller)
                throw new UnauthorizedAccessException();
            if (!connection.IsCurrent || !_window.Current(control: false))
                throw new InvalidOperationException("The application's server connection has changed.");
        }
        return WorkspaceRequest.WithAccessCheckAsync(Check, operation);
    }
}

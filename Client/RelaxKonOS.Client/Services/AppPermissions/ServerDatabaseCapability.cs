using System.Net;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.Installation;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Protocol.Installations;
using CoreAppPermissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

internal sealed class ServerDatabaseCapability(AppId appId, IAppPermissionManager permissions,
    ExternalServerConnection connection, Func<IServerPostgreSql>? createClient, CancellationToken lifetime,
    Func<IServerMySql>? createMySqlClient, Func<IInstallationOperations>? createInstallationClient,
    IHostElevationBroker? elevationBroker)
    : IServerPostgreSql, IServerMySql, IDatabaseInstallationOperations
{
    public Task<PostgreSqlState> ReadAsync(CancellationToken cancellationToken, Guid? instance = null) =>
        InvokeAsync(createClient, (client, token) => client.ReadAsync(token, instance), manage: false, cancellationToken);

    public Task<PostgreSqlState> MaintenancePlanAsync(CancellationToken cancellationToken) =>
        InvokeAsync(createClient, (client, token) => client.MaintenancePlanAsync(token), manage: false, cancellationToken);

    public Task<PostgreSqlState> MigrationPlanAsync(CancellationToken cancellationToken) =>
        InvokeAsync(createClient, (client, token) => client.MigrationPlanAsync(token), manage: false, cancellationToken);

    public Task StageCredentialAsync(PostgreSqlCredentialRequest request, CancellationToken cancellationToken) =>
        InvokeAsync(createClient, async (client, token) =>
        {
            await client.StageCredentialAsync(request, token);
            return true;
        }, manage: true, cancellationToken);

    Task<MySqlState?> IServerMySql.ReadAsync(CancellationToken cancellationToken) =>
        InvokeAsync(createMySqlClient, (client, token) => client.ReadAsync(token), manage: false, cancellationToken);

    Task IServerMySql.StageCredentialAsync(PostgreSqlCredentialRequest request, CancellationToken cancellationToken) =>
        InvokeAsync(createMySqlClient, async (client, token) =>
        {
            await client.StageCredentialAsync(request, token);
            return true;
        }, manage: true, cancellationToken);

    public Task<InstallationOperationDto?> StartAsync(InstallationServiceId service, InstallationOperationKind kind,
        object options, string key, CancellationToken cancellationToken)
    {
        VerifyInstallationService(service);
        return InvokeAsync(createInstallationClient, async (client, token) =>
            CheckReceipt(await client.StartAsync(service, kind, options, key, token), service, kind),
            manage: true, cancellationToken);
    }

    public Task<InstallationOperationDto?> GetActiveAsync(InstallationServiceId service, CancellationToken cancellationToken)
    {
        VerifyInstallationService(service);
        return InvokeAsync(createInstallationClient, async (client, token) =>
            CheckReceipt(await client.GetActiveAsync(service, token), service, activeOnly: true),
            manage: false, cancellationToken);
    }

    public Task<InstallationOperationDto?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        InvokeAsync(createInstallationClient, async (client, token) =>
        {
            if (id == Guid.Empty) return null;
            var operation = await client.GetAsync(id, token);
            return InstallationReceipt.Matches(operation, id: id) && IsDatabaseInstallationService(operation.Service) ? operation : null;
        }, manage: false, cancellationToken);

    public Task<InstallationOperationDto?> CancelAsync(Guid id, CancellationToken cancellationToken) =>
        InvokeAsync(createInstallationClient, async (client, token) =>
        {
            if (id == Guid.Empty) return null;
            var operation = await client.GetAsync(id, token);
            if (operation is null || !InstallationReceipt.Matches(operation, id: id)) return null;
            VerifyInstallationService(operation.Service);
            VerifyAccess(manage: true);
            token.ThrowIfCancellationRequested();
            return CheckReceipt(await client.CancelAsync(id, token), operation.Service, operation.Kind, id);
        }, manage: true, cancellationToken);

    public async Task<bool> RequestAuthorizationAsync(InstallationServiceId service, CancellationToken cancellationToken = default)
    {
        VerifyInstallationService(service);
        VerifyAccess(manage: true);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
        using var invalidation = connection.ObserveInvalidation(cancellation.Cancel);
        var check = CaptureAccess(true, cancellation.Token);
        check();
        if (elevationBroker is null) return false;

        try
        {
            return await WorkspaceRequest.WithAccessCheckAsync(check, () =>
                elevationBroker.RequestGrantAsync(InstallationClient.ElevationCapability(service),
                    service.ToString().ToLowerInvariant(), cancellation.Token));
        }
        catch (RelaxKonOsAuthException error)
        {
            check();
            throw new InstallationAuthorizationException(error.Type.Split('/').Last());
        }
    }

    private static InstallationOperationDto? CheckReceipt(InstallationOperationDto? value, InstallationServiceId service,
        InstallationOperationKind? kind = null, Guid? id = null, bool activeOnly = false)
    {
        if (value is not null && !InstallationReceipt.Matches(value, service, kind, id, activeOnly))
            throw new InstallationApiException("installation.operation_unavailable", HttpStatusCode.BadGateway);
        return value;
    }

    private static void VerifyInstallationService(InstallationServiceId service)
    {
        if (!IsDatabaseInstallationService(service)) throw new UnauthorizedAccessException();
    }

    private static bool IsDatabaseInstallationService(InstallationServiceId service) => service is
        InstallationServiceId.PostgreSql or InstallationServiceId.PostgreSqlAccounts or InstallationServiceId.PostgreSqlAdminRecovery
        or InstallationServiceId.PostgreSqlRemoteAccess or InstallationServiceId.PostgreSqlMaintenance or InstallationServiceId.PostgreSqlBackupAutomation
        or InstallationServiceId.MySql or InstallationServiceId.MySqlAccounts or InstallationServiceId.MySqlAdminRecovery
        or InstallationServiceId.MySqlRemoteAccess or InstallationServiceId.MySqlMaintenance;

    private async Task<T> InvokeAsync<TClient, T>(Func<TClient>? createClient,
        Func<TClient, CancellationToken, Task<T>> operation,
        bool manage, CancellationToken cancellationToken) where TClient : class
    {
        VerifyAccess(manage);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
        using var invalidation = connection.ObserveInvalidation(cancellation.Cancel);
        var check = CaptureAccess(manage, cancellation.Token);
        check();
        var client = createClient?.Invoke() ?? throw new InvalidOperationException("database.state_unavailable");
        return await WorkspaceRequest.WithAccessCheckAsync(check, () => operation(client, cancellation.Token));
    }

    private Action CaptureAccess(bool manage, CancellationToken token)
    {
        var read = permissions.GetRevision(appId, CoreAppPermissions.ServerDatabasesRead);
        var write = manage ? permissions.GetRevision(appId, CoreAppPermissions.ServerDatabasesManage) : 0;
        return () =>
        {
            token.ThrowIfCancellationRequested();
            VerifyAccess(manage);
            if (read != permissions.GetRevision(appId, CoreAppPermissions.ServerDatabasesRead) ||
                manage && write != permissions.GetRevision(appId, CoreAppPermissions.ServerDatabasesManage))
                throw new UnauthorizedAccessException();
        };
    }

    private void VerifyAccess(bool manage)
    {
        if (!connection.IsCurrent)
            throw new InvalidOperationException("database.session_changed");
        if (!permissions.IsGranted(appId, CoreAppPermissions.ServerDatabasesRead)
            || manage && (!connection.IsController || !permissions.IsGranted(appId, CoreAppPermissions.ServerDatabasesManage)))
            throw new UnauthorizedAccessException();
    }
}

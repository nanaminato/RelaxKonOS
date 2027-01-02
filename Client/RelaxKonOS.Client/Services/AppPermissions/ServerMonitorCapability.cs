using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.TaskManager;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.SystemMonitor;
using CoreAppPermissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

internal sealed class ServerMonitorCapability(
    AppId appId,
    IAppPermissionManager permissions,
    ExternalServerConnection connection,
    ITaskManagerClient systemMonitor) : IServerMonitor
{
    private readonly WorkspaceRequest.Window _window = new(connection.Session);
    private long Revision => permissions.GetRevision(appId, CoreAppPermissions.ServerMetricsRead);

    public async Task<ServerMetricsResult> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var revision = Revision;
        var info = await GetPerformanceInfoAsync(cancellationToken);
        if (info.Data is null) return new ServerMetricsResult(info.Status, null);
        if (revision != Revision) return new ServerMetricsResult(AppCapabilityResult.PermissionDenied, null);
        var snapshot = await GetPerformanceSnapshotAsync(cancellationToken);
        if (revision != Revision) return new ServerMetricsResult(AppCapabilityResult.PermissionDenied, null);
        if (snapshot.Data is null) return new ServerMetricsResult(snapshot.Status, null);
        try { return new ServerMetricsResult(AppCapabilityResult.Succeeded, ToSnapshot(info.Data, snapshot.Data)); }
        catch (ArgumentException) { return new ServerMetricsResult(AppCapabilityResult.Unavailable, null); }
    }

    public Task<ServerPerformanceResult<PerformanceInfoDto>> GetPerformanceInfoAsync(CancellationToken cancellationToken = default) =>
        ReadAsync(systemMonitor.GetPerformanceInfoAsync, cancellationToken);

    public Task<ServerPerformanceResult<PerformanceRealtimeSnapshotDto>> GetPerformanceSnapshotAsync(CancellationToken cancellationToken = default) =>
        ReadAsync(systemMonitor.GetPerformanceSnapshotAsync, cancellationToken);

    public Task<ServerPerformanceResult<IReadOnlyList<PerformanceRealtimeSnapshotDto>>> GetPerformanceHistoryAsync(
        int seconds = 60, CancellationToken cancellationToken = default) =>
        ReadAsync(token => systemMonitor.GetPerformanceHistoryAsync(Math.Clamp(seconds, 1, 60), token), cancellationToken);

    public IServerPerformanceStream CreatePerformanceStream()
    {
        var revision = Revision;
        return new PerformanceStream(connection.Session, () => Readiness(revision));
    }

    private AppCapabilityResult Readiness(long revision)
    {
        if (revision != Revision || !permissions.IsGranted(appId, CoreAppPermissions.ServerMetricsRead))
            return AppCapabilityResult.PermissionDenied;
        return connection.IsCurrent && _window.Current(control: false) ? AppCapabilityResult.Succeeded : AppCapabilityResult.Unavailable;
    }

    private async Task<ServerPerformanceResult<T>> ReadAsync<T>(Func<CancellationToken, Task<T>> read,
        CancellationToken cancellationToken) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        var revision = Revision;
        var readiness = Readiness(revision);
        if (readiness != AppCapabilityResult.Succeeded) return new ServerPerformanceResult<T>(readiness, null);

        try
        {
            var data = await WorkspaceRequest.WithAccessCheckAsync(() =>
            {
                if (Readiness(revision) != AppCapabilityResult.Succeeded) throw new UnauthorizedAccessException();
            }, () => read(cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
            readiness = Readiness(revision);
            return new ServerPerformanceResult<T>(readiness, readiness == AppCapabilityResult.Succeeded ? data : null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return new ServerPerformanceResult<T>(Readiness(revision) == AppCapabilityResult.PermissionDenied
                ? AppCapabilityResult.PermissionDenied : AppCapabilityResult.Unavailable, null);
        }
    }

    public async IAsyncEnumerable<ServerMetricsResult> WatchAsync(TimeSpan? interval = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var cadence = interval ?? TimeSpan.FromSeconds(2);
        cadence = TimeSpan.FromMilliseconds(Math.Clamp(cadence.TotalMilliseconds, 1000, 60000));
        while (!cancellationToken.IsCancellationRequested)
        {
            yield return await GetSnapshotAsync(cancellationToken);
            await Task.Delay(cadence, cancellationToken);
        }
    }

    private static ServerMetricsSnapshot ToSnapshot(PerformanceInfoDto info, PerformanceRealtimeSnapshotDto snapshot)
    {
        var filesystemNames = info.Filesystems.ToDictionary(filesystem => filesystem.Id, filesystem => filesystem.Name, StringComparer.Ordinal);
        var networkNames = info.Networks.ToDictionary(network => network.Id, network => network.Name, StringComparer.Ordinal);
        return new ServerMetricsSnapshot(
            snapshot.Timestamp,
            snapshot.Cpu.TotalPercent,
            info.Cpu.LogicalProcessorCount,
            snapshot.Cpu.PerLogicalCpuPercent,
            snapshot.Memory.TotalBytes,
            snapshot.Memory.UsedBytes,
            snapshot.Memory.AvailableBytes,
            snapshot.Memory.TotalBytes == 0 ? 0 : snapshot.Memory.UsedBytes * 100d / snapshot.Memory.TotalBytes,
            snapshot.Filesystems.Select(filesystem => new ServerDiskMetric(
                filesystemNames.GetValueOrDefault(filesystem.Id, filesystem.Id), filesystem.TotalBytes, filesystem.UsedBytes,
                filesystem.AvailableBytes, filesystem.Percent)).ToArray(),
            snapshot.Networks.Select(network => new ServerNetworkMetric(
                networkNames.GetValueOrDefault(network.Id, network.Id), network.SendBytesPerSecond, network.ReceiveBytesPerSecond)).ToArray(),
            [],
            snapshot.UptimeSeconds);
    }
}

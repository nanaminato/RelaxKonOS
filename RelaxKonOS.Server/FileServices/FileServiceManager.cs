using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;

namespace RelaxKonOS.Server.FileServices;

/// <summary>Protocol-neutral orchestration. Every mutation is serialized per protocol before it reaches a host adapter.</summary>
public sealed class FileServiceManager(IFileServiceProviderResolver resolver) : IFileServiceManager
{
    internal static readonly SemaphoreSlim SmbGate = new(1, 1);
    private IFileServiceProvider? Provider => resolver.Resolve(FileServiceProtocol.Smb);
    public Task<FileServiceStatusDto> GetStatusAsync(CancellationToken ct) => Provider?.GetStatusAsync(ct) ?? Task.FromResult(UnsupportedStatus());
    public Task<FileServiceCapabilitiesDto> GetCapabilitiesAsync(CancellationToken ct) => Provider?.GetCapabilitiesAsync(ct) ?? Task.FromResult(UnsupportedCapabilities());
    public Task<Observation<FileShareItem>> ObserveSharesAsync(CancellationToken ct) => Provider?.ObserveSharesAsync(ct) ?? Task.FromResult(ShareObservations.Missing("smb", unsupported: true));
    public Task<IReadOnlyList<FileServiceUserDto>> ListUsersAsync(CancellationToken ct) => Provider?.ListUsersAsync(ct) ?? Task.FromResult<IReadOnlyList<FileServiceUserDto>>([]);
    public Task<FileServiceOperationResultDto> InstallAsync(CancellationToken ct) => Mutate(c => c.InstallSupported, p => p.InstallAsync(Guid.NewGuid(), ct), ct);
    public Task<FileServiceOperationResultDto> LifecycleAsync(SmbLifecycleAction action, Func<Task> demandAccess, CancellationToken ct) =>
        MutateAuthorized(c => c.ServiceControlSupported, demandAccess, p => p.LifecycleAsync(action, Guid.NewGuid(), ct), ct);
    public Task<FileServiceOperationResultDto> SetUserEnabledAsync(string username, bool enabled, Func<Task> demandAccess, CancellationToken ct) =>
        MutateAuthorized(c => c.SambaCredentialsSupported, demandAccess, p => p.SetUserEnabledAsync(username, enabled, Guid.NewGuid(), ct), ct);
    public Task<FileServiceOperationResultDto> SetUserPasswordAsync(string username, string password, Func<Task> demandAccess, CancellationToken ct) =>
        MutateAuthorized(c => c.SambaCredentialsSupported, demandAccess, p => p.SetUserPasswordAsync(username, password, Guid.NewGuid(), ct), ct);

    private Task<FileServiceOperationResultDto> MutateAuthorized(Func<FileServiceCapabilitiesDto, bool> allowed,
        Func<Task> demandAccess, Func<IFileServiceProvider, Task<FileServiceOperationResultDto>> action, CancellationToken ct) =>
        Mutate(allowed, async provider =>
        {
            await demandAccess();
            ct.ThrowIfCancellationRequested();
            return await action(provider);
        }, ct);

    public FileServiceConnectionInfoDto GetConnectionInfo()
    {
        var host = Environment.MachineName;
        return new FileServiceConnectionInfoDto(host, 445, $@"\\{host}\", $"smb://{host}/");
    }
    private async Task<FileServiceOperationResultDto> Mutate(Func<FileServiceCapabilitiesDto, bool> allowed, Func<IFileServiceProvider, Task<FileServiceOperationResultDto>> action, CancellationToken ct)
    {
        await SmbGate.WaitAsync(ct);
        try
        {
            if (Provider is not { } provider) return Failed();
            var capabilities = await provider.GetCapabilitiesAsync(ct);
            return capabilities.Supported && allowed(capabilities) ? await action(provider) : Failed();
        }
        finally { SmbGate.Release(); }
    }
    private static FileServiceStatusDto UnsupportedStatus() => new(FileServiceProtocol.Smb, FileServiceRuntimeState.Unsupported, null, false, false, FileServiceProblemCodes.UnsupportedPlatform);
    private static FileServiceCapabilitiesDto UnsupportedCapabilities() => new(false, false, false, false, false, false, false, false, false, false, false, FileServiceProblemCodes.UnsupportedPlatform);
    private static FileServiceOperationResultDto Failed() => new(Guid.NewGuid(), false, FileServiceProblemCodes.UnsupportedPlatform);
}

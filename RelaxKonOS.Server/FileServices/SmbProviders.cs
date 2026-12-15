using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Server.FileServices;

public sealed class LinuxSambaFileServiceProvider(ISambaPlatformAdapter platform) : IFileServiceProvider
{
    public FileServiceProtocol Protocol => FileServiceProtocol.Smb;
    public bool IsApplicable => OperatingSystem.IsLinux();
    public Task<FileServiceStatusDto> GetStatusAsync(CancellationToken ct) => platform.DetectAsync(ct);
    public async Task<FileServiceCapabilitiesDto> GetCapabilitiesAsync(CancellationToken ct)
    {
        var status = await GetStatusAsync(ct);
        // Availability of a probe is not the same thing as platform support. A transient Helper
        // failure used to make this false, which hid the install control and misleadingly showed
        // an invalid Samba configuration. Only an explicit unsupported-platform result removes
        // Linux Samba capabilities.
        var supported = status.HealthProblemCode != FileServiceProblemCodes.UnsupportedPlatform;
        return new FileServiceCapabilitiesDto(supported, supported, supported, supported, false, status.HealthProblemCode);
    }
    public Task<FileServiceOperationResultDto> InstallAsync(Guid id, CancellationToken ct) => platform.InstallAsync(id, ct);
    public Task<FileServiceOperationResultDto> LifecycleAsync(SmbLifecycleAction action, Guid id, CancellationToken ct) => platform.LifecycleAsync(action, id, ct);
    public Task<IReadOnlyList<FileShareDto>> ListSharesAsync(CancellationToken ct) => platform.ReadManagedSharesAsync(ct);
    public async Task<FileServiceOperationResultDto> CreateShareAsync(UpsertFileShareRequest request, Guid id, CancellationToken ct)
    {
        if (SmbValidators.ValidateShare(request, windows: false) is { } invalid) return new FileServiceOperationResultDto(id, false, invalid);
        var target = id.ToString("N");
        return await platform.ChangeManagedShareAsync(SmbLinuxChangeKind.Create, target, ToDto(target, request), id, ct);
    }
    public async Task<FileServiceOperationResultDto> UpdateShareAsync(string id, UpsertFileShareRequest request, Guid operationId, CancellationToken ct)
    {
        if (SmbValidators.ValidateShare(request, windows: false) is { } invalid) return new FileServiceOperationResultDto(operationId, false, invalid);
        return await platform.ChangeManagedShareAsync(SmbLinuxChangeKind.Update, id, ToDto(id, request), operationId, ct);
    }
    public Task<FileServiceOperationResultDto> DeleteShareAsync(string id, Guid operationId, CancellationToken ct) =>
        platform.ChangeManagedShareAsync(SmbLinuxChangeKind.Delete, id, null, operationId, ct);
    public Task<IReadOnlyList<FileServiceUserDto>> ListUsersAsync(CancellationToken ct) => platform.ReadUsersAsync(ct);
    public Task<FileServiceOperationResultDto> SetUserEnabledAsync(string username, bool enabled, Guid id, CancellationToken ct) => !SmbValidators.IsValidUsername(username)
        ? Task.FromResult(new FileServiceOperationResultDto(id, false, FileServiceProblemCodes.SystemAccountNotFound)) : platform.SetUserAsync(username, enabled, null, id, ct);
    public Task<FileServiceOperationResultDto> SetUserPasswordAsync(string username, string password, Guid id, CancellationToken ct) => !SmbValidators.IsValidUsername(username) || !SmbValidators.IsValidPassword(password)
        ? Task.FromResult(new FileServiceOperationResultDto(id, false, FileServiceProblemCodes.SystemAccountNotFound)) : platform.SetUserAsync(username, true, password, id, ct);
    private static FileShareDto ToDto(string id, UpsertFileShareRequest request) => new(id, request.Name, Path.GetFullPath(request.Path), request.Description, request.ReadOnly,
        request.Enabled, request.GuestAllowed, request.Permissions, true);
}

public sealed class WindowsSmbFileServiceProvider(IWindowsSmbPlatformAdapter platform, IWindowsSmbOwnershipLedger ledger) : IFileServiceProvider
{
    public FileServiceProtocol Protocol => FileServiceProtocol.Smb;
    public bool IsApplicable => OperatingSystem.IsWindows();
    public Task<FileServiceStatusDto> GetStatusAsync(CancellationToken ct) => platform.DetectAsync(ct);
    public async Task<FileServiceCapabilitiesDto> GetCapabilitiesAsync(CancellationToken ct)
    {
        var status = await GetStatusAsync(ct);
        return new FileServiceCapabilitiesDto(status.State != FileServiceRuntimeState.Unsupported, WindowsPlatformInfo.IsWindowsServer(), false, true, true, status.HealthProblemCode);
    }
    public Task<FileServiceOperationResultDto> InstallAsync(Guid id, CancellationToken ct) => WindowsPlatformInfo.IsWindowsServer()
        ? platform.InstallAsync(id, ct)
        : Task.FromResult(new FileServiceOperationResultDto(id, false, FileServiceProblemCodes.WindowsServerRequired));
    public Task<FileServiceOperationResultDto> LifecycleAsync(SmbLifecycleAction action, Guid id, CancellationToken ct) => platform.LifecycleAsync(action, id, ct);
    private async Task<IReadOnlyList<FileShareDto>> ReadCompleteSharesAsync(CancellationToken ct)
    {
        var inventory = await platform.ObserveSharesAsync(ct);
        if (!inventory.Complete) throw new FileServiceReadException(FileServiceProblemCodes.DetectionFailed);
        return inventory.Items.Select(item => item.Share).ToArray();
    }

    public async Task<IReadOnlyList<FileShareDto>> ListSharesAsync(CancellationToken ct)
    {
        var shares = await ReadCompleteSharesAsync(ct);
        var owned = await ledger.ListAsync(ct);
        return shares.Select(share => owned.TryGetValue(share.Id, out var snapshot)
            ? share with { Managed = true, Drifted = !string.Equals(snapshot.PathHash, WindowsSmbOwnershipLedger.PathHash(share.Path), StringComparison.Ordinal)
                || !string.Equals(snapshot.SnapshotHash, SnapshotHash(share), StringComparison.Ordinal) }
            : share with { Managed = false }).ToArray();
    }
    public async Task<FileServiceOperationResultDto> CreateShareAsync(UpsertFileShareRequest request, Guid id, CancellationToken ct)
    {
        if (SmbValidators.ValidateShare(request, windows: true) is { } invalid) return new FileServiceOperationResultDto(id, false, invalid);
        var actual = await ReadCompleteSharesAsync(ct);
        if (actual.Any(s => string.Equals(s.Name, request.Name, StringComparison.OrdinalIgnoreCase))) return new FileServiceOperationResultDto(id, false, FileServiceProblemCodes.ShareConflict);
        // Windows NetShare APIs use the share name as their immutable system resource key.
        // The ledger may never synthesize a second identifier that cannot be re-read from API state.
        var share = ToDto(request.Name, request);
        var applied = await platform.ApplyShareAsync(share, null, id, ct);
        if (applied.Succeeded && (await ReadCompleteSharesAsync(ct)).FirstOrDefault(item => item.Id == share.Id) is { } createdShare)
            await ledger.UpsertAsync(new WindowsSmbOwnershipRecord(createdShare.Id, createdShare.Name, WindowsSmbOwnershipLedger.PathHash(createdShare.Path), SnapshotHash(createdShare), false), ct);
        return applied;
    }
    public async Task<FileServiceOperationResultDto> UpdateShareAsync(string id, UpsertFileShareRequest request, Guid operationId, CancellationToken ct)
    {
        if (SmbValidators.ValidateShare(request, windows: true) is { } invalid) return new FileServiceOperationResultDto(operationId, false, invalid);
        var record = await ledger.GetAsync(id, ct);
        var actual = (await ReadCompleteSharesAsync(ct)).FirstOrDefault(s => s.Id == id);
        if (record is null || actual is null || !string.Equals(record.PathHash, WindowsSmbOwnershipLedger.PathHash(actual.Path), StringComparison.Ordinal)
            || !string.Equals(record.SnapshotHash, SnapshotHash(actual), StringComparison.Ordinal))
            return new FileServiceOperationResultDto(operationId, false, FileServiceProblemCodes.ReconciliationRequired);
        if (request.Name != actual.Name || request.Path != actual.Path)
            return new FileServiceOperationResultDto(operationId, false, FileServiceProblemCodes.ConfigurationInvalid);
        var replacement = ToDto(id, request);
        var applied = await platform.ApplyShareAsync(replacement, record.SnapshotHash, operationId, ct);
        if (applied.Succeeded && (await ReadCompleteSharesAsync(ct)).FirstOrDefault(item => item.Id == replacement.Id) is { } updatedShare)
            await ledger.UpsertAsync(new WindowsSmbOwnershipRecord(updatedShare.Id, updatedShare.Name, WindowsSmbOwnershipLedger.PathHash(updatedShare.Path), SnapshotHash(updatedShare), false), ct);
        return applied;
    }
    public async Task<FileServiceOperationResultDto> DeleteShareAsync(string id, Guid operationId, CancellationToken ct)
    {
        var record = await ledger.GetAsync(id, ct);
        if (record is null) return new FileServiceOperationResultDto(operationId, false, FileServiceProblemCodes.ConfigurationUnmanaged);
        var actual = (await ReadCompleteSharesAsync(ct)).FirstOrDefault(s => s.Id == id);
        if (actual is null || !string.Equals(record.PathHash, WindowsSmbOwnershipLedger.PathHash(actual.Path), StringComparison.Ordinal)
            || !string.Equals(record.SnapshotHash, SnapshotHash(actual), StringComparison.Ordinal)) return new FileServiceOperationResultDto(operationId, false, FileServiceProblemCodes.ReconciliationRequired);
        var deleted = await platform.RemoveShareAsync(id, record.SnapshotHash, operationId, ct);
        if (deleted.Succeeded) await ledger.RemoveAsync(id, ct);
        return deleted;
    }
    public Task<IReadOnlyList<FileServiceUserDto>> ListUsersAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<FileServiceUserDto>>([]);
    public Task<FileServiceOperationResultDto> SetUserEnabledAsync(string username, bool enabled, Guid id, CancellationToken ct) => Task.FromResult(new FileServiceOperationResultDto(id, false, FileServiceProblemCodes.WindowsApiUnavailable));
    public Task<FileServiceOperationResultDto> SetUserPasswordAsync(string username, string password, Guid id, CancellationToken ct) => Task.FromResult(new FileServiceOperationResultDto(id, false, FileServiceProblemCodes.WindowsApiUnavailable));
    private static FileShareDto ToDto(string id, UpsertFileShareRequest request) => new(id, request.Name, Path.GetFullPath(request.Path), request.Description, request.ReadOnly, request.Enabled, request.GuestAllowed, request.Permissions, true);
    // Only the digest is ever persisted or sent to the Helper: the Helper re-reads the live share,
    // hashes it with the same field order, and compares digests.
    private static string SnapshotHash(FileShareDto share) => WindowsSmbOwnershipLedger.SnapshotHash(Snapshot(share));
    private static string Snapshot(FileShareDto share) => $"{share.Name}\n{share.Path}\n{share.ReadOnly}\n{share.Enabled}\n{share.GuestAllowed}\n{string.Join(',', share.Permissions.OrderBy(permission => permission.Principal, StringComparer.Ordinal).ThenBy(permission => permission.Access).Select(permission => permission.Principal + ':' + permission.Access))}";
}

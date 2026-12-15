using RelaxKonOS.Protocol.Common;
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
        return new FileServiceCapabilitiesDto(
            Supported: supported,
            InstallSupported: supported,
            SambaCredentialsSupported: supported,
            WindowsShareSecuritySupported: false,
            NativeSharesSupported: supported,
            ShareCreationSupported: false,
            ConfigurationValidationSupported: supported,
            SharePermissionReadSupported: supported,
            SharePermissionChangeSupported: false,
            ShareRemovalSupported: false,
            ServiceControlSupported: supported,
            ProblemCode: status.HealthProblemCode);
    }
    public Task<FileServiceOperationResultDto> InstallAsync(Guid id, CancellationToken ct) => platform.InstallAsync(id, ct);
    public Task<FileServiceOperationResultDto> LifecycleAsync(SmbLifecycleAction action, Guid id, CancellationToken ct) => platform.LifecycleAsync(action, id, ct);
    public Task<Observation<FileShareItem>> ObserveSharesAsync(CancellationToken ct) => platform.ObserveSharesAsync(ct);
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
        var supported = status.State != FileServiceRuntimeState.Unsupported;
        return new FileServiceCapabilitiesDto(
            Supported: supported,
            InstallSupported: WindowsPlatformInfo.IsWindowsServer(),
            SambaCredentialsSupported: false,
            WindowsShareSecuritySupported: supported,
            NativeSharesSupported: supported,
            ShareCreationSupported: supported,
            ConfigurationValidationSupported: supported,
            SharePermissionReadSupported: supported,
            SharePermissionChangeSupported: supported,
            ShareRemovalSupported: false,
            ServiceControlSupported: supported,
            ProblemCode: status.HealthProblemCode);
    }
    public Task<FileServiceOperationResultDto> InstallAsync(Guid id, CancellationToken ct) => WindowsPlatformInfo.IsWindowsServer()
        ? platform.InstallAsync(id, ct)
        : Task.FromResult(new FileServiceOperationResultDto(id, false, FileServiceProblemCodes.WindowsServerRequired));
    public Task<FileServiceOperationResultDto> LifecycleAsync(SmbLifecycleAction action, Guid id, CancellationToken ct) => platform.LifecycleAsync(action, id, ct);
    private async Task<IReadOnlyList<SmbWindowsItem>> ReadCompleteSharesAsync(CancellationToken ct)
    {
        var inventory = await platform.ObserveSharesAsync(ct);
        if (!inventory.Complete) throw new FileServiceReadException(FileServiceProblemCodes.DetectionFailed);
        return inventory.Items;
    }

    public async Task<Observation<FileShareItem>> ObserveSharesAsync(CancellationToken ct)
    {
        const string native = "windows.netshare";
        const string ownership = "windows.ownership";
        SmbWindowsInventory inventory;
        try { inventory = await platform.ObserveSharesAsync(ct); }
        catch (FileServiceReadException) { return ShareObservations.Missing(native); }
        if (!inventory.Complete && inventory.Items.Count == 0) return ShareObservations.Missing(native);

        var issues = new List<ObservationIssue>();
        if (!inventory.Complete) issues.Add(new(native, "enumeration_incomplete", true));
        if (inventory.Items.Any(x => x.Dacl == SmbDaclState.Unreadable))
            issues.Add(new(native, "descriptor_unreadable", true));
        IReadOnlyDictionary<string, WindowsSmbOwnershipRecord>? owned = null;
        try { owned = await ledger.ListAsync(ct); }
        catch (Exception e) when (e is FileServiceReadException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException
            or InvalidOperationException or InvalidCastException) { ct.ThrowIfCancellationRequested(); }

        ct.ThrowIfCancellationRequested();
        var sources = new List<ObservationSource> { new(native, ObservationSourceStatus.Succeeded, issues) };
        if (owned is null)
            sources.Add(new(ownership, ObservationSourceStatus.Failed, [new(ownership, "ledger_unavailable", true)]));
        else
        {
            var ids = inventory.Items.Select(x => x.Share.Id).ToHashSet(StringComparer.Ordinal);
            var orphan = inventory.Complete && owned.Values.Any(x => !x.Name.EndsWith('$') && !ids.Contains(x.Id));
            sources.Add(new(ownership, ObservationSourceStatus.Succeeded,
                orphan ? [new(ownership, "unmatched_record", true)] : []));
        }
        var summary = ObservationSummary.Create(DateTimeOffset.UtcNow, sources);
        return new(summary, inventory.Items.Select(item =>
        {
            var record = owned?.GetValueOrDefault(item.Share.Id);
            var evidence = owned is null ? ShareOwnershipEvidence.Unknown :
                record is null ? ShareOwnershipEvidence.NoRecord :
                record.ReconciliationRequired || record.PendingOperation != null ? ShareOwnershipEvidence.Pending :
                record.HasCreationReceipt ? ShareOwnershipEvidence.Recorded : ShareOwnershipEvidence.Unknown;
            var share = item.Share with { Managed = record?.HasCreationReceipt == true,
                Drifted = record is not null && !Matches(record, item) };
            return ShareObservations.Item(native, share, evidence, item.Fingerprint(),
                item.Dacl != SmbDaclState.Unreadable, summary.Outcome == ObservationOutcome.Complete) with
            {
                ShareAcl = item.Dacl == SmbDaclState.Unreadable ? null :
                    new(item.Dacl switch
                    {
                        SmbDaclState.Absent => ShareAclKind.Absent,
                        SmbDaclState.Empty => ShareAclKind.Empty,
                        _ => ShareAclKind.Present
                    }, item.HasDeny, item.HasInherited)
            };
        }).ToArray());
    }

    private static bool Matches(WindowsSmbOwnershipRecord record, SmbWindowsItem item) =>
        record.HasCreationReceipt && !record.ReconciliationRequired && record.PendingOperation == null && record.Id == item.Share.Id && record.Name == item.Share.Name &&
        record.PathHash == WindowsSmbOwnershipLedger.PathHash(item.Share.Path) &&
        item.Fingerprint() is { } digest && record.SnapshotHash == digest;

    private async Task<FileServiceOperationResultDto> WriteAsync(FileShareDto target, string? expected,
        Guid operationId)
    {
        // The reservation survives client cancellation and every ambiguous native outcome.
        try
        {
            var result = await platform.ApplyShareAsync(target, expected, operationId, CancellationToken.None);
            if (result.Operation.Succeeded && result.Operation.OperationId == operationId)
            {
                var readback = (await ReadCompleteSharesAsync(CancellationToken.None)).SingleOrDefault(x => x.Share.Id == target.Id);
                if (readback?.Fingerprint() is { } digest && digest == result.Fingerprint &&
                    readback.Share.Path == target.Path && readback.Share.Name == target.Name &&
                    await ledger.TryCompleteAsync(target.Name, operationId, digest, CancellationToken.None))
                    return result.Operation;
            }
        }
        catch (Exception e) when (e is FileServiceReadException or Microsoft.Data.Sqlite.SqliteException or IOException
            or UnauthorizedAccessException or InvalidOperationException or TimeoutException or OperationCanceledException)
        {
            return new(operationId, false, FileServiceProblemCodes.ReconciliationRequired);
        }
        return new(operationId, false, FileServiceProblemCodes.ReconciliationRequired);
    }

    public async Task<FileServiceOperationResultDto> CreateShareAsync(UpsertFileShareRequest request, Guid id, CancellationToken ct)
    {
        if (SmbValidators.ValidateShare(request, windows: true) is { } invalid) return new FileServiceOperationResultDto(id, false, invalid);
        var actual = await ReadCompleteSharesAsync(ct);
        if (actual.Any(s => string.Equals(s.Share.Name, request.Name, StringComparison.OrdinalIgnoreCase))) return new FileServiceOperationResultDto(id, false, FileServiceProblemCodes.ShareConflict);
        // Windows NetShare APIs use the share name as their immutable system resource key.
        // The ledger may never synthesize a second identifier that cannot be re-read from API state.
        var share = ToDto(request.Name, request);
        if ((await ledger.ListAsync(ct)).Values.Any(x => string.Equals(x.Name, share.Name, StringComparison.OrdinalIgnoreCase)))
            return new(id, false, FileServiceProblemCodes.ReconciliationRequired);
        if (!await ledger.TryReserveCreationAsync(share.Name, WindowsSmbOwnershipLedger.PathHash(share.Path), id, ct))
            return new(id, false, FileServiceProblemCodes.ReconciliationRequired);
        return await WriteAsync(share, null, id);
    }
    public async Task<FileServiceOperationResultDto> UpdateShareAsync(string id, UpsertFileShareRequest request, Guid operationId, CancellationToken ct)
    {
        if (SmbValidators.ValidateShare(request, windows: true) is { } invalid) return new FileServiceOperationResultDto(operationId, false, invalid);
        var record = await ledger.GetAsync(id, ct);
        var actual = (await ReadCompleteSharesAsync(ct)).SingleOrDefault(s => s.Share.Id == id);
        if (record is null || actual is null || !Matches(record, actual))
            return new(operationId, false, FileServiceProblemCodes.ReconciliationRequired);
        if (request.Name != actual.Share.Name || request.Path != actual.Share.Path ||
            (request.Description ?? "") != (actual.Share.Description ?? ""))
            return new(operationId, false, FileServiceProblemCodes.ConfigurationInvalid);
        var replacement = ToDto(id, request);
        if (!await ledger.TryBeginChangeAsync(record, operationId, ct))
            return new(operationId, false, FileServiceProblemCodes.ReconciliationRequired);
        return await WriteAsync(replacement, record.SnapshotHash, operationId);
    }
    public Task<FileServiceOperationResultDto> DeleteShareAsync(string id, Guid operationId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // An identical same-name replacement cannot be distinguished by a snapshot.
        return Task.FromResult(new FileServiceOperationResultDto(operationId, false, FileServiceProblemCodes.ReconciliationRequired));
    }
    public Task<IReadOnlyList<FileServiceUserDto>> ListUsersAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<FileServiceUserDto>>([]);
    public Task<FileServiceOperationResultDto> SetUserEnabledAsync(string username, bool enabled, Guid id, CancellationToken ct) => Task.FromResult(new FileServiceOperationResultDto(id, false, FileServiceProblemCodes.WindowsApiUnavailable));
    public Task<FileServiceOperationResultDto> SetUserPasswordAsync(string username, string password, Guid id, CancellationToken ct) => Task.FromResult(new FileServiceOperationResultDto(id, false, FileServiceProblemCodes.WindowsApiUnavailable));
    private static FileShareDto ToDto(string id, UpsertFileShareRequest request) => new(id, request.Name, Path.GetFullPath(request.Path), request.Description, request.ReadOnly, request.Enabled, request.GuestAllowed, request.Permissions, true);

}

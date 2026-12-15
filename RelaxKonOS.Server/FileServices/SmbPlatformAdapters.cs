using RelaxKonOS.Protocol.Common;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Server.FileServices;

public interface ISambaPlatformAdapter
{
    Task<FileServiceStatusDto> DetectAsync(CancellationToken ct);
    Task<FileServiceOperationResultDto> InstallAsync(Guid id, CancellationToken ct);
    Task<FileServiceOperationResultDto> LifecycleAsync(SmbLifecycleAction action, Guid id, CancellationToken ct);
    Task<Observation<FileShareItem>> ObserveSharesAsync(CancellationToken ct);
    Task<IReadOnlyList<FileShareDto>> ReadManagedSharesAsync(CancellationToken ct);
    Task<IReadOnlyList<FileServiceUserDto>> ReadUsersAsync(CancellationToken ct);
    Task<FileServiceOperationResultDto> ChangeManagedShareAsync(SmbLinuxChangeKind kind, string id, FileShareDto? replacement, Guid operationId, CancellationToken ct);
    Task<FileServiceOperationResultDto> SetUserAsync(string username, bool enabled, string? password, Guid id, CancellationToken ct);
}

public sealed record WindowsShareWrite(FileServiceOperationResultDto Operation, string? Fingerprint);

public interface IWindowsSmbPlatformAdapter
{
    Task<FileServiceStatusDto> DetectAsync(CancellationToken ct);
    Task<FileServiceOperationResultDto> InstallAsync(Guid id, CancellationToken ct);
    Task<FileServiceOperationResultDto> LifecycleAsync(SmbLifecycleAction action, Guid id, CancellationToken ct);
    Task<SmbWindowsInventory> ObserveSharesAsync(CancellationToken ct);
    Task<SmbWindowsCreationEvidence?> PreviewCreationAsync(FileShareDto share, CancellationToken ct);
    Task<WindowsShareWrite> CreateShareAsync(FileShareDto share, SmbWindowsCreationEvidence evidence, Guid id, CancellationToken ct);
}

public sealed class LinuxSambaPlatformAdapter(IPrivilegedSmbOperations helper) : ISambaPlatformAdapter
{
    public async Task<FileServiceStatusDto> DetectAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux()) return Unsupported();
        var result = await helper.DetectAsync(Guid.NewGuid(), ct);
        if (!result.Success) return DetectionFailure(result);
        return DecodeStatus(result) ?? new FileServiceStatusDto(FileServiceProtocol.Smb, FileServiceRuntimeState.NotInstalled, null, false, false, FileServiceProblemCodes.NotInstalled);
    }
    public async Task<FileServiceOperationResultDto> InstallAsync(Guid id, CancellationToken ct)
    {
        var result = await helper.InstallAsync(id, ct);
        return new FileServiceOperationResultDto(id, result.Success, result.Success ? null : result.ProblemCode switch
        {
            PrivilegedProblemCode.UnsupportedOperation => FileServiceProblemCodes.UnsupportedPlatform,
            PrivilegedProblemCode.HelperUnavailable => FileServiceProblemCodes.HelperUnavailable,
            _ => FileServiceProblemCodes.InstallationFailed,
        });
    }
    public async Task<FileServiceOperationResultDto> LifecycleAsync(SmbLifecycleAction action, Guid id, CancellationToken ct) => Result(id,
        await helper.ServiceAsync(action switch { SmbLifecycleAction.Start => SmbServiceAction.Start, SmbLifecycleAction.Stop => SmbServiceAction.Stop, _ => SmbServiceAction.Restart }, id, ct));
    public async Task<Observation<FileShareItem>> ObserveSharesAsync(CancellationToken ct)
    {
        var result = await helper.ObserveLinuxSharesAsync(Guid.NewGuid(), ct);
        if (result.Success)
        {
            try
            {
                var observation = Decode<Observation<FileShareItem>>(result);
                if (observation != null) return observation;
            }
            catch (FormatException) { }
        }
        return ShareObservations.Missing("samba.disk");
    }

    public async Task<IReadOnlyList<FileShareDto>> ReadManagedSharesAsync(CancellationToken ct)
    {
        var result = await helper.ReadManagedConfigurationAsync(Guid.NewGuid(), ct);
        return ReadCollection<FileShareDto>(result);
    }
    public async Task<IReadOnlyList<FileServiceUserDto>> ReadUsersAsync(CancellationToken ct)
    {
        var result = await helper.ReadUsersAsync(Guid.NewGuid(), ct);
        return ReadCollection<FileServiceUserDto>(result);
    }
    public async Task<FileServiceOperationResultDto> ChangeManagedShareAsync(SmbLinuxChangeKind kind, string id, FileShareDto? replacement, Guid operationId, CancellationToken ct)
    {
        var current = await ReadManagedSharesAsync(ct);
        if (!SmbLinuxShareChange.ValidBaseline(current) || replacement is { Managed: false } or { Drifted: true })
            return new(operationId, false, FileServiceProblemCodes.ReconciliationRequired);
        var exists = current.Any(s => s.Id == id);
        if (kind != SmbLinuxChangeKind.Create && !exists)
            return new(operationId, false, FileServiceProblemCodes.ConfigurationUnmanaged);
        if (kind == SmbLinuxChangeKind.Create && exists || replacement != null
            && current.Any(s => s.Id != id && string.Equals(s.Name, replacement.Name, StringComparison.OrdinalIgnoreCase)))
            return new(operationId, false, FileServiceProblemCodes.ShareConflict);
        var change = new SmbLinuxShareChange(kind, id, SmbLinuxShareChange.Revision(current),
            replacement == null ? null : SmbLinuxShareChange.ToRequest(replacement));
        if (!change.IsValid()) return new(operationId, false, FileServiceProblemCodes.ConfigurationInvalid);
        ct.ThrowIfCancellationRequested();
        var result = await helper.ChangeLinuxShareAsync(change, operationId, ct);
        if (!result.Success) return Result(operationId, result);
        try
        {
            var receipt = Decode<SmbLinuxWriteReceipt>(result);
            if (receipt != null && receipt.OperationId == operationId && operationId != Guid.Empty)
                return new(operationId, true, ConfigurationOnly: receipt.ConfigurationOnly);
        }
        catch (FormatException) { }
        return new(operationId, false, FileServiceProblemCodes.ReconciliationRequired);
    }
    public async Task<FileServiceOperationResultDto> SetUserAsync(string username, bool enabled, string? password, Guid id, CancellationToken ct) => CredentialResult(id, password is null
        ? await helper.SetUserEnabledAsync(username, enabled, id, ct) : await helper.SetUserPasswordAsync(username, password, id, ct));
    private static FileServiceStatusDto Unsupported() => new(FileServiceProtocol.Smb, FileServiceRuntimeState.Unsupported, null, false, false, FileServiceProblemCodes.UnsupportedPlatform);
    /// <summary>
    /// A failed probe cannot establish either Samba's installation state or that its configuration
    /// is invalid. Keep those diagnoses separate so the client does not hide install support as if
    /// the Linux platform itself were unsupported.
    /// </summary>
    internal static FileServiceStatusDto DetectionFailure(PrivilegedOperationResult result) => result.ProblemCode switch
    {
        PrivilegedProblemCode.UnsupportedOperation => Unsupported(),
        PrivilegedProblemCode.HelperUnavailable or PrivilegedProblemCode.AccessDenied or PrivilegedProblemCode.TimedOut
            => new FileServiceStatusDto(FileServiceProtocol.Smb, FileServiceRuntimeState.Unavailable, null, false, false, FileServiceProblemCodes.HelperUnavailable),
        _ => new FileServiceStatusDto(FileServiceProtocol.Smb, FileServiceRuntimeState.Unavailable, null, false, false, FileServiceProblemCodes.DetectionFailed),
    };
    internal static FileServiceOperationResultDto Result(Guid id, PrivilegedOperationResult result) => new(id, result.Success, result.Success ? null : Problem(result));
    internal static FileServiceOperationResultDto CredentialResult(Guid id, PrivilegedOperationResult result) => new(id, result.Success, result.Success ? null : result.ProblemCode switch
    {
        PrivilegedProblemCode.InvalidRequest => FileServiceProblemCodes.SystemAccountNotFound,
        PrivilegedProblemCode.NotFound => FileServiceProblemCodes.NotInstalled,
        PrivilegedProblemCode.HelperUnavailable => FileServiceProblemCodes.HelperUnavailable,
        _ => FileServiceProblemCodes.CredentialUpdateFailed,
    });
    internal static string Problem(PrivilegedOperationResult result)
    {
        // Helper errors are fixed, non-secret classifications. Preserve the product-level
        // distinction between a managed-config ownership refusal and a configuration failure.
        if (result.Error?.Contains("not safely managed", StringComparison.OrdinalIgnoreCase) == true
            || result.Error?.Contains("externally modified", StringComparison.OrdinalIgnoreCase) == true)
            return FileServiceProblemCodes.ConfigurationUnmanaged;
        if (result.Error?.Contains("validation failed", StringComparison.OrdinalIgnoreCase) == true
            || result.Error?.Contains("configuration invalid", StringComparison.OrdinalIgnoreCase) == true)
            return FileServiceProblemCodes.ConfigurationInvalid;
        if (result.Error?.Contains("port conflict", StringComparison.OrdinalIgnoreCase) == true)
            return FileServiceProblemCodes.PortInUse;
        if (result.Error?.Contains("port unavailable", StringComparison.OrdinalIgnoreCase) == true)
            return FileServiceProblemCodes.PortUnavailable;
        if (result.Error?.Contains("service health", StringComparison.OrdinalIgnoreCase) == true)
            return FileServiceProblemCodes.ServiceFailed;
        // A Windows share mutation that reaches the host and then fails is an API/host failure, not an
        // invalid request: the Helper validated the payload first. Without this, every such failure
        // (apply, post-apply health check, rollback) surfaced as "invalid share configuration or path".
        if (result.ProblemCode == PrivilegedProblemCode.InternalError
            && result.Error?.StartsWith("Windows SMB share", StringComparison.OrdinalIgnoreCase) == true)
            return FileServiceProblemCodes.WindowsApiUnavailable;
        return result.ProblemCode switch
        {
            PrivilegedProblemCode.HelperUnavailable => FileServiceProblemCodes.HelperUnavailable,
            PrivilegedProblemCode.NotFound => FileServiceProblemCodes.NotInstalled,
            PrivilegedProblemCode.Conflict => FileServiceProblemCodes.ReconciliationRequired,
            _ => FileServiceProblemCodes.ConfigurationInvalid,
        };
    }
    internal static IReadOnlyList<T> ReadCollection<T>(PrivilegedOperationResult result)
    {
        if (!result.Success) throw new FileServiceReadException(Problem(result));
        try
        {
            return Decode<List<T>>(result) ?? throw new FileServiceReadException(FileServiceProblemCodes.DetectionFailed);
        }
        catch (FormatException) { throw new FileServiceReadException(FileServiceProblemCodes.DetectionFailed); }
    }
    internal static T? Decode<T>(PrivilegedOperationResult result)
    {
        try { return result.OutputBase64 is null ? default : JsonSerializer.Deserialize<T>(Convert.FromBase64String(result.OutputBase64)); }
        catch (JsonException) { return default; }
    }
    internal static FileServiceStatusDto? DecodeStatus(PrivilegedOperationResult result) => Decode<FileServiceStatusDto>(result);
}

/// <summary>Windows requests go through the authenticated LocalSystem pipe. No PowerShell or command execution exists here.</summary>
public sealed class WindowsSmbPlatformAdapter(IPrivilegedSmbOperations helper) : IWindowsSmbPlatformAdapter
{
    public async Task<FileServiceStatusDto> DetectAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return new FileServiceStatusDto(FileServiceProtocol.Smb, FileServiceRuntimeState.Unsupported, null, false, false, FileServiceProblemCodes.UnsupportedPlatform);
        var result = await helper.DetectAsync(Guid.NewGuid(), ct);
        return result.Success ? LinuxSambaPlatformAdapter.DecodeStatus(result) ?? new FileServiceStatusDto(FileServiceProtocol.Smb, FileServiceRuntimeState.Unavailable, null, false, false, FileServiceProblemCodes.WindowsApiUnavailable)
            : new FileServiceStatusDto(FileServiceProtocol.Smb, FileServiceRuntimeState.Unavailable, null, false, false, result.ProblemCode == PrivilegedProblemCode.HelperUnavailable ? FileServiceProblemCodes.HelperUnavailable : FileServiceProblemCodes.WindowsApiUnavailable);
    }
    public async Task<FileServiceOperationResultDto> InstallAsync(Guid id, CancellationToken ct)
    {
        var result = await helper.InstallAsync(id, ct);
        return new FileServiceOperationResultDto(id, result.Success, result.Success ? null : result.ProblemCode switch
        {
            PrivilegedProblemCode.UnsupportedOperation => FileServiceProblemCodes.WindowsServerRequired,
            PrivilegedProblemCode.HelperUnavailable => FileServiceProblemCodes.HelperUnavailable,
            PrivilegedProblemCode.RestartRequired => FileServiceProblemCodes.RestartRequired,
            _ => FileServiceProblemCodes.InstallationFailed,
        });
    }
    public async Task<FileServiceOperationResultDto> LifecycleAsync(SmbLifecycleAction action, Guid id, CancellationToken ct) => LinuxSambaPlatformAdapter.Result(id,
        await helper.ServiceAsync(action switch { SmbLifecycleAction.Start => SmbServiceAction.Start, SmbLifecycleAction.Stop => SmbServiceAction.Stop, _ => SmbServiceAction.Restart }, id, ct));
    public async Task<SmbWindowsInventory> ObserveSharesAsync(CancellationToken ct)
    {
        var result = await helper.ObserveWindowsSharesAsync(Guid.NewGuid(), ct);
        if (!result.Success) throw new FileServiceReadException(LinuxSambaPlatformAdapter.Problem(result));
        try
        {
            var inventory = LinuxSambaPlatformAdapter.Decode<SmbWindowsInventory>(result);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (inventory?.Items is { Count: <= 8192 } items && items.All(item =>
                item?.Share is { Permissions: not null } share && !string.IsNullOrWhiteSpace(share.Name)
                && share.Name == share.Id && !share.Name.EndsWith('$') && names.Add(share.Name)
                && !string.IsNullOrWhiteSpace(share.Path) && Enum.IsDefined(item.Dacl)
                && (!item.PermissionProjectionLossless || item is { Dacl: SmbDaclState.Present, HasDeny: false, HasInherited: false }
                    && !share.GuestAllowed && share.Permissions.Count is > 0 and <= 128
                    && share.Permissions.All(p => p is not null && !string.IsNullOrEmpty(p.Principal) && Enum.IsDefined(p.Access))
                    && share.Permissions.Select(p => p.Principal).Distinct(StringComparer.Ordinal).Count() == share.Permissions.Count)
                && (item.Dacl == SmbDaclState.Unreadable || item.DescriptorHash is { Length: 64 } hash && hash.All(Uri.IsHexDigit))))
                return inventory;
        }
        catch (FormatException) { }
        throw new FileServiceReadException(FileServiceProblemCodes.DetectionFailed);
    }
    private static SmbManagedShareRequest Creation(FileShareDto share) =>
        new(share.Id, share.Name, share.Path, share.Description, share.ReadOnly, share.Enabled, share.GuestAllowed,
            share.Permissions.Select(p => new SmbSharePermissionRequest(p.Principal, p.Access.ToString())).ToArray());

    public async Task<SmbWindowsCreationEvidence?> PreviewCreationAsync(FileShareDto share, CancellationToken ct)
    {
        var result = await helper.PreviewWindowsCreationAsync(Creation(share), Guid.NewGuid(), ct);
        if (!result.Success) return null;
        try
        {
            var evidence = LinuxSambaPlatformAdapter.Decode<SmbWindowsCreationEvidence>(result);
            return evidence?.IsValid() == true ? evidence : null;
        }
        catch (FormatException) { return null; }
    }

    public async Task<WindowsShareWrite> CreateShareAsync(FileShareDto share, SmbWindowsCreationEvidence evidence, Guid id, CancellationToken ct)
    {
        if (!evidence.IsValid() || id == Guid.Empty) return new(new(id, false, FileServiceProblemCodes.ConfigurationInvalid), null);
        var result = await helper.CreateWindowsShareAsync(Creation(share), evidence, id, ct);
        if (!result.Success) return new(LinuxSambaPlatformAdapter.Result(id, result), null);
        try
        {
            var receipt = LinuxSambaPlatformAdapter.Decode<SmbWindowsWriteReceipt>(result);
            if (receipt?.OperationId == id && receipt.Evidence == evidence)
                return new(new(id, true), evidence.Fingerprint);
        }
        catch (FormatException) { }
        return new(new(id, false, FileServiceProblemCodes.ReconciliationRequired), null);
    }
}

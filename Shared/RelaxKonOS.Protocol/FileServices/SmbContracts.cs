using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.FileServices;

public sealed record FileServiceStatusDto(
    [property: JsonPropertyName("protocol")] FileServiceProtocol Protocol,
    [property: JsonPropertyName("state")] FileServiceRuntimeState State,
    [property: JsonPropertyName("version")] string? Version,
    [property: JsonPropertyName("serviceActive")] bool ServiceActive,
    [property: JsonPropertyName("port445Listening")] bool Port445Listening,
    [property: JsonPropertyName("healthProblemCode")] string? HealthProblemCode = null);

public sealed record FileServiceCapabilitiesDto(
    [property: JsonRequired, JsonPropertyName("supported")] bool Supported,
    [property: JsonRequired, JsonPropertyName("installSupported")] bool InstallSupported,
    [property: JsonRequired, JsonPropertyName("sambaCredentialsSupported")] bool SambaCredentialsSupported,
    [property: JsonRequired, JsonPropertyName("windowsShareSecuritySupported")] bool WindowsShareSecuritySupported,
    [property: JsonRequired, JsonPropertyName("nativeSharesSupported")] bool NativeSharesSupported,
    [property: JsonRequired, JsonPropertyName("shareCreationSupported")] bool ShareCreationSupported,
    [property: JsonRequired, JsonPropertyName("configurationValidationSupported")] bool ConfigurationValidationSupported,
    [property: JsonRequired, JsonPropertyName("sharePermissionReadSupported")] bool SharePermissionReadSupported,
    [property: JsonRequired, JsonPropertyName("sharePermissionChangeSupported")] bool SharePermissionChangeSupported,
    [property: JsonRequired, JsonPropertyName("shareRemovalSupported")] bool ShareRemovalSupported,
    [property: JsonRequired, JsonPropertyName("serviceControlSupported")] bool ServiceControlSupported,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never), JsonPropertyName("problemCode")] string? ProblemCode);

public sealed record FileSharePermissionDto(
    [property: JsonPropertyName("principal")] string Principal,
    [property: JsonPropertyName("access")] FileShareAccess Access);

public sealed record SambaDiskFlags(bool? ReadOnly, bool? Available, bool? GuestAllowed);

public sealed record FileShareDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("readOnly")] bool ReadOnly,
    [property: JsonPropertyName("enabled")] bool Enabled,
    [property: JsonPropertyName("guestAllowed")] bool GuestAllowed,
    [property: JsonPropertyName("permissions")] IReadOnlyList<FileSharePermissionDto> Permissions,
    [property: JsonPropertyName("managed")] bool Managed,
    [property: JsonPropertyName("drifted")] bool Drifted = false,
    [property: JsonPropertyName("diskFlags")] SambaDiskFlags? DiskFlags = null)
{
    [JsonIgnore] public bool? DisplayReadOnly => DiskFlags is null ? ReadOnly : DiskFlags.ReadOnly;
    [JsonIgnore] public bool? DisplayEnabled => DiskFlags is null ? Enabled : DiskFlags.Available;
    [JsonIgnore] public bool? DisplayGuestAllowed => DiskFlags is null ? GuestAllowed : DiskFlags.GuestAllowed;
}

public sealed record UpsertFileShareRequest(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("readOnly")] bool ReadOnly,
    [property: JsonPropertyName("enabled")] bool Enabled,
    [property: JsonPropertyName("guestAllowed")] bool GuestAllowed,
    [property: JsonPropertyName("permissions")] IReadOnlyList<FileSharePermissionDto> Permissions);

public sealed record FileServiceUserDto(
    [property: JsonPropertyName("username")] string Username,
    [property: JsonPropertyName("enabled")] bool Enabled,
    [property: JsonPropertyName("eligible")] bool Eligible);

/// <summary>Secret is intentionally write-only: no password field exists in a response DTO.</summary>
public sealed record SetSambaPasswordRequest([property: JsonPropertyName("password")] string Password);

public sealed record FileServiceOperationResultDto(
    [property: JsonPropertyName("operationId")] Guid OperationId,
    [property: JsonPropertyName("succeeded")] bool Succeeded,
    [property: JsonPropertyName("problemCode")] string? ProblemCode = null,
    [property: JsonRequired, JsonPropertyName("configurationOnly"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool ConfigurationOnly = false);

public sealed record FileServiceConnectionInfoDto(
    [property: JsonPropertyName("host")] string Host,
    [property: JsonPropertyName("port")] int Port,
    [property: JsonPropertyName("windowsUncPrefix")] string WindowsUncPrefix,
    [property: JsonPropertyName("smbUriPrefix")] string SmbUriPrefix);

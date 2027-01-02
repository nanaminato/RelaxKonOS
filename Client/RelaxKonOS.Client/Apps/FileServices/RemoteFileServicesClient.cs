using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Client.Apps.FileServices;

/// <summary>Typed protocol-only SMB client. It has no native service, Helper, or credential knowledge.</summary>
public sealed class RemoteFileServicesClient(HttpClient http, IAuthSession session, UsageMemoryStore memory) : IServerFileServices
{
    public Task<FileServiceStatusDto> GetStatusAsync(CancellationToken ct = default) => Send<FileServiceStatusDto>(HttpMethod.Get, FileServiceApiRoutes.Status, ct);
    public Task<FileServiceCapabilitiesDto> GetCapabilitiesAsync(CancellationToken ct = default) => Send<FileServiceCapabilitiesDto>(HttpMethod.Get, FileServiceApiRoutes.Capabilities, ct);
    public Task<Observation<FileShareItem>> ObserveSharesAsync(CancellationToken ct = default) => Send<Observation<FileShareItem>>(HttpMethod.Get, FileServiceApiRoutes.Shares, ct);
    public Task<ShareChangeResult> ApplyShareChangeAsync(ApplyShareChange request, CancellationToken ct = default) =>
        Send<ShareChangeResult>(HttpMethod.Post, FileServiceApiRoutes.ShareApply, ct, request);
    public Task<IReadOnlyList<Guid>> ListPendingShareOperationsAsync(Guid? after, CancellationToken ct = default) =>
        Send<IReadOnlyList<Guid>>(HttpMethod.Get, FileServiceApiRoutes.PendingOperations(after), ct, requireControl: true);
    public Task<ShareChangeResult> GetShareOperationAsync(Guid operationId, CancellationToken ct = default) =>
        Send<ShareChangeResult>(HttpMethod.Get, FileServiceApiRoutes.Operation(operationId), ct, requireControl: true);
    public Task<ShareChangePreview> PreviewShareChangeAsync(ShareChangeIntent intent, CancellationToken ct = default) =>
        Send<ShareChangePreview>(HttpMethod.Post, FileServiceApiRoutes.SharePreview, ct, intent);
    public Task<ShareChangeResult> ApplySharePermissionsAsync(string shareRef, ApplySharePermissions request, CancellationToken ct = default) =>
        Send<ShareChangeResult>(HttpMethod.Post, FileServiceApiRoutes.SharePermissionApply.Replace("{shareRef}",
            Uri.EscapeDataString(shareRef), StringComparison.Ordinal), ct, request);
    public Task<ShareCreationContext> GetShareCreationContextAsync(ShareCreationLocation location, CancellationToken ct = default) =>
        Send<ShareCreationContext>(HttpMethod.Post, FileServiceApiRoutes.ShareCreationContext, ct, location);
    public Task<SharePermissionPreview> PreviewSharePermissionsAsync(string shareRef, SharePermissionIntent intent, CancellationToken ct = default) =>
        Send<SharePermissionPreview>(HttpMethod.Post, FileServiceApiRoutes.SharePermissionPreview.Replace("{shareRef}",
            Uri.EscapeDataString(shareRef), StringComparison.Ordinal), ct, intent);
    public Task<SharePermissionDetails> GetSharePermissionsAsync(string shareRef, CancellationToken ct = default) =>
        Send<SharePermissionDetails>(HttpMethod.Get, FileServiceApiRoutes.SharePermissions.Replace("{shareRef}",
            Uri.EscapeDataString(shareRef), StringComparison.Ordinal), ct);
    public Task<FileServiceConnectionInfoDto> GetConnectionAsync(CancellationToken ct = default) => Send<FileServiceConnectionInfoDto>(HttpMethod.Get, FileServiceApiRoutes.Connection, ct);
    public Task<FileServiceOperationResultDto> LifecycleAsync(SmbLifecycleAction action, CancellationToken ct = default) => Send<FileServiceOperationResultDto>(HttpMethod.Post, action switch { SmbLifecycleAction.Start => FileServiceApiRoutes.Start, SmbLifecycleAction.Stop => FileServiceApiRoutes.Stop, SmbLifecycleAction.Restart => FileServiceApiRoutes.Restart, _ => throw new ArgumentOutOfRangeException(nameof(action)) }, ct);
    public Task<IReadOnlyList<FileServiceUserDto>> ListUsersAsync(CancellationToken ct = default) => Send<IReadOnlyList<FileServiceUserDto>>(HttpMethod.Get, FileServiceApiRoutes.Users, ct);
    public Task<FileServiceOperationResultDto> SetUserEnabledAsync(string username, bool enabled, CancellationToken ct = default) => Send<FileServiceOperationResultDto>(HttpMethod.Post, (enabled ? FileServiceApiRoutes.EnableUser : FileServiceApiRoutes.DisableUser).Replace("{username}", Uri.EscapeDataString(username), StringComparison.Ordinal), ct);
    public Task<FileServiceOperationResultDto> SetSambaPasswordAsync(string username, SetSambaPasswordRequest request, CancellationToken ct = default) => Send<FileServiceOperationResultDto>(HttpMethod.Put, FileServiceApiRoutes.UserPassword.Replace("{username}", Uri.EscapeDataString(username), StringComparison.Ordinal), ct, request);
    public async Task<bool> ElevateAsync(HostAdministratorCredentials credentials, CancellationToken ct = default)
    {
        var usageMemory = memory.Capture(session);
        var result = await Send<HostElevationResult>(HttpMethod.Post, PrivilegedApiRoutes.Elevation, ct,
            new HostElevationRequest(HostElevationCapability.SmbManage, "smb:managed", credentials.Password, credentials.Username));
        if (result.Elevated) usageMemory.RememberAdministrator(credentials.Username);
        return result.Elevated;
    }

    private Task<T> Send<T>(HttpMethod method, string route, CancellationToken ct, object? body = null,
        bool requireControl = false) =>
        WorkspaceRequest.SendAsync(http, session, method, route, (request, _) =>
        {
            if (method != HttpMethod.Get) AuthenticatedHttpHandler.PreventReplay(request);
            if (body is HostElevationRequest or SetSambaPasswordRequest)
                request.Options.Set(RelaxKonOS.Client.Services.Diagnostics.NetworkDiagnosticsHandler.SkipRequestBodyCapture, true);
            if (body is not null) request.Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default);
        }, async (response, token) =>
        {
            if (!response.IsSuccessStatusCode) throw await CreateApiExceptionAsync(response, token);
            return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, token)
                ?? throw new InvalidOperationException("RelaxKonOS returned an empty response.");
        }, ct, "common.workspace_session_changed", "common.workspace_control_required", requireControl);

    private static async Task<HttpRequestException> CreateApiExceptionAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var payload = await response.Content.ReadAsStringAsync(ct);
        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.TryGetProperty("problemCode", out var code)
                && code.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(code.GetString()))
                return new FileServiceApiException(code.GetString()!, response.StatusCode);
            // ASP.NET Core Problem Details communicates this endpoint's problem code in the
            // final path segment of `type` (for example, .../elevation-password-invalid).
            // File Services must retain that code so the UI can distinguish a bad password
            // from other authorization and transport failures.
            if (document.RootElement.TryGetProperty("type", out var type)
                && type.ValueKind == JsonValueKind.String
                && TryGetProblemCode(type.GetString(), out var problemCode))
                return new FileServiceApiException(problemCode, response.StatusCode);
        }
        catch (JsonException) { }
        return new HttpRequestException($"Response status code does not indicate success: {(int)response.StatusCode} ({response.ReasonPhrase}).", null, response.StatusCode);
    }

    private static bool TryGetProblemCode(string? type, out string problemCode)
    {
        problemCode = string.Empty;
        if (string.IsNullOrWhiteSpace(type)) return false;
        var slash = type.LastIndexOf('/');
        var value = slash >= 0 ? type[(slash + 1)..] : type;
        if (string.IsNullOrWhiteSpace(value)) return false;
        problemCode = value;
        return true;
    }
}

internal sealed class FileServiceApiException(string problemCode, HttpStatusCode statusCode) : HttpRequestException(problemCode, null, statusCode)
{
    public string ProblemCode { get; } = problemCode;
}

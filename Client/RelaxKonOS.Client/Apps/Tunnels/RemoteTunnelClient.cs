using RelaxKonOS.AppSDK;
using System.Net;
using System.Net.Http.Json;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Client.Services.Privileged;

namespace RelaxKonOS.Client.Apps.Tunnels;

/// <summary>Client facade. Full profile details are available only for Controller-authorized editing; generated TOML is never exposed.</summary>
public sealed class RemoteTunnelClient(HttpClient http, IAuthSession session, IHostElevationBroker elevations) : IServerTunnels
{
    public async Task<IReadOnlyList<TunnelServerProfileDto>> ListProfilesAsync(CancellationToken ct = default) =>
        await SendAsync<IReadOnlyList<TunnelServerProfileDto>>(HttpMethod.Get, TunnelApiRoutes.Profiles, null, ct) ?? [];
    public Task<TunnelServerProfileDto?> GetProfileAsync(Guid id, CancellationToken ct = default) =>
        SendAsync<TunnelServerProfileDto>(HttpMethod.Get, ProfileRoute(id), null, ct);
    public async Task<IReadOnlyList<TunnelDefinitionDto>> ListAsync(CancellationToken ct = default) =>
        await SendAsync<IReadOnlyList<TunnelDefinitionDto>>(HttpMethod.Get, TunnelApiRoutes.Tunnels, null, ct) ?? [];
    public async Task<TunnelRuntimeDto> GetRuntimeAsync(CancellationToken ct = default) =>
        await SendAsync<TunnelRuntimeDto>(HttpMethod.Get, TunnelApiRoutes.Runtime, null, ct) ?? throw new HttpRequestException("Tunnel runtime response was empty.");
    public Task<TunnelRuntimeDownloadDto?> GetManagedRuntimeDownloadAsync(string version, CancellationToken ct = default) =>
        SendAsync<TunnelRuntimeDownloadDto>(HttpMethod.Get, TunnelApiRoutes.RuntimeDownload + "?version=" + Uri.EscapeDataString(version), null, ct);
    public Task<TunnelServerProfileDto> CreateProfileAsync(UpsertTunnelServerProfileRequest request, CancellationToken ct = default) => SendRequiredAsync<TunnelServerProfileDto>(HttpMethod.Post, TunnelApiRoutes.Profiles, request, ct);
    public Task<TunnelServerProfileDto> UpdateProfileAsync(Guid id, UpsertTunnelServerProfileRequest request, CancellationToken ct = default) => SendRequiredAsync<TunnelServerProfileDto>(HttpMethod.Put, ProfileRoute(id), request, ct);
    public Task SetProfileTokenAsync(Guid id, SetTunnelProfileTokenRequest request, CancellationToken ct = default) => SendNoContentAsync(HttpMethod.Put, SecretRoute(id), request, ct);
    public Task<TunnelDefinitionDto> CreateTunnelAsync(UpsertTunnelDefinitionRequest request, CancellationToken ct = default) => SendRequiredAsync<TunnelDefinitionDto>(HttpMethod.Post, TunnelApiRoutes.Tunnels, request, ct);
    public Task<TunnelDefinitionDto> UpdateTunnelAsync(Guid id, UpsertTunnelDefinitionRequest request, CancellationToken ct = default) => SendRequiredAsync<TunnelDefinitionDto>(HttpMethod.Put, TunnelRoute(id), request, ct);
    public Task<TunnelRemovalReview> ReviewUninstallAsync(ReviewTunnelRemovalRequest target, CancellationToken ct = default) =>
        UninstallAsync<TunnelRemovalReview>(TunnelApiRoutes.ReviewUninstall, target, ct);
    public Task<TunnelUninstallAuthorization> AuthorizeUninstallAsync(ApplyTunnelRemovalRequest request, CancellationToken ct = default) =>
        UninstallAsync<TunnelUninstallAuthorization>(TunnelApiRoutes.AuthorizeUninstall, request, ct);
    public async Task RevokeUninstallAsync(string authorizationId, CancellationToken ct = default)
    {
        if (!TunnelApiRoutes.IsUninstallAuthorizationId(authorizationId)) throw new InvalidDataException();
        using var response = await SendRawAsync(HttpMethod.Post, TunnelApiRoutes.RevokeUninstall,
            new RevokeTunnelUninstallRequest(authorizationId), ct);
        RequireProtected(response, HttpStatusCode.NoContent);
    }

    private async Task<T> UninstallAsync<T>(string path, object body, CancellationToken ct) where T : class
    {
        using var response = await SendRawAsync(HttpMethod.Post, path, body, ct);
        RequireProtected(response, HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, ct) ?? throw new InvalidDataException();
    }

    private static void RequireProtected(HttpResponseMessage response, HttpStatusCode expected)
    {
        if (response.StatusCode != expected || response.Headers.CacheControl?.NoStore != true ||
            !response.Headers.TryGetValues("Referrer-Policy", out var policy) || !policy.SequenceEqual(["no-referrer"]))
            throw new InvalidDataException();
    }

    public Task<TunnelRemovalReceipt> GetRemovalReceiptAsync(Guid operationId, CancellationToken ct = default) =>
        SendRequiredAsync<TunnelRemovalReceipt>(HttpMethod.Get, TunnelApiRoutes.ReceiptForRemoval(operationId), null, ct);

    public async Task RemoveRecordAsync(ReviewTunnelRemovalRequest target, string confirmedDataId, CancellationToken ct = default)
    {
        if (confirmedDataId != target.DataId || confirmedDataId is not (TunnelRemovalReview.Definition or TunnelRemovalReview.Profile)) throw new TunnelRequestException("tunnel.removal_blocked");
        var review = await SendRequiredAsync<TunnelRemovalReview>(HttpMethod.Post, TunnelApiRoutes.ReviewRemoval, target, ct);
        if (review.RecordId != target.RecordId || review.ProfileId != target.ProfileId ||
            review.Revision != target.Revision || review.DataId != confirmedDataId || review.OperationId == Guid.Empty ||
            string.IsNullOrWhiteSpace(review.Proof)) throw new TunnelRequestException("tunnel.removal_blocked");
        TunnelRemovalReceipt receipt;
        try
        {
            receipt = await SendRequiredAsync<TunnelRemovalReceipt>(HttpMethod.Post, TunnelApiRoutes.ApplyRemoval,
                new ApplyTunnelRemovalRequest(review, confirmedDataId), ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException)
        {
            receipt = await GetRemovalReceiptAsync(review.OperationId, ct);
        }
        if (receipt != new TunnelRemovalReceipt(review.OperationId, confirmedDataId, target.RecordId, target.Revision))
            throw new TunnelRequestException("tunnel.removal_blocked");
    }
    public Task<TunnelOperationResultDto> ApplyAsync(Guid profileId, CancellationToken ct = default) => elevations.ExecuteAsync(HostElevationCapability.FrpLifecycle, profileId.ToString("D"),
        () => SendOperationAsync(HttpMethod.Post, TunnelApiRoutes.ApplyProfile.Replace("{profileId}", profileId.ToString("D"), StringComparison.Ordinal), null, ct), ct);
    public Task<TunnelOperationResultDto> StopAsync(Guid profileId, CancellationToken ct = default) => elevations.ExecuteAsync(HostElevationCapability.FrpLifecycle, profileId.ToString("D"),
        () => SendOperationAsync(HttpMethod.Post, TunnelApiRoutes.StopProfile.Replace("{profileId}", profileId.ToString("D"), StringComparison.Ordinal), null, ct), ct);
    public async Task<IReadOnlyList<TunnelLogEntryDto>> GetLogsAsync(Guid profileId, CancellationToken ct = default) =>
        await SendAsync<IReadOnlyList<TunnelLogEntryDto>>(HttpMethod.Get, TunnelApiRoutes.ProfileLogs.Replace("{profileId}", profileId.ToString("D"), StringComparison.Ordinal), null, ct) ?? [];
    public Task<TunnelRuntimeDto> DetectExternalRuntimeAsync(string path, CancellationToken ct = default) => SendRequiredAsync<TunnelRuntimeDto>(HttpMethod.Post, TunnelApiRoutes.RuntimeDetectExternal, new DetectExternalTunnelRuntimeRequest(path), ct);
    public async Task<ManagedFrpsConfigurationDto> GetManagedFrpsAsync(CancellationToken ct = default) =>
        await SendAsync<ManagedFrpsConfigurationDto>(HttpMethod.Get, TunnelApiRoutes.ManagedFrps, null, ct) ?? throw new HttpRequestException("Managed frps response was empty.");
    public async Task<ManagedFrpsConfigurationDto> GetManagedFrpsForEditingAsync(CancellationToken ct = default) =>
        await SendAsync<ManagedFrpsConfigurationDto>(HttpMethod.Get, TunnelApiRoutes.ManagedFrpsEditor, null, ct) ?? throw new HttpRequestException("Managed frps editor response was empty.");
    public Task<ManagedFrpsConfigurationDto> UpdateManagedFrpsAsync(UpdateManagedFrpsConfigurationRequest request, CancellationToken ct = default) => SendRequiredAsync<ManagedFrpsConfigurationDto>(HttpMethod.Put, TunnelApiRoutes.ManagedFrps, request, ct);
    public Task<TunnelOperationResultDto> StartManagedFrpsAsync(CancellationToken ct = default) => elevations.ExecuteAsync(HostElevationCapability.FrpLifecycle, "frps",
        () => SendOperationAsync(HttpMethod.Post, TunnelApiRoutes.ManagedFrpsStart, null, ct), ct);
    public Task<TunnelOperationResultDto> StopManagedFrpsAsync(CancellationToken ct = default) => elevations.ExecuteAsync(HostElevationCapability.FrpLifecycle, "frps",
        () => SendOperationAsync(HttpMethod.Post, TunnelApiRoutes.ManagedFrpsStop, null, ct), ct);
    public async Task<IReadOnlyList<TunnelLogEntryDto>> GetManagedFrpsLogsAsync(CancellationToken ct = default) =>
        await SendAsync<IReadOnlyList<TunnelLogEntryDto>>(HttpMethod.Get, TunnelApiRoutes.ManagedFrpsLogs, null, ct) ?? [];
    public async Task<IReadOnlyList<TunnelAuditEntryDto>> GetManagedFrpsAuditAsync(CancellationToken ct = default) =>
        await SendAsync<IReadOnlyList<TunnelAuditEntryDto>>(HttpMethod.Get, TunnelApiRoutes.ManagedFrpsAudit, null, ct) ?? [];

    private async Task<TunnelOperationResultDto> SendOperationAsync(HttpMethod method, string path, object? payload, CancellationToken ct)
    {
        using var response = await SendRawAsync(method, path, payload, ct);
        await EnsureSuccessAsync(response, ct);
        var result = await response.Content.ReadFromJsonAsync<TunnelOperationResultDto>(RelaxKonOsJsonOptions.Default, ct);
        if (result is not null) return result;
        throw new HttpRequestException("Tunnel operation response was empty.");
    }
    private async Task<T> SendRequiredAsync<T>(HttpMethod method, string path, object? payload, CancellationToken ct) where T : class
    {
        return await SendAsync<T>(method, path, payload, ct) ?? throw new HttpRequestException("Tunnel response was empty.");
    }
    private async Task<T?> SendAsync<T>(HttpMethod method, string path, object? payload, CancellationToken ct) where T : class
    {
        using var response = await SendRawAsync(method, path, payload, ct);
        await EnsureSuccessAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, ct);
    }
    private async Task SendNoContentAsync(HttpMethod method, string path, object? payload = null, CancellationToken ct = default)
    {
        using var response = await SendRawAsync(method, path, payload, ct);
        await EnsureSuccessAsync(response, ct);
    }
    private async Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string path, object? payload, CancellationToken ct)
    {
        if (session.State != AuthSessionState.Authenticated || session.EffectiveBaseUrl is null)
            throw new InvalidOperationException("RelaxKonOS session is not authenticated.");
        using var request = new HttpRequestMessage(method, (Uri?)null);
        AuthenticatedHttpHandler.BindLogin(request, session);
        request.RequestUri = new Uri(new Uri(session.EffectiveBaseUrl), path.TrimStart('/'));
        if (payload is not null) request.Content = JsonContent.Create(payload, options: RelaxKonOsJsonOptions.Default);
        return await http.SendAsync(request, ct);
    }
    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        try
        {
            var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(RelaxKonOsJsonOptions.Default, ct);
            if (problem?.Type == "https://relaxkonos.app/problems/elevation-required") throw new RelaxKonOsAuthException(problem);
            if (!string.IsNullOrWhiteSpace(problem?.Title)) throw new TunnelRequestException(problem.Title);
        }
        catch (TunnelRequestException) { throw; }
        catch (RelaxKonOsAuthException) { throw; }
        catch { }
        throw new TunnelRequestException($"tunnel.http_{(int)response.StatusCode}");
    }
    private static string ProfileRoute(Guid id) => TunnelApiRoutes.Profiles + "/" + id.ToString("D");
    private static string SecretRoute(Guid id) => ProfileRoute(id) + "/secret";
    private static string TunnelRoute(Guid id) => TunnelApiRoutes.Tunnels + "/" + id.ToString("D");
}

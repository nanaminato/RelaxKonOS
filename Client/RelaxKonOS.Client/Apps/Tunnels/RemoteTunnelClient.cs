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
    public async Task<IReadOnlyList<TunnelServerProfileDto>> ListProfilesAsync(CancellationToken ct = default)
    {
        var rows = await SendRequiredAsync<IReadOnlyList<TunnelServerProfileDto>>(HttpMethod.Get, TunnelApiRoutes.Profiles, null, ct);
        var seen = new HashSet<Guid>();
        foreach (var row in rows)
            if (row is null || row.Id == Guid.Empty || row.Revision < 1 || !seen.Add(row.Id) || row.Token is not null)
                throw new InvalidDataException("Invalid tunnel profile summary.");
        return rows;
    }
    public async Task<TunnelServerProfileDto?> GetProfileAsync(Guid id, CancellationToken ct = default)
    {
        var profile = await SendRequiredAsync<TunnelServerProfileDto>(HttpMethod.Get, ProfileRoute(id), null, ct, requireControl: true);
        if (id == Guid.Empty || profile.Id != id || profile.Revision < 1) throw new InvalidDataException("Unexpected tunnel profile.");
        return profile;
    }
    public async Task<IReadOnlyList<TunnelDefinitionDto>> ListAsync(CancellationToken ct = default)
    {
        var rows = await SendRequiredAsync<IReadOnlyList<TunnelDefinitionDto>>(HttpMethod.Get, TunnelApiRoutes.Tunnels, null, ct);
        var seen = new HashSet<Guid>();
        foreach (var row in rows)
            if (row is null || row.Id == Guid.Empty || row.ServerProfileId == Guid.Empty || row.Revision < 1 || !seen.Add(row.Id))
                throw new InvalidDataException("Invalid tunnel definition summary.");
        return rows;
    }

    private static void VerifySave(Guid? target, Guid actual, long? previous, long revision)
    {
        if (actual == Guid.Empty || (target.HasValue
                ? actual != target || previous is null or < 1 || revision < 2 || revision - 1 != previous
                : previous.HasValue || revision != 1))
            throw new InvalidDataException("Unexpected tunnel save receipt.");
    }

    public async Task<TunnelRuntimeDto> GetRuntimeAsync(CancellationToken ct = default) =>
        await SendAsync<TunnelRuntimeDto>(HttpMethod.Get, TunnelApiRoutes.Runtime, null, ct) ?? throw new HttpRequestException("Tunnel runtime response was empty.");
    public Task<TunnelRuntimeDownloadDto?> GetManagedRuntimeDownloadAsync(string version, CancellationToken ct = default) =>
        SendAsync<TunnelRuntimeDownloadDto>(HttpMethod.Get, TunnelApiRoutes.RuntimeDownload + "?version=" + Uri.EscapeDataString(version), null, ct);
    public async Task<TunnelServerProfileDto> CreateProfileAsync(UpsertTunnelServerProfileRequest request, CancellationToken ct = default)
    {
        var saved = await SendRequiredAsync<TunnelServerProfileDto>(HttpMethod.Post, TunnelApiRoutes.Profiles, request, ct);
        VerifySave(null, saved.Id, request.ExpectedRevision, saved.Revision);
        return saved;
    }
    public async Task<TunnelServerProfileDto> UpdateProfileAsync(Guid id, UpsertTunnelServerProfileRequest request, CancellationToken ct = default)
    {
        var saved = await SendRequiredAsync<TunnelServerProfileDto>(HttpMethod.Put, ProfileRoute(id), request, ct);
        VerifySave(id, saved.Id, request.ExpectedRevision, saved.Revision);
        return saved;
    }
    public Task SetProfileTokenAsync(Guid id, SetTunnelProfileTokenRequest request, CancellationToken ct = default) => SendNoContentAsync(HttpMethod.Put, SecretRoute(id), request, ct);
    public async Task<TunnelDefinitionDto> CreateTunnelAsync(UpsertTunnelDefinitionRequest request, CancellationToken ct = default)
    {
        var saved = await SendRequiredAsync<TunnelDefinitionDto>(HttpMethod.Post, TunnelApiRoutes.Tunnels, request, ct);
        VerifySave(null, saved.Id, request.ExpectedRevision, saved.Revision);
        if (saved.ServerProfileId == Guid.Empty || saved.ServerProfileId != request.ServerProfileId)
            throw new InvalidDataException("Unexpected tunnel profile in save receipt.");
        return saved;
    }
    public async Task<TunnelDefinitionDto> UpdateTunnelAsync(Guid id, UpsertTunnelDefinitionRequest request, CancellationToken ct = default)
    {
        var saved = await SendRequiredAsync<TunnelDefinitionDto>(HttpMethod.Put, TunnelRoute(id), request, ct);
        VerifySave(id, saved.Id, request.ExpectedRevision, saved.Revision);
        if (saved.ServerProfileId == Guid.Empty || saved.ServerProfileId != request.ServerProfileId)
            throw new InvalidDataException("Unexpected tunnel profile in save receipt.");
        return saved;
    }
    public Task<TunnelRemovalReview> ReviewUninstallAsync(ReviewTunnelRemovalRequest target, CancellationToken ct = default) =>
        UninstallAsync<TunnelRemovalReview>(TunnelApiRoutes.ReviewUninstall, target, ct);
    public Task<TunnelUninstallAuthorization> AuthorizeUninstallAsync(ApplyTunnelRemovalRequest request, CancellationToken ct = default) =>
        UninstallAsync<TunnelUninstallAuthorization>(TunnelApiRoutes.AuthorizeUninstall, request, ct);
    public async Task RevokeUninstallAsync(string authorizationId, CancellationToken ct = default)
    {
        if (!TunnelApiRoutes.IsUninstallAuthorizationId(authorizationId)) throw new InvalidDataException();
        await RequestAsync(HttpMethod.Post, TunnelApiRoutes.RevokeUninstall,
            new RevokeTunnelUninstallRequest(authorizationId), ct, (response, _) =>
            {
                UninstallResponse.Require(response, HttpStatusCode.NoContent);
                return Task.FromResult(true);
            });
    }

    private Task<T> UninstallAsync<T>(string path, object body, CancellationToken ct) where T : class =>
        RequestAsync(HttpMethod.Post, path, body, ct, async (response, token) =>
        {
            UninstallResponse.Require(response, HttpStatusCode.OK);
            return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, token) ?? throw new InvalidDataException();
        });

    public async Task<TunnelRemovalReceipt> GetRemovalReceiptAsync(Guid operationId, CancellationToken ct = default)
    {
        var receipt = await SendRequiredAsync<TunnelRemovalReceipt>(HttpMethod.Get,
            TunnelApiRoutes.ReceiptForRemoval(operationId), null, ct, requireControl: true);
        if (operationId == Guid.Empty || receipt.OperationId != operationId)
            throw new TunnelRequestException("tunnel.removal_blocked");
        return receipt;
    }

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
    public Task<IReadOnlyList<TunnelLogEntryDto>> GetLogsAsync(Guid profileId, CancellationToken ct = default) =>
        SendRequiredAsync<IReadOnlyList<TunnelLogEntryDto>>(HttpMethod.Get, TunnelApiRoutes.ProfileLogs.Replace("{profileId}", profileId.ToString("D"), StringComparison.Ordinal), null, ct);
    public Task<TunnelRuntimeDto> DetectExternalRuntimeAsync(string path, CancellationToken ct = default) => SendRequiredAsync<TunnelRuntimeDto>(HttpMethod.Post, TunnelApiRoutes.RuntimeDetectExternal, new DetectExternalTunnelRuntimeRequest(path), ct);
    public async Task<ManagedFrpsConfigurationDto> GetManagedFrpsAsync(CancellationToken ct = default)
    {
        var status = await SendRequiredAsync<ManagedFrpsConfigurationDto>(HttpMethod.Get, TunnelApiRoutes.ManagedFrps, null, ct);
        if (status.Token is not null || status.DashboardPassword is not null) throw new InvalidDataException("Invalid FRPS summary.");
        return status;
    }
    public async Task<ManagedFrpsConfigurationDto> GetManagedFrpsForEditingAsync(CancellationToken ct = default) =>
        await SendAsync<ManagedFrpsConfigurationDto>(HttpMethod.Get, TunnelApiRoutes.ManagedFrpsEditor, null, ct, requireControl: true) ?? throw new HttpRequestException("Managed frps editor response was empty.");
    public async Task<ManagedFrpsConfigurationDto> UpdateManagedFrpsAsync(UpdateManagedFrpsConfigurationRequest request, CancellationToken ct = default)
    {
        var saved = await SendRequiredAsync<ManagedFrpsConfigurationDto>(HttpMethod.Put, TunnelApiRoutes.ManagedFrps, request, ct);
        if (saved.Revision < 1 || saved.Revision - 1 != request.ExpectedRevision)
            throw new InvalidDataException("Unexpected FRPS save receipt.");
        return saved;
    }
    public Task<TunnelOperationResultDto> StartManagedFrpsAsync(CancellationToken ct = default) => elevations.ExecuteAsync(HostElevationCapability.FrpLifecycle, "frps",
        () => SendOperationAsync(HttpMethod.Post, TunnelApiRoutes.ManagedFrpsStart, null, ct), ct);
    public Task<TunnelOperationResultDto> StopManagedFrpsAsync(CancellationToken ct = default) => elevations.ExecuteAsync(HostElevationCapability.FrpLifecycle, "frps",
        () => SendOperationAsync(HttpMethod.Post, TunnelApiRoutes.ManagedFrpsStop, null, ct), ct);
    public Task<IReadOnlyList<TunnelLogEntryDto>> GetManagedFrpsLogsAsync(CancellationToken ct = default) =>
        SendRequiredAsync<IReadOnlyList<TunnelLogEntryDto>>(HttpMethod.Get, TunnelApiRoutes.ManagedFrpsLogs, null, ct);
    public Task<IReadOnlyList<TunnelAuditEntryDto>> GetManagedFrpsAuditAsync(CancellationToken ct = default) =>
        SendRequiredAsync<IReadOnlyList<TunnelAuditEntryDto>>(HttpMethod.Get, TunnelApiRoutes.ManagedFrpsAudit, null, ct);

    private Task<TunnelOperationResultDto> SendOperationAsync(HttpMethod method, string path, object? payload, CancellationToken ct) =>
        SendRequiredAsync<TunnelOperationResultDto>(method, path, payload, ct);

    private async Task<T> SendRequiredAsync<T>(HttpMethod method, string path, object? payload, CancellationToken ct,
        bool requireControl = false) where T : class =>
        await SendAsync<T>(method, path, payload, ct, requireControl) ?? throw new HttpRequestException("Tunnel response was empty.");

    private Task<T?> SendAsync<T>(HttpMethod method, string path, object? payload, CancellationToken ct,
        bool requireControl = false) where T : class =>
        RequestAsync(method, path, payload, ct, async (response, token) =>
        {
            await EnsureSuccessAsync(response, token);
            return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, token);
        }, requireControl);

    private Task SendNoContentAsync(HttpMethod method, string path, object? payload, CancellationToken ct) =>
        RequestAsync(method, path, payload, ct, async (response, token) =>
        {
            await EnsureSuccessAsync(response, token);
            if (response.StatusCode != HttpStatusCode.NoContent) throw new InvalidDataException();
            return true;
        });

    private Task<T> RequestAsync<T>(HttpMethod method, string path, object? payload, CancellationToken ct,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read, bool requireControl = false) =>
        WorkspaceRequest.SendAsync(http, session, method, path, (request, _) =>
        {
            request.Options.Set(Services.Diagnostics.NetworkDiagnosticsHandler.SkipRequestBodyCapture, true);
            if (payload is not null) request.Content = JsonContent.Create(payload, options: RelaxKonOsJsonOptions.Default);
            if (method != HttpMethod.Get) AuthenticatedHttpHandler.PreventReplay(request);
        }, read, ct, "common.workspace_session_changed", "common.workspace_control_required", requireControl);

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        try
        {
            var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(RelaxKonOsJsonOptions.Default, ct);
            if (problem?.Status == (int)response.StatusCode && problem.Type == "https://relaxkonos.app/problems/elevation-required") throw new RelaxKonOsAuthException(problem);
            if (!string.IsNullOrWhiteSpace(problem?.Title)) throw new TunnelRequestException(problem.Title);
        }
        catch (TunnelRequestException) { throw; }
        catch (RelaxKonOsAuthException) { throw; }
        catch (Exception e) when (e is System.Text.Json.JsonException or NotSupportedException) { }
        throw new TunnelRequestException($"tunnel.http_{(int)response.StatusCode}");
    }
    private static string ProfileRoute(Guid id) => TunnelApiRoutes.Profiles + "/" + id.ToString("D");
    private static string SecretRoute(Guid id) => ProfileRoute(id) + "/secret";
    private static string TunnelRoute(Guid id) => TunnelApiRoutes.Tunnels + "/" + id.ToString("D");
}

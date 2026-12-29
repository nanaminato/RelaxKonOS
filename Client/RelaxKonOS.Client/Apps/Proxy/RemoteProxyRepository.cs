using RelaxKonOS.AppSDK;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Client.Services.Privileged;

namespace RelaxKonOS.Client.Apps.Proxy;

/// <summary>Typed RelaxKonOS API client. It never receives a Mihomo controller address, secret or response schema.</summary>
public sealed class RemoteProxyRepository(HttpClient http, IAuthSession session, IHostElevationBroker elevation) : IServerProxy
{
    public Task<ProxyOverviewDto> GetOverviewAsync(CancellationToken cancellationToken = default) => SendAsync<ProxyOverviewDto>(HttpMethod.Get, ProxyApiRoutes.Overview, null, cancellationToken);
    public Task<IReadOnlyList<ProxyProfileDto>> ListProfilesAsync(CancellationToken cancellationToken = default) => SendAsync<IReadOnlyList<ProxyProfileDto>>(HttpMethod.Get, ProxyApiRoutes.Profiles, null, cancellationToken);
    public Task<IReadOnlyList<ProxySubscriptionDto>> ListSubscriptionsAsync(CancellationToken cancellationToken = default) => SendAsync<IReadOnlyList<ProxySubscriptionDto>>(HttpMethod.Get, ProxyApiRoutes.Subscriptions, null, cancellationToken);
    public Task<ProxySubscriptionDownloadOptionsDto> GetSubscriptionDownloadOptionsAsync(CancellationToken cancellationToken = default) => SendAsync<ProxySubscriptionDownloadOptionsDto>(HttpMethod.Get, ProxyApiRoutes.SubscriptionDownloadOptions, null, cancellationToken);
    public Task<ProxySubscriptionDto> ImportSubscriptionAsync(ImportProxySubscriptionRequest request, CancellationToken cancellationToken = default) => SendAsync<ProxySubscriptionDto>(HttpMethod.Post, ProxyApiRoutes.Subscriptions, request, cancellationToken);
    public Task<ProxySubscriptionBackup> BackupSubscriptionAsync(Guid subscriptionId, CancellationToken cancellationToken = default) =>
        SendAsync<ProxySubscriptionBackup>(HttpMethod.Post, SubscriptionRoute(subscriptionId) + "/backup", null, cancellationToken);
    public Task<ProxySubscriptionDto> RestoreSubscriptionAsync(RestoreProxySubscriptionRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<ProxySubscriptionDto>(HttpMethod.Post, ProxyApiRoutes.SubscriptionRestore, request, cancellationToken);
    public Task<IReadOnlyList<OrphanedProxySubscription>> ListOrphanedSubscriptionsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<IReadOnlyList<OrphanedProxySubscription>>(HttpMethod.Get, ProxyApiRoutes.SubscriptionOrphans, null, cancellationToken);
    public Task<ProfileRemovalReview> ReviewProfileUninstallAsync(Guid profileId, CancellationToken cancellationToken = default) =>
        SendAsync<ProfileRemovalReview>(HttpMethod.Post, ProfileRoute(profileId) + "/uninstall/review", null, cancellationToken);
    public Task<ProxyUninstallAuthorization> AuthorizeProfileUninstallAsync(Guid profileId, ProfileRemovalRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<ProxyUninstallAuthorization>(HttpMethod.Post, ProfileRoute(profileId) + "/uninstall/authorize", request, cancellationToken);
    public Task<SubscriptionRemovalReview> ReviewSubscriptionUninstallAsync(Guid subscriptionId, CancellationToken cancellationToken = default) =>
        SendAsync<SubscriptionRemovalReview>(HttpMethod.Post, SubscriptionRoute(subscriptionId) + "/uninstall/review", null, cancellationToken);
    public Task<ProxyUninstallAuthorization> AuthorizeSubscriptionUninstallAsync(Guid subscriptionId, SubscriptionRemovalRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<ProxyUninstallAuthorization>(HttpMethod.Post, SubscriptionRoute(subscriptionId) + "/uninstall/authorize", request, cancellationToken);
    public Task RevokeUninstallAuthorizationAsync(string authorizationId, CancellationToken cancellationToken = default)
    {
        if (!ProxyApiRoutes.IsUninstallAuthorizationId(authorizationId)) throw new ArgumentException(nameof(authorizationId));
        return SendNoContentAsync(HttpMethod.Post, ProxyApiRoutes.Proxy + ProxyApiRoutes.UninstallRevokePattern,
            new RevokeUninstallRequest(authorizationId), cancellationToken);
    }

    public Task<SubscriptionRemovalReview> ReviewSubscriptionRemovalAsync(Guid subscriptionId, CancellationToken cancellationToken = default) =>
        SendAsync<SubscriptionRemovalReview>(HttpMethod.Post, SubscriptionRoute(subscriptionId) + "/removal/review", null, cancellationToken);
    public Task<SubscriptionRemovalReceipt> RemoveSubscriptionAsync(Guid subscriptionId, SubscriptionRemovalRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<SubscriptionRemovalReceipt>(HttpMethod.Post, SubscriptionRoute(subscriptionId) + "/removal/apply", request, cancellationToken);
    public Task<SubscriptionRemovalReceipt> GetSubscriptionRemovalReceiptAsync(string planId, CancellationToken cancellationToken = default) =>
        SendAsync<SubscriptionRemovalReceipt>(HttpMethod.Get, ProxyApiRoutes.SubscriptionRemovalReceipts + "/" + Uri.EscapeDataString(planId), null, cancellationToken);
    public Task<ProxySubscriptionContentDto> GetSubscriptionContentAsync(Guid subscriptionId, CancellationToken cancellationToken = default) => SendAsync<ProxySubscriptionContentDto>(HttpMethod.Get, SubscriptionRoute(subscriptionId) + "/content", null, cancellationToken);
    public Task<ProxyOperationAcceptedDto> RefreshAllSubscriptionsAsync(CancellationToken cancellationToken = default) => SendAsync<ProxyOperationAcceptedDto>(HttpMethod.Post, ProxyApiRoutes.SubscriptionsRefresh, null, cancellationToken, idempotent: true);
    public Task<ProxyOperationAcceptedDto> ActivateSubscriptionAsync(Guid subscriptionId, CancellationToken cancellationToken = default) => SendAsync<ProxyOperationAcceptedDto>(HttpMethod.Post, SubscriptionRoute(subscriptionId) + "/activate", null, cancellationToken, idempotent: true);
    public Task<IReadOnlyList<ProxyGroupDto>> ListGroupsAsync(CancellationToken cancellationToken = default) => SendAsync<IReadOnlyList<ProxyGroupDto>>(HttpMethod.Get, ProxyApiRoutes.Groups, null, cancellationToken);
    public Task<ProxyControllerConfigurationDto> GetControllerConfigurationAsync(CancellationToken cancellationToken = default) =>
        SendAsync<ProxyControllerConfigurationDto>(HttpMethod.Get, ProxyApiRoutes.ControllerConfiguration, null, cancellationToken);
    public Task SetRoutingModeAsync(ProxyRoutingMode mode, CancellationToken cancellationToken = default) => SendNoContentAsync(HttpMethod.Put, ProxyApiRoutes.Routing, new ProxyRoutingModeDto(mode), cancellationToken);
    public Task<ProxyDelayDto> TestProxyDelayAsync(string groupName, string proxyName, TestProxyDelayRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<ProxyDelayDto>(HttpMethod.Post, ProxyApiRoutes.Proxy + "/groups/" + Uri.EscapeDataString(groupName) + "/proxies/" + Uri.EscapeDataString(proxyName) + "/delay", request, cancellationToken);
    public Task<IReadOnlyList<ProxyConnectionDto>> ListConnectionsAsync(CancellationToken cancellationToken = default) => SendAsync<IReadOnlyList<ProxyConnectionDto>>(HttpMethod.Get, ProxyApiRoutes.Connections, null, cancellationToken);
    public Task<ProxyTrafficDto> GetTrafficAsync(CancellationToken cancellationToken = default) => SendAsync<ProxyTrafficDto>(HttpMethod.Get, ProxyApiRoutes.Traffic, null, cancellationToken);
    public Task<IReadOnlyList<ProxyLogEntryDto>> ListLogsAsync(int limit = 200, CancellationToken cancellationToken = default) => SendAsync<IReadOnlyList<ProxyLogEntryDto>>(HttpMethod.Get, ProxyApiRoutes.Logs + "?limit=" + Math.Clamp(limit, 1, 500), null, cancellationToken);
    public Task<ProxySettingsDto> GetSettingsAsync(CancellationToken cancellationToken = default) => SendAsync<ProxySettingsDto>(HttpMethod.Get, ProxyApiRoutes.Settings, null, cancellationToken);
    public Task UpdateSettingsAsync(UpdateProxySettingsRequest request, CancellationToken cancellationToken = default) => SendNoContentAsync(HttpMethod.Put, ProxyApiRoutes.Settings, request, cancellationToken);
    private readonly object? _login = session.CurrentSession;
    private readonly string? _baseUrl = session.EffectiveBaseUrl;
    public Task<RuntimeResourceSnapshot> GetResourcesAsync(CancellationToken cancellationToken = default) =>
        SendAsync<RuntimeResourceSnapshot>(HttpMethod.Get, RuntimeRoutes.MihomoResources, null, cancellationToken);
    public Task<RuntimeResourceReport> PrepareResourcesAsync(CancellationToken cancellationToken = default) =>
        elevation.ExecuteAsync(HostElevationCapability.MihomoInstall, "mihomo", () =>
            SendAsync<RuntimeResourceReport>(HttpMethod.Post, RuntimeRoutes.MihomoResources, new { }, cancellationToken, idempotent: true), cancellationToken);
    public Task<ProxyRuntimeDto> GetRuntimeAsync(CancellationToken cancellationToken = default) => SendAsync<ProxyRuntimeDto>(HttpMethod.Get, ProxyApiRoutes.Runtime, null, cancellationToken);
    public Task<ProxyOperationDto?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default) => SendAsync<ProxyOperationDto?>(HttpMethod.Get, ProxyApiRoutes.Proxy + "/operations/" + operationId.ToString("D"), null, cancellationToken);
    public Task<ProxyOperationAcceptedDto> LifecycleAsync(ProxyLifecycleAction action, CancellationToken cancellationToken = default) => SendAsync<ProxyOperationAcceptedDto>(HttpMethod.Post, ProxyApiRoutes.Lifecycle.Replace("{action}", action.ToString().ToLowerInvariant()), new ProxyLifecycleRequest(true), cancellationToken, idempotent: true);
    public Task<ProxyOperationAcceptedDto> EnableTunAsync(Guid profileId, CancellationToken cancellationToken = default) => SendAsync<ProxyOperationAcceptedDto>(HttpMethod.Post, ProxyApiRoutes.TunEnable, new ProxyTunRequest(profileId), cancellationToken, idempotent: true);
    public Task<ProxyOperationAcceptedDto> DisableTunAsync(CancellationToken cancellationToken = default) => SendAsync<ProxyOperationAcceptedDto>(HttpMethod.Post, ProxyApiRoutes.TunDisable, null, cancellationToken, idempotent: true);
    public Task<ProxyOperationAcceptedDto> EmergencyDisableTunAsync(CancellationToken cancellationToken = default) => SendAsync<ProxyOperationAcceptedDto>(HttpMethod.Post, ProxyApiRoutes.TunEmergencyDisable, null, cancellationToken, idempotent: true);
    public Task<ProxyProfileDto> CreateProfileAsync(string name, string engineId, CancellationToken cancellationToken = default) => SendAsync<ProxyProfileDto>(HttpMethod.Post, ProxyApiRoutes.Profiles, new UpsertProxyProfileRequest(name, engineId), cancellationToken);
    public Task<ProfileRemovalReview> ReviewProfileRemovalAsync(Guid profileId, CancellationToken cancellationToken = default) =>
        SendAsync<ProfileRemovalReview>(HttpMethod.Post, ProfileRoute(profileId) + "/removal/review", null, cancellationToken);
    public Task<ProfileRemovalReceipt> RemoveProfileAsync(Guid profileId, ProfileRemovalRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<ProfileRemovalReceipt>(HttpMethod.Post, ProfileRoute(profileId) + "/removal/apply", request, cancellationToken);
    public Task<ProfileRemovalReceipt> GetProfileRemovalReceiptAsync(string planId, CancellationToken cancellationToken = default) =>
        SendAsync<ProfileRemovalReceipt>(HttpMethod.Get, ProxyApiRoutes.ProfileRemovalReceipts + "/" + Uri.EscapeDataString(planId), null, cancellationToken);
    public Task<ProxyProfileDto> ActivateProfileAsync(Guid profileId, CancellationToken cancellationToken = default) => SendAsync<ProxyProfileDto>(HttpMethod.Post, ProfileRoute(profileId) + "/activate", null, cancellationToken);
    public Task SelectGroupAsync(string groupName, string proxy, CancellationToken cancellationToken = default) => SendNoContentAsync(HttpMethod.Put, ProxyApiRoutes.Proxy + "/groups/" + Uri.EscapeDataString(groupName) + "/selection", new SelectProxyGroupRequest(proxy), cancellationToken);
    public Task CloseConnectionAsync(string connectionId, CancellationToken cancellationToken = default) => SendNoContentAsync(HttpMethod.Delete, ProxyApiRoutes.Proxy + "/connections/" + Uri.EscapeDataString(connectionId), null, cancellationToken);

    private async Task<T> SendAsync<T>(HttpMethod method, string route, object? body, CancellationToken cancellationToken, bool idempotent = false)
    {
        Verify();
        var tokens = session.Tokens;
        Verify();
        if (tokens is null) throw new InvalidOperationException("RelaxKonOS session is not authenticated.");
        using var request = new HttpRequestMessage(method, new Uri(new Uri(_baseUrl!), route.TrimStart('/')))
        {
            Content = body is null ? null : JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        if (idempotent) request.Headers.TryAddWithoutValidation("Idempotency-Key", Guid.NewGuid().ToString("N"));
        using var response = await http.SendAsync(request, cancellationToken);
        Verify();
        if (!response.IsSuccessStatusCode) throw await CreateRequestExceptionAsync(response, cancellationToken);
        if (route.Contains("/uninstall/", StringComparison.Ordinal)) UninstallResponse.Require(response);
        return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, cancellationToken) ?? throw new ProxyRequestException("proxy.response_empty");
    }

    private async Task SendNoContentAsync(HttpMethod method, string route, object? body, CancellationToken cancellationToken)
    {
        Verify();
        var tokens = session.Tokens;
        Verify();
        if (tokens is null) throw new InvalidOperationException("RelaxKonOS session is not authenticated.");
        using var request = new HttpRequestMessage(method, new Uri(new Uri(_baseUrl!), route.TrimStart('/')))
        {
            Content = body is null ? null : JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        using var response = await http.SendAsync(request, cancellationToken);
        Verify();
        if (!response.IsSuccessStatusCode) throw await CreateRequestExceptionAsync(response, cancellationToken);
        if (route == ProxyApiRoutes.Proxy + ProxyApiRoutes.UninstallRevokePattern)
            UninstallResponse.Require(response, System.Net.HttpStatusCode.NoContent);
    }

    private void Verify()
    {
        if (_login is null || _baseUrl is null || _baseUrl != session.EffectiveBaseUrl
            || session.State != AuthSessionState.Authenticated || !ReferenceEquals(_login, session.CurrentSession))
            throw new ProxyRequestException("proxy.session_changed");
    }

    private static string ProfileRoute(Guid profileId) => ProxyApiRoutes.Proxy + "/profiles/" + profileId;
    private static string SubscriptionRoute(Guid subscriptionId) => ProxyApiRoutes.Proxy + "/subscriptions/" + subscriptionId;

    private static async Task<ProxyRequestException> CreateRequestExceptionAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var problem = await response.Content.ReadFromJsonAsync<ProxyProblemResponse>(RelaxKonOsJsonOptions.Default, cancellationToken);
            var problemCode = ExtractProblemCode(problem);
            if (problemCode is not null) return new ProxyRequestException(problemCode, (int)response.StatusCode);
        }
        catch (Exception exception) when (exception is HttpRequestException or System.Text.Json.JsonException or NotSupportedException) { }
        return new ProxyRequestException("proxy.http_" + (int)response.StatusCode, (int)response.StatusCode);
    }

    private static string? ExtractProblemCode(ProxyProblemResponse? problem)
    {
        foreach (var candidate in new[] { problem?.ProblemCode, problem?.Detail, problem?.Title })
            if (!string.IsNullOrWhiteSpace(candidate) && (candidate.StartsWith("proxy.", StringComparison.Ordinal) || candidate.StartsWith("runtime.", StringComparison.Ordinal) || candidate.StartsWith("elevation-", StringComparison.Ordinal))) return candidate;

        const string prefix = "https://relaxkonos.app/problems/proxy.";
        return problem?.Type is { } type && type.StartsWith(prefix, StringComparison.Ordinal)
            ? type["https://relaxkonos.app/problems/".Length..]
            : null;
    }

    private sealed record ProxyProblemResponse(string? Detail, string? Title, string? Type, string? ProblemCode);
}

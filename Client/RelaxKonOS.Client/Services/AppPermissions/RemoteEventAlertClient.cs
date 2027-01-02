using Microsoft.AspNetCore.SignalR.Client;
using RelaxKonOS.Protocol.Hubs;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.EventAlerts;
using RelaxKonOS.Protocol.Observability;

namespace RelaxKonOS.Client.Services.AppPermissions;

public interface IRemoteEventAlertClient
{
    Task WatchAsync(Func<bool> current, Action invalidate, CancellationToken ct);
    Task<EventAlertPageDto<OperationalAlertDto>> ListAlertsAsync(UsageMemoryScope connection, CancellationToken cancellationToken);
    Task<LogsTimelinePage> QueryTimelineAsync(UsageMemoryScope connection, LogsTimelineQuery query, CancellationToken cancellationToken);
}

/// <summary>Read-only first desktop surface; mutating controls remain explicitly permission-gated.</summary>
public sealed class RemoteEventAlertClient(HttpClient http, IAuthSession session) : IRemoteEventAlertClient
{
    public Task<EventAlertPageDto<OperationalAlertDto>> ListAlertsAsync(UsageMemoryScope connection, CancellationToken cancellationToken) =>
        GetAsync<EventAlertPageDto<OperationalAlertDto>>(connection, EventAlertApiRoutes.Alerts, cancellationToken);

    public Task<LogsTimelinePage> QueryTimelineAsync(UsageMemoryScope connection, LogsTimelineQuery query, CancellationToken cancellationToken) =>
        SendAsync<LogsTimelinePage>(connection, LogsTimelineRoutes.Query,
            JsonContent.Create(query, options: RelaxKonOsJsonOptions.Default), cancellationToken);

    private Task<T> GetAsync<T>(UsageMemoryScope connection, string route, CancellationToken cancellationToken) =>
        SendAsync<T>(connection, route, null, cancellationToken);

    private async Task<T> SendAsync<T>(UsageMemoryScope connection, string route, HttpContent? content, CancellationToken cancellationToken)
    {
        using var body = content;
        var method = content is null ? HttpMethod.Get : HttpMethod.Post;
        return await WorkspaceRequest.SendAsync(http, session, method, route, (request, _) =>
        {
            if (!connection.IsCurrent || session.Tokens is not { } tokens)
                throw new InvalidOperationException("The alert connection is unavailable.");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
            request.Options.Set(Diagnostics.NetworkDiagnosticsHandler.SkipRequestBodyCapture, true);
            AuthenticatedHttpHandler.PreventReplay(request);
            request.Content = body;
        }, async (response, token) =>
        {
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, token)
                ?? throw new InvalidOperationException("The Event & Alert Center returned an empty response.");
        }, cancellationToken, "common.workspace_session_changed", "common.workspace_control_required", readOnlyPost: true);
    }

    public async Task WatchAsync(Func<bool> current, Action invalidate, CancellationToken ct)
    {
        var window = new WorkspaceRequest.Window(session);
        bool Active() => !ct.IsCancellationRequested && window.Current(false) && current();
        if (!Active()) return;
        var endpoint = new Uri(new Uri(window.Origin!), EventAlertApiRoutes.Hub.TrimStart('/'));
        while (Active())
        {
            try
            {
                await using var hub = new HubConnectionBuilder().WithUrl(endpoint, options =>
                {
                    ServerCertificateTrust.ConfigureSignalR(options, endpoint);
                    options.AccessTokenProvider = async () =>
                    {
                        if (!Active()) return null;
                        var bearer = await session.GetAccessTokenAsync(TimeSpan.FromMinutes(1), ct: ct);
                        return Active() ? bearer : null;
                    };
                }).Build();
                var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                hub.Closed += _ => { disconnected.TrySetResult(); return Task.CompletedTask; };
                hub.On<AlertChangedDto>(nameof(IEventAlertsHubClient.OnAlertChanged), _ =>
                {
                    if (Active()) invalidate();
                    else disconnected.TrySetResult();
                });
                await hub.StartAsync(ct);
                if (!Active()) return;
                await hub.InvokeAsync("Subscribe", ct);
                if (!Active()) return;
                invalidate();
                // Changes from another process have no local hub callback. Reconcile infrequently
                // and stop an idle subscription if this app lost its original grant.
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
                while (Active())
                {
                    var tick = timer.WaitForNextTickAsync(ct).AsTask();
                    if (await Task.WhenAny(tick, disconnected.Task) == disconnected.Task || !await tick) break;
                    if (Active()) invalidate();
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or Microsoft.AspNetCore.SignalR.HubException
                or OperationCanceledException or InvalidOperationException or System.Net.WebSockets.WebSocketException)
            {
                // REST can still be reachable if the hub is unavailable.
                if (Active()) invalidate();
            }
            if (!Active()) return;
            await Task.Delay(TimeSpan.FromSeconds(15), ct);
        }
    }
}

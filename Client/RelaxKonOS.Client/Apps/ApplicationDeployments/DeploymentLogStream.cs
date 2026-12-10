using Microsoft.AspNetCore.SignalR.Client;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Hubs;

namespace RelaxKonOS.Client.Apps.ApplicationDeployments;

/// <summary>Retries initial connections as well as disconnects; each subscribe restores the tail.</summary>
internal sealed class DeploymentLogStream : IAsyncDisposable
{
    private readonly CancellationTokenSource _stopping;
    private readonly Task _running;
    private readonly Guid _operationId;
    private readonly Action<DeploymentLiveLogSnapshot> _receive;
    private HubConnection? _connection;

    public DeploymentLogStream(IAuthSession session, Guid operationId, Action<DeploymentLiveLogSnapshot> receive, Action<bool> connectionChanged, CancellationToken cancellationToken = default)
    {
        _stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        this._operationId = operationId;
        this._receive = receive;
        _running = RunAsync(session, connectionChanged);
    }

    private async Task RunAsync(IAuthSession session, Action<bool> connectionChanged)
    {
        var token = _stopping.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                connectionChanged(false);
                if (session.EffectiveBaseUrl is null) return;
                await using var hub = new HubConnectionBuilder()
                    .WithUrl(new Uri(new Uri(session.EffectiveBaseUrl), RelaxKonOsEndpoints.ApplicationDeploymentLogsHubPath.TrimStart('/')),
                        options =>
                    {
                        ServerCertificateTrust.ConfigureSignalR(options, new Uri(session.EffectiveBaseUrl));
                        options.AccessTokenProvider = () => session.GetAccessTokenAsync(TimeSpan.FromMinutes(1), ct: token);
                    })
                    .Build();
                _connection = hub;
                using var handler = hub.On<DeploymentLiveLogSnapshot>(nameof(IApplicationDeploymentLogsClient.OnDeploymentLogs), _receive);
                try
                {
                    await hub.StartAsync(token);
                    _receive(await hub.InvokeAsync<DeploymentLiveLogSnapshot>(ApplicationDeploymentLogsHubMethods.Subscribe, _operationId, token));
                    connectionChanged(true);
                    while (hub.State == HubConnectionState.Connected) await Task.Delay(500, token);
                }
                catch (Exception) when (!token.IsCancellationRequested) { connectionChanged(false); }
                _connection = null;
                await Task.Delay(TimeSpan.FromSeconds(2), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { _connection = null; }
    }

    public async ValueTask DisposeAsync()
    {
        // Fetch once more after REST reports completion so the last half-second of output is kept.
        if (!_stopping.IsCancellationRequested && _connection is { State: HubConnectionState.Connected } hub)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { _receive(await hub.InvokeAsync<DeploymentLiveLogSnapshot>(ApplicationDeploymentLogsHubMethods.Subscribe, _operationId, timeout.Token)); }
            catch { /* Disposal must work offline too. */ }
        }
        await _stopping.CancelAsync();
        await _running;
        _stopping.Dispose();
    }
}

using System.Net;
using Microsoft.AspNetCore.SignalR;
using RelaxKonOS.AppSDK;
using Microsoft.AspNetCore.SignalR.Client;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Protocol.Workspace;

namespace RelaxKonOS.Client.Apps.ApplicationDeployments;

// Keep reconnects and asynchronous token refresh bound to the login that opened the stream.
internal sealed class DeploymentLogSession(IAuthSession session, CancellationToken stopping)
{
    private readonly string? _service = session.ServiceId;
    private readonly SessionDto? _login = session.CurrentSession;
    public string? BaseUrl { get; } = session.EffectiveBaseUrl;

    public bool IsCurrent => !stopping.IsCancellationRequested &&
        session.State == AuthSessionState.Authenticated && _service is { Length: > 0 } &&
        session.ServiceId == _service && BaseUrl is { Length: > 0 } && session.EffectiveBaseUrl == BaseUrl &&
        _login is not null && _login.Id != Guid.Empty && ReferenceEquals(session.CurrentSession, _login) &&
        session.CurrentDevice?.Id == _login.DeviceId &&
        session.CurrentUser?.Id == _login.UserId && session.CurrentWorkspace?.Id == _login.WorkspaceId;

    public async Task<string?> AccessTokenAsync()
    {
        if (!IsCurrent) return null;
        // Other callers can share the rotating refresh. Only cancel this wait.
        var access = await session.GetAccessTokenAsync(TimeSpan.FromMinutes(1)).WaitAsync(stopping);
        return IsCurrent ? access : null;
    }
}

/// <summary>Retries initial connections as well as disconnects; each subscribe restores the tail.</summary>
internal sealed class DeploymentLogStream : IAsyncDisposable
{
    private readonly CancellationTokenSource _stopping;
    private readonly Task _running;
    private readonly Guid _operationId;
    private readonly DeploymentLogSession _login;
    private readonly Action<DeploymentLiveLogSnapshot> _receive;
    private readonly Action<DeploymentLogConnectionState> _state;
    private HubConnection? _connection;
    private int _ended;

    public DeploymentLogStream(IAuthSession session, Guid operationId, Action<DeploymentLiveLogSnapshot> receive,
        Action<DeploymentLogConnectionState> connectionChanged, CancellationToken cancellationToken = default)
    {
        _stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _operationId = operationId;
        _login = new DeploymentLogSession(session, _stopping.Token);
        _receive = receive;
        _state = connectionChanged;
        _running = RunAsync();
    }

    private bool Active => Volatile.Read(ref _ended) == 0 && _login.IsCurrent;

    private void Receive(DeploymentLiveLogSnapshot snapshot)
    {
        if (snapshot.OperationId == _operationId && Active) _receive(snapshot);
    }

    private void EndAccess(Guid operationId)
    {
        if (operationId == _operationId && Interlocked.Exchange(ref _ended, 1) == 0 && !_stopping.IsCancellationRequested)
            _state(DeploymentLogConnectionState.AccessEnded);
    }

    // Subscribe rejects missing operations and invalid scopes with a HubException.
    // Neither an explicit denial nor a missing target is a transport outage.
    private static bool IsDenied(Exception error) => error is HubException or UnauthorizedAccessException
        or HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden };

    private async Task RunAsync()
    {
        var token = _stopping.Token;
        try
        {
            while (Active)
            {
                _state(DeploymentLogConnectionState.Connecting);
                if (_login.BaseUrl is not { } baseUrl || !Active) return;
                await using var hub = new HubConnectionBuilder()
                    .WithUrl(new Uri(new Uri(baseUrl), RelaxKonOsEndpoints.ApplicationDeploymentLogsHubPath.TrimStart('/')),
                        options =>
                        {
                            ServerCertificateTrust.ConfigureSignalR(options, new Uri(baseUrl));
                            options.AccessTokenProvider = _login.AccessTokenAsync;
                        })
                    .Build();
                using var handler = hub.On<DeploymentLiveLogSnapshot>(nameof(IApplicationDeploymentLogsClient.OnDeploymentLogs), Receive);
                using var ended = hub.On<Guid>(nameof(IApplicationDeploymentLogsClient.OnDeploymentLogAccessEnded), EndAccess);
                try
                {
                    await hub.StartAsync(token);
                    Receive(await hub.InvokeAsync<DeploymentLiveLogSnapshot>(ApplicationDeploymentLogsHubMethods.Subscribe, _operationId, token));
                    if (!Active) return;
                    _connection = hub;
                    _state(DeploymentLogConnectionState.Live);
                    while (Active && hub.State == HubConnectionState.Connected) await Task.Delay(500, token);
                }
                catch (Exception error) when (IsDenied(error))
                {
                    EndAccess(_operationId);
                    return;
                }
                catch (Exception) when (!token.IsCancellationRequested) { }
                finally { _connection = null; }
                if (!Active) return;
                _state(DeploymentLogConnectionState.Connecting);
                await Task.Delay(TimeSpan.FromSeconds(2), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { if (!_login.IsCurrent) EndAccess(_operationId); }
    }

    public async ValueTask DisposeAsync()
    {
        // Only a live subscription may collect the final tail.
        if (Active && _connection is { State: HubConnectionState.Connected } hub)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { Receive(await hub.InvokeAsync<DeploymentLiveLogSnapshot>(ApplicationDeploymentLogsHubMethods.Subscribe, _operationId, timeout.Token)); }
            catch (Exception error) when (IsDenied(error)) { EndAccess(_operationId); }
            catch { /* Disposal must work offline too. */ }
        }
        try
        {
            await _stopping.CancelAsync();
            await _running;
        }
        finally { _stopping.Dispose(); }
    }
}

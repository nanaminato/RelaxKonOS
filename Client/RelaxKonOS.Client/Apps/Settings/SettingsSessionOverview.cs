using System.Diagnostics;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Modules;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.Client.Apps.Settings;

internal sealed class SettingsSessionOverview : ISettingsSessionOverview, IDisposable
{
    private readonly IAuthSession _session;
    private readonly IRelaxKonOsClient? _remote;
    private readonly IServerModuleCatalog _modules;

    public SettingsSessionOverview(IAuthSession session, IRelaxKonOsClient? remote, IServerModuleCatalog modules)
    {
        _session = session;
        _remote = remote;
        _modules = modules;
        _session.StateChanged += OnStateChanged;
    }

    public event EventHandler? Changed;

    public SettingsSessionSnapshot Snapshot
    {
        get
        {
            var server = _session.CurrentServer;
            var user = _session.CurrentUser;
            var state = _session.State switch
            {
                AuthSessionState.Authenticated => SettingsConnectionState.Connected,
                AuthSessionState.Connecting => SettingsConnectionState.Connecting,
                _ => SettingsConnectionState.Disconnected,
            };
            return new SettingsSessionSnapshot(state, _session.EffectiveBaseUrl, user?.Username,
                _session.CurrentWorkspace?.Name, user?.Platform, server?.Platform, server?.Host?.Mode,
                server?.Host?.ExecutionIdentity.Username, server?.Host?.ExecutionIdentity.Uid, server?.Host?.Listener.Scope);
        }
    }

    public async Task<long?> MeasureConnectionLatencyAsync()
    {
        var scope = CurrentScope;
        if (_remote is null || _session is not { EffectiveBaseUrl: { } url, Tokens: { } tokens } || !IsCurrent(scope))
            return null;

        var elapsed = Stopwatch.StartNew();
        await _remote.GetMeAsync(url, tokens.AccessToken);
        return IsCurrent(scope) ? elapsed.ElapsedMilliseconds : null;
    }

    public async Task<IReadOnlyList<ServerModuleDto>?> ReadServerModulesAsync()
    {
        var scope = CurrentScope;
        if (!IsCurrent(scope)) return null;
        var modules = await _modules.GetAsync();
        return IsCurrent(scope) ? modules : null;
    }

    private (Guid? Login, string? Server, Guid? Workspace) CurrentScope =>
        (_session.CurrentSession?.Id, _session.ServiceId, _session.CurrentWorkspace?.Id);

    private bool IsCurrent((Guid? Login, string? Server, Guid? Workspace) scope) =>
        _session.State == AuthSessionState.Authenticated && scope == CurrentScope;

    private void OnStateChanged(object? sender, AuthSessionStateChangedEventArgs args) => Changed?.Invoke(this, EventArgs.Empty);

    public void Dispose() => _session.StateChanged -= OnStateChanged;
}

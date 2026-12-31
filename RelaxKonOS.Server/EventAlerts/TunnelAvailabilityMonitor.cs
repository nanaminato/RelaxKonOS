using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.Tunnels;

namespace RelaxKonOS.Server.EventAlerts;

// One configured definition, one read-only Helper request. Other definitions in
// the profile participate only in the applied configuration fingerprint.
internal sealed class TunnelAvailabilityMonitor(EventAlertsOptions options, EventAlertStore store,
    IServiceScopeFactory scopes, ManagedRuntimeOperations helper, ILogger<TunnelAvailabilityMonitor> logger,
    TimeProvider clock, TunnelWatchHost.Ownership? standby = null)
    : BackgroundService
{
    private sealed record Target(Guid Profile, string Owner, string Fingerprint, FrpcAccessStore.MonitoringBinding? Binding);
    private Target? _previous;
    private DateTimeOffset? _started;
    private int _samples;
    private object? _generation;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var warned = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SampleAsync(stoppingToken);
                warned = false;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception)
            {
                _samples = 0;
                if (!warned) logger.LogWarning("Unable to sample the configured tunnel. Monitoring will retry.");
                warned = true;
            }
            await Task.Delay(TimeSpan.FromSeconds(options.TunnelSampleSeconds), stoppingToken);
        }
    }

    internal async Task SampleAsync(CancellationToken ct)
    {
        if (options.TunnelDefinitionId is not { } id || options.TunnelServiceId is not { } service) return;
        object? before = null;
        if (standby != null)
        {
            using var admission = standby.Acquire(out before);
            if (admission == null) { _samples = 0; return; }
            if (_generation != before) _samples = 0;
            _generation = before;
        }
        // Never hold host.lock while waiting for the Helper.
        var target = await ReadTargetAsync(id, service, ct);
        if (target == null) { _samples = 0; return; }
        if (standby != null)
        {
            // Reading the target can span a full Core start/stop, even with unchanged policy.
            // Recheck ownership without keeping the lease during Helper I/O.
            using var dispatch = standby.Acquire(out var current);
            if (dispatch == null || current != before) { _samples = 0; return; }
        }
        ct.ThrowIfCancellationRequested();
        if (target.Binding?.Expired(clock) == true) { _samples = 0; return; }
        var status = await helper.ExecuteAsync(new ManagedRuntimeRequest(ManagedRuntime.Frpc,
            ManagedRuntimeAction.Status, ProfileId: service), ct);
        object? after = null;
        using var commit = standby?.Acquire(out after);
        if (standby != null && (commit == null || after != before)) { _samples = 0; return; }
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (standby != null) budget.CancelAfter(TimeSpan.FromSeconds(2));
        ct = budget.Token;
        if (!status.Success || status.ComponentProcess is not { Running: true, StartedAt: { } started } process ||
            process.Login is not (FrpcLoginState.Connected or FrpcLoginState.AuthenticationFailed or FrpcLoginState.ConnectionFailed) ||
            process.AppliedIdentity != target.Fingerprint ||
            target != await ReadTargetAsync(id, service, ct) || target.Binding?.Expired(clock) == true)
        {
            // Stopped, starting, denied, superseded and contradictory observations are inconclusive.
            _samples = 0;
            return;
        }
        ct.ThrowIfCancellationRequested();
        if (target != _previous || started != _started) _samples = 0;
        _previous = target;
        _started = started;
        var healthy = process.Login == FrpcLoginState.Connected;
        _samples = healthy ? Math.Clamp(_samples + 1, 1, 2) : Math.Clamp(_samples - 1, -3, -1);
        if (_samples is not (2 or -3)) return;

        var definition = EventAlertCatalog.TunnelDisconnected;
        await store.AppendAsync(new($"tunnel:{Guid.NewGuid():N}", definition, id, Guid.NewGuid(),
            healthy ? "tunnel.reconnected" : definition.Type, null, definition.DefaultSeverity,
            null, healthy, DateTimeOffset.UtcNow), ct, confirmObservation: ConfirmAsync);

        async Task<bool> ConfirmAsync(CancellationToken token)
        {
            // Only a new baseline or a state transition reaches this path. Never call the
            // Helper under the event transaction. Recheck the local definition and grant.
            token.ThrowIfCancellationRequested();
            if (target == await ReadTargetAsync(id, service, token) && target.Binding?.Expired(clock) != true)
                return true;
            _samples = 0;
            return false;
        }
    }

    private async Task<Target?> ReadTargetAsync(Guid id, Guid service, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>();
        var profile = await (from d in db.TunnelDefinitions.AsNoTracking()
                             join p in db.TunnelServerProfiles.AsNoTracking() on d.ServerProfileId equals p.Id
                             where d.Id == id && d.Enabled && d.UserId == p.UserId &&
                                 p.RuntimeMode == TunnelRuntimeMode.Managed && p.Revision > 0
                             select p).SingleOrDefaultAsync(ct);
        if (profile == null || string.IsNullOrWhiteSpace(profile.UserId)) return null;
        var definitions = await db.TunnelDefinitions.AsNoTracking().Where(d => d.ServerProfileId == profile.Id)
            .Take(257).ToListAsync(ct);
        if (definitions.Count > 256 || !definitions.Any(d => d.Id == id && d.Enabled) ||
            definitions.Any(d => d.UserId != profile.UserId || d.ProviderId != "frp" || d.Revision <= 0)) return null;
        var token = await db.TunnelSecrets.AsNoTracking()
            .Where(s => s.ServerProfileId == profile.Id && s.Purpose == "token")
            .Select(s => s.ProtectedValue).SingleOrDefaultAsync(ct);
        if ((profile.AuthKind == TunnelAuthKind.Token) != (token != null)) return null;
        var fingerprint = FrpcAppliedState.Fingerprint(profile, definitions, token);

        // Check the grant last, both before dispatch and after the Helper returns.
        // A separately published native service can have a different identity from the draft.
        // Never discover a service from the draft or borrow an expired or revoked association.
        FrpcAccessStore.MonitoringBinding? binding = null;
        if (service != profile.Id)
        {
            var owner = OperatingSystem.IsLinux() ? FrpcOwner.LinuxSystemd : FrpcOwner.WindowsComponent;
            binding = await scope.ServiceProvider.GetRequiredService<FrpcAccessStore>()
                .MonitoringBindingAsync(profile.Id, service, owner, ct);
            if (binding == null) return null;
        }
        return new(profile.Id, profile.UserId, fingerprint, binding);
    }
}
